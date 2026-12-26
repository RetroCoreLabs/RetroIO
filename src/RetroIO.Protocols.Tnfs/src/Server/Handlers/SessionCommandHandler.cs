//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using Microsoft.Extensions.Logging;
using RetroIO.Identity;
using RetroIO.Protocols.Tnfs.Protocol;
using RetroIO.Protocols.Tnfs.Server;
using RetroIO.Server.Core.FileSystem;
using RetroIO.Server.Core.Utils;
using RetroIO.Storage.Core;

namespace RetroIO.Protocols.Tnfs.Server.Handlers;

/// <summary>
/// Handles TNFS session commands (MOUNT, UNMOUNT).
/// </summary>
public sealed class SessionCommandHandler
{
    private readonly SessionManager _sessionManager;
    private readonly ILogger<SessionCommandHandler> _logger;
    private string _rootDirectory;
    private readonly IFileSystemBackend _fileSystem;

    // The folders and the default user of the storage, or null when it has none set.
    private readonly StorageFolderSettings? _folders;

    /// <summary>
    /// Authentication event - raised when MOUNT includes a user name and a password.
    /// If no handler is registered there is no user store, and every mount is treated as anonymous.
    /// </summary>
    public event TnfsAuthenticateEventHandler? OnAuthenticationRequest;

    /// <summary>
    /// Gets or sets the address ranges (CIDR, such as <c>192.168.1.0/24</c>) clients may mount from.
    /// Empty allows every address. A mount from outside them, named or anonymous, gets EACCES.
    /// </summary>
    /// <remarks>
    /// This is a filter, not a proof of who the client is: on the local network a UDP sender address
    /// can be faked.
    /// </remarks>
    public IReadOnlyList<string> AllowedAddresses { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Gets or sets whether a client may mount with no user name. Such a session is read-only: it may
    /// list and read, and every change is refused with EACCES. The default is true.
    /// </summary>
    public bool AllowAnonymous { get; set; } = true;

    /// <summary>
    /// Gets or sets whether the served folder is the storage's one root with the shared layout under it
    /// (<see cref="StorageFolderSettings.Root"/>). Then <c>/</c> shows <c>home</c> (the user's tnfs area),
    /// <c>shared</c>, <c>public</c> and the mapped folders. The default is false: as before.
    /// </summary>
    public bool UseStorageLayout { get; set; }

    /// <summary>
    /// Gets or sets the folder TNFS serves. Set at each TNFS start from the settings read then (2026-12-26), while no
    /// session is open; a session keeps the folder it mounted under.
    /// </summary>
    public string RootDirectory
    {
        get => _rootDirectory;
        set => _rootDirectory = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>
    /// Creates the handler.
    /// </summary>
    /// <param name="sessionManager">
    /// The session manager that creates and removes sessions.
    /// </param>
    /// <param name="logger">
    /// The logger to write to.
    /// </param>
    /// <param name="rootDirectory">
    /// The root directory given to new sessions.
    /// </param>
    /// <param name="fileSystem">
    /// The file system backend used by the handler.
    /// </param>
    /// <param name="folders">
    /// The folders and the default user of the storage. Null, or settings with nothing set, keep the
    /// server exactly as before: the session sees its mount point folder, and a client without a user
    /// has none.
    /// </param>
    public SessionCommandHandler(
        SessionManager sessionManager,
        ILogger<SessionCommandHandler> logger,
        string rootDirectory,
        IFileSystemBackend fileSystem,
        StorageFolderSettings? folders = null)
    {
        _folders = folders;
        _sessionManager = sessionManager;
        _logger = logger;
        _rootDirectory = rootDirectory;
        _fileSystem = fileSystem;
    }

    /// <summary>
    /// Handle MOUNT command (0x00).
    /// Creates new session and returns session ID + protocol version.
    /// </summary>
    public TnfsMessage HandleMount(TnfsMessage request)
    {
        // MOUNT packet format:
        // Header(4) + Protocol Version(2) + MountPoint + 0x00 + User + 0x00 + Pass + 0x00

        if (request.Data.Length < 3)  // Minimum: version(2) + null(1)
        {
            _logger.LogWarning("MOUNT: Invalid packet size ({Size} bytes)", request.Data.Length);
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.EINVAL);
        }

        var data = request.Data.Span;

        // Skip protocol version (2 bytes)
        int offset = 2;

        // Read mount point (null-terminated string)
        string mountPoint = EndianHelper.ReadNullTerminatedString(data.Slice(offset));
        offset += mountPoint.Length + 1; // +1 for null terminator

        // Read optional username (null-terminated string)
        string username = string.Empty;
        if (offset < data.Length)
        {
            username = EndianHelper.ReadNullTerminatedString(data.Slice(offset));
            offset += username.Length + 1;
        }

        // Read optional password (null-terminated string)
        string password = string.Empty;
        if (offset < data.Length)
        {
            password = EndianHelper.ReadNullTerminatedString(data.Slice(offset));
        }

        if (string.IsNullOrEmpty(mountPoint))
        {
            mountPoint = "/";  // Default to root
        }

        // The server's address ranges come first, for named and anonymous mounts alike. TNFS has no
        // code for "not from here"; the spec's "Permission denied" (EACCES, 0x09) is the closest.
        if (!AddressRanges.Contains(AllowedAddresses, request.ClientIP))
        {
            _logger.LogWarning("MOUNT request from {IP} refused: the address is outside the server's allowed ranges", request.ClientIP);
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.EACCES);
        }

        // Determine user identity via authentication event
        Guid userId = Guid.Empty;  // UNKNOWN by default
        string authenticatedUsername = "UNKNOWN";
        bool isAdmin = false;
        string[]? groups = null;
        bool readOnly = false;

        if (!string.IsNullOrEmpty(username) && OnAuthenticationRequest != null)
        {
            // A login by name. It is checked by the user store against the user's own TNFS password
            // (never the main one, since TNFS sends it as plain text) and the user's address ranges.
            // A name with no password is refused: it cannot match any TNFS password.
            if (string.IsNullOrEmpty(password))
            {
                _logger.LogWarning("MOUNT request from {IP}: user '{User}' sent no password", request.ClientIP, username);
                return TnfsMessage.CreateResponse(request, TnfsReturnCode.EACCES);
            }

            var authRequest = new TnfsAuthenticationRequest
            {
                Username = username,
                Password = password,
                ClientIP = request.ClientIP.ToString(),
                ClientAddress = request.ClientIP,
                MountPoint = mountPoint
            };

            var authResponse = OnAuthenticationRequest(authRequest);

            if (authResponse.IsAuthenticated)
            {
                userId = authResponse.UserId;
                authenticatedUsername = authResponse.Username;
                isAdmin = authResponse.IsAdmin;
                groups = authResponse.Groups;
                _logger.LogInformation("MOUNT request from {IP}: mountPoint='{MountPoint}', user='{User}' authenticated as {UserId}",
                    request.ClientIP, mountPoint, username, userId);
            }
            else
            {
                _logger.LogWarning("MOUNT request from {IP}: Authentication failed for user '{User}': {Error}",
                    request.ClientIP, username, authResponse.ErrorMessage ?? "Unknown error");
                return TnfsMessage.CreateResponse(request, TnfsReturnCode.EACCES);
            }
        }
        else
        {
            // Anonymous: no user name, or a server with no user store, where no name can be checked.
            // Allowed only when the server says so, and then read-only.
            if (!AllowAnonymous)
            {
                _logger.LogWarning("MOUNT request from {IP} refused: anonymous mounts are switched off", request.ClientIP);
                return TnfsMessage.CreateResponse(request, TnfsReturnCode.EACCES);
            }

            readOnly = true;
            _logger.LogInformation("MOUNT request from {IP}: mountPoint='{MountPoint}' (anonymous, read-only{NameNote})",
                request.ClientIP, mountPoint, string.IsNullOrEmpty(username) ? string.Empty : ", no user store to check '" + username + "'");
        }

        // Who is asking: made once here, used for the checks below and kept by the session. A client
        // that gave no user gets the storage's default user, when one is set.
        ISecurityContext caller = TnfsSession.MakeCaller(userId, authenticatedUsername, isAdmin, groups);
        string? folderUser = authenticatedUsername;
        if (userId == Guid.Empty)
        {
            caller = _folders != null ? _folders.MakeDefaultCaller() : AnonymousSecurityContext.Instance;
            folderUser = caller.IsAnonymous ? null : caller.UserDisplayName;
        }

        // The storage shows folders at the top (home, public, mapped): the session sees those.
        TnfsFolderView? view = TnfsFolderView.Build(_folders, _fileSystem, _rootDirectory, folderUser, UseStorageLayout);
        if (view != null)
        {
            return MountWithFolders(request, mountPoint, view, userId, authenticatedUsername, isAdmin, caller, readOnly);
        }

        // Construct full root path for session
        string sessionRoot = Path.Combine(_rootDirectory, mountPoint.TrimStart('/'));

        // The mount point must stay inside the served folder, by text (no "..") and after following
        // links, the same rule every file path in a session is checked with. A mount point that
        // escapes gets access denied, the answer TNFS gives a file path that escapes.
        if (!PathValidator.IsPathSafe(mountPoint, _rootDirectory, _fileSystem))
        {
            _logger.LogWarning("MOUNT: mount point '{MountPoint}' rejected (outside the served folder)", mountPoint);
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.EACCES);
        }

        // Validate directory exists using filesystem backend
        if (!_fileSystem.DirectoryExists(caller, sessionRoot))
        {
            _logger.LogWarning("MOUNT: Invalid directory '{Path}'", sessionRoot);
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.ENOENT);
        }

        // Create session with user binding
        TnfsSession session;
        try
        {
            session = _sessionManager.CreateSession(request.ClientIP, sessionRoot, userId, authenticatedUsername, isAdmin, caller, null, "/", readOnly);
        }
        catch (TnfsSessionLimitException ex)
        {
            // The session table is full: tell the client, with the file table overflow code.
            _logger.LogWarning("MOUNT: {Message}", ex.Message);
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.ENFILE);
        }

        // Build response: Protocol Version(2) + Timeout(2)
        Span<byte> responseData = stackalloc byte[4];
        responseData[0] = (byte)TnfsConstants.PROTOVERSION_LSB;
        responseData[1] = (byte)TnfsConstants.PROTOVERSION_MSB;
        responseData[2] = (byte)TnfsConstants.TIMEOUT_LSB;
        responseData[3] = (byte)TnfsConstants.TIMEOUT_MSB;

        var response = TnfsMessage.CreateResponse(request, TnfsReturnCode.SUCCESS, responseData);

        // Update header with new session ID
        var header = response.Header;
        header.SessionId = session.SessionId;
        response.Header = header;

        _logger.LogInformation("MOUNT SUCCESS: SessionId=0x{SessionId:X4}, Root='{Root}'",
            session.SessionId, sessionRoot);

        return response;
    }

    /// <summary>
    /// Mounts a session that sees the storage's folders at <c>/</c>. The mount point is a path in that
    /// view: <c>/</c> for the top, or a folder below one of the shown folders.
    /// </summary>
    /// <param name="request">
    /// The MOUNT request.
    /// </param>
    /// <param name="mountPoint">
    /// The mount point the client gave.
    /// </param>
    /// <param name="view">
    /// The folders the session sees.
    /// </param>
    /// <param name="userId">
    /// The ID of the mounted user, or an empty ID.
    /// </param>
    /// <param name="username">
    /// The name of the mounted user.
    /// </param>
    /// <param name="isAdmin">
    /// True when the user is an administrator.
    /// </param>
    /// <param name="caller">
    /// Who is asking.
    /// </param>
    /// <param name="readOnly">
    /// True for an anonymous session, which may only list and read.
    /// </param>
    /// <returns>
    /// The MOUNT reply.
    /// </returns>
    private TnfsMessage MountWithFolders(TnfsMessage request, string mountPoint, TnfsFolderView view, Guid userId, string username, bool isAdmin, ISecurityContext caller, bool readOnly)
    {
        TnfsPathKind kind = view.Resolve(_fileSystem, mountPoint, out string mountFull);
        if (kind == TnfsPathKind.Denied)
        {
            _logger.LogWarning("MOUNT: mount point '{MountPoint}' rejected (outside its folder)", mountPoint);
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.EACCES);
        }

        if (kind == TnfsPathKind.NotFound || (kind == TnfsPathKind.Real && !_fileSystem.DirectoryExists(caller, mountFull)))
        {
            _logger.LogWarning("MOUNT: Invalid directory '{Path}'", mountPoint);
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.ENOENT);
        }

        TnfsSession session;
        try
        {
            session = _sessionManager.CreateSession(request.ClientIP, _rootDirectory, userId, username, isAdmin, caller, view, "/" + mountPoint.Replace('\\', '/').Trim('/'), readOnly);
        }
        catch (TnfsSessionLimitException ex)
        {
            _logger.LogWarning("MOUNT: {Message}", ex.Message);
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.ENFILE);
        }

        Span<byte> responseData = stackalloc byte[4];
        responseData[0] = (byte)TnfsConstants.PROTOVERSION_LSB;
        responseData[1] = (byte)TnfsConstants.PROTOVERSION_MSB;
        responseData[2] = (byte)TnfsConstants.TIMEOUT_LSB;
        responseData[3] = (byte)TnfsConstants.TIMEOUT_MSB;
        TnfsMessage response = TnfsMessage.CreateResponse(request, TnfsReturnCode.SUCCESS, responseData);
        TnfsHeader header = response.Header;
        header.SessionId = session.SessionId;
        response.Header = header;

        _logger.LogInformation("MOUNT SUCCESS: SessionId=0x{SessionId:X4}, the storage's folders ({Count}), mount point '{MountPoint}'",
            session.SessionId, view.Count, mountPoint);
        return response;
    }

    /// <summary>
    /// Handle UNMOUNT command (0x01).
    /// Removes session and cleans up resources.
    /// </summary>
    public TnfsMessage HandleUnmount(TnfsMessage request)
    {
        // Validate session exists
        var session = _sessionManager.FindSessionAndValidateIP(request.Header.SessionId, request.ClientIP);

        if (session == null)
        {
            _logger.LogWarning("UNMOUNT: Invalid session 0x{SessionId:X4}", request.Header.SessionId);
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.EBADSESSION);
        }

        _logger.LogInformation("UNMOUNT: SessionId=0x{SessionId:X4}", request.Header.SessionId);

        // Remove session (this closes all files and directories)
        _sessionManager.RemoveSession(session.SessionId);

        return TnfsMessage.CreateResponse(request, TnfsReturnCode.SUCCESS);
    }
}
