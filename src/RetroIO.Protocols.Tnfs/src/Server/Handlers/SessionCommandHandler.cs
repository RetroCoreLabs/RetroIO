//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using Microsoft.Extensions.Logging;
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
    private readonly string _rootDirectory;
    private readonly IFileSystemBackend _fileSystem;

    // The folders and the default user of the storage, or null when it has none set.
    private readonly StorageFolderSettings? _folders;

    /// <summary>
    /// Authentication event - raised when MOUNT includes credentials
    /// If no handler is registered, anonymous access is allowed
    /// </summary>
    public event TnfsAuthenticateEventHandler? OnAuthenticationRequest;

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

        // Determine user identity via authentication event
        Guid userId = Guid.Empty;  // UNKNOWN by default
        string authenticatedUsername = "UNKNOWN";
        bool isAdmin = false;
        string[]? groups = null;

        // If credentials provided, attempt authentication via event
        if (!string.IsNullOrEmpty(username) && !string.IsNullOrEmpty(password))
        {
            // Raise authentication event if handler is registered
            if (OnAuthenticationRequest != null)
            {
                var authRequest = new TnfsAuthenticationRequest
                {
                    Username = username,
                    Password = password,
                    ClientIP = request.ClientIP.ToString(),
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
                // No authentication handler registered - allow anonymous
                _logger.LogInformation("MOUNT request from {IP}: mountPoint='{MountPoint}', user='{User}' (no auth handler - allowing anonymous)",
                    request.ClientIP, mountPoint, username);
            }
        }
        else if (!string.IsNullOrEmpty(username))
        {
            // Username without password - log and allow anonymous
            _logger.LogInformation("MOUNT request from {IP}: mountPoint='{MountPoint}', user='{User}' (no password - allowing anonymous)",
                request.ClientIP, mountPoint, username);
        }
        else
        {
            // No credentials - anonymous access
            _logger.LogInformation("MOUNT request from {IP}: mountPoint='{MountPoint}' (anonymous)",
                request.ClientIP, mountPoint);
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
        TnfsFolderView? view = TnfsFolderView.Build(_folders, _fileSystem, _rootDirectory, folderUser);
        if (view != null)
        {
            return MountWithFolders(request, mountPoint, view, userId, authenticatedUsername, isAdmin, caller);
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
            session = _sessionManager.CreateSession(request.ClientIP, sessionRoot, userId, authenticatedUsername, isAdmin, caller);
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
    /// <returns>
    /// The MOUNT reply.
    /// </returns>
    private TnfsMessage MountWithFolders(TnfsMessage request, string mountPoint, TnfsFolderView view, Guid userId, string username, bool isAdmin, ISecurityContext caller)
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
            session = _sessionManager.CreateSession(request.ClientIP, _rootDirectory, userId, username, isAdmin, caller, view, "/" + mountPoint.Replace('\\', '/').Trim('/'));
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
