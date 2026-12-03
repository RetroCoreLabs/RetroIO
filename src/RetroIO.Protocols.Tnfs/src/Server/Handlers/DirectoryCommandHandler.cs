//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Text;
using Microsoft.Extensions.Logging;
using RetroIO.Protocols.Tnfs.Protocol;
using RetroIO.Protocols.Tnfs.Server;
using RetroIO.Server.Core.FileSystem;
using RetroIO.Storage.Core;
using RetroIO.Server.Core.Utils;

namespace RetroIO.Protocols.Tnfs.Server.Handlers;

/// <summary>
/// Handles TNFS directory commands (OPENDIR, READDIR, CLOSEDIR).
/// </summary>
public sealed class DirectoryCommandHandler
{
    private readonly SessionManager _sessionManager;
    private readonly ILogger<DirectoryCommandHandler> _logger;
    private readonly IFileSystemBackend _fileSystem;

    /// <summary>
    /// Creates the handler.
    /// </summary>
    /// <param name="sessionManager">
    /// The session manager used to find and validate sessions.
    /// </param>
    /// <param name="logger">
    /// The logger to write to.
    /// </param>
    /// <param name="fileSystem">
    /// The file system backend that directory operations run against.
    /// </param>
    public DirectoryCommandHandler(
        SessionManager sessionManager,
        ILogger<DirectoryCommandHandler> logger,
        IFileSystemBackend fileSystem)
    {
        _sessionManager = sessionManager;
        _logger = logger;
        _fileSystem = fileSystem;
    }

    /// <summary>
    /// Handle OPENDIR command (0x10).
    /// Opens a directory for reading and returns directory handle.
    /// </summary>
    public TnfsMessage HandleOpenDir(TnfsMessage request)
    {
        // Validate session
        var session = _sessionManager.FindSessionAndValidateIP(
            request.Header.SessionId, request.Header.ClientIP!);

        if (session == null)
        {
            _logger.LogWarning("OPENDIR: Invalid session 0x{SessionId:X4}",
                request.Header.SessionId);
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.EBADSESSION);
        }

        // Parse directory path (null-terminated string)
        string dirPath = EndianHelper.ReadNullTerminatedString(request.Data.Span);

        if (string.IsNullOrEmpty(dirPath))
        {
            dirPath = "/";  // Default to root
        }

        _logger.LogInformation("OPENDIR: Session=0x{SessionId:X4}, Path='{Path}'",
            session.SessionId, dirPath);

        // Validate and resolve path
        TnfsPathKind kind = TnfsPaths.Resolve(_fileSystem, session, dirPath, out string fullPath);

        if (kind == TnfsPathKind.Denied)
        {
            _logger.LogWarning("OPENDIR: Path '{Path}' rejected (security)", dirPath);
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.EACCES);
        }

        if (kind == TnfsPathKind.VirtualRoot)
        {
            return OpenVirtualRoot(request, session);
        }

        if (kind == TnfsPathKind.NotFound || !_fileSystem.DirectoryExists(session.Caller, fullPath))
        {
            _logger.LogWarning("OPENDIR: Directory '{Path}' not found", fullPath);
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.ENOENT);
        }

        // Find free directory handle
        int handle = session.FindFreeDirectoryHandle();
        if (handle < 0)
        {
            _logger.LogWarning("OPENDIR: No free directory handles for session 0x{SessionId:X4}",
                session.SessionId);
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.EMFILE);
        }

        try
        {
            // Enumerate directory entries
            var entries = _fileSystem.EnumerateFileSystemEntries(session.Caller, fullPath);
            session.DirectoryHandles[handle] = new DirectoryHandle
            {
                IsOpen = true,
                Path = fullPath,
                Enumerator = entries.GetEnumerator(),
                OpenedAt = DateTime.UtcNow
            };

            _logger.LogInformation("OPENDIR: Session=0x{SessionId:X4}, Handle={Handle}, Path='{Path}'",
                session.SessionId, handle, fullPath);

            // Response: handle (1 byte)
            Span<byte> responseData = stackalloc byte[1];
            responseData[0] = (byte)handle;

            return TnfsMessage.CreateResponse(request, TnfsReturnCode.SUCCESS, responseData);
        }
        catch (UnauthorizedAccessException)
        {
            _logger.LogWarning("OPENDIR: Access denied to '{Path}'", fullPath);
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.EACCES);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "OPENDIR: Error opening directory '{Path}'", fullPath);
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.EIO);
        }
    }

    /// <summary>
    /// Opens the top folder of a session with folders: it lists the names of the folders shown there
    /// (home, public, the mapped folders), each a folder.
    /// </summary>
    /// <param name="request">
    /// The OPENDIR request.
    /// </param>
    /// <param name="session">
    /// The session, which has <see cref="TnfsSession.Folders"/>.
    /// </param>
    /// <returns>
    /// The handle, or EMFILE when no handle is free.
    /// </returns>
    private TnfsMessage OpenVirtualRoot(TnfsMessage request, TnfsSession session)
    {
        int handle = session.FindFreeDirectoryHandle();
        if (handle < 0)
        {
            _logger.LogWarning("OPENDIR: No free directory handles for session 0x{SessionId:X4}",
                session.SessionId);
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.EMFILE);
        }

        TnfsFolderView folders = session.Folders!;
        string[] names = new string[folders.Count];
        for (int i = 0; i < names.Length; i++)
        {
            names[i] = folders.NameAt(i);
        }

        session.DirectoryHandles[handle] = new DirectoryHandle
        {
            IsOpen = true,
            Path = "/",
            Enumerator = ((IEnumerable<string>)names).GetEnumerator(),
            IsVirtualRoot = true,
            OpenedAt = DateTime.UtcNow
        };

        _logger.LogInformation("OPENDIR: Session=0x{SessionId:X4}, Handle={Handle}, the top folder ({Count} folders)",
            session.SessionId, handle, names.Length);

        Span<byte> responseData = stackalloc byte[1];
        responseData[0] = (byte)handle;
        return TnfsMessage.CreateResponse(request, TnfsReturnCode.SUCCESS, responseData);
    }

    /// <summary>
    /// Handle READDIR command (0x11).
    /// Reads next directory entry and returns name + attributes.
    /// </summary>
    public TnfsMessage HandleReadDir(TnfsMessage request)
    {
        // Validate session
        var session = _sessionManager.FindSessionAndValidateIP(
            request.Header.SessionId, request.Header.ClientIP!);

        if (session == null)
        {
            _logger.LogWarning("READDIR: Invalid session 0x{SessionId:X4}",
                request.Header.SessionId);
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.EBADSESSION);
        }

        // Parse directory handle (1 byte)
        if (request.Data.Length < 1)
        {
            _logger.LogWarning("READDIR: Invalid packet size");
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.EINVAL);
        }

        byte handle = request.Data.Span[0];

        // Validate handle
        if (handle >= TnfsConstants.MAX_DHND_PER_CONN ||
            !session.DirectoryHandles[handle].IsOpen)
        {
            _logger.LogWarning("READDIR: Invalid directory handle {Handle}", handle);
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.EBADF);
        }

        var dirHandle = session.DirectoryHandles[handle];

        // Try to read next entry
        if (dirHandle.Enumerator == null || !dirHandle.Enumerator.MoveNext())
        {
            _logger.LogDebug("READDIR: EOF for handle {Handle}", handle);
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.EOF);
        }

        string entryPath = dirHandle.Enumerator.Current;
        string entryName = CutName(dirHandle.IsVirtualRoot ? entryPath : _fileSystem.GetFileName(entryPath));

        try
        {
            // Build response: name + 0x00 (standard READDIR has NO flags byte per TNFS 1.2 spec)
            // Size the buffer from the name: ASCII is one byte per character, plus the terminator. A fixed
            // 256 bytes overflowed for a name of 256 characters or more.
            using var buffer = TnfsBuffer.Rent(Encoding.ASCII.GetMaxByteCount(entryName.Length) + 1);
            var span = buffer.Span;

            // Entry name (null-terminated) - no flags byte in standard READDIR!
            int nameBytes = Encoding.ASCII.GetBytes(entryName, span);
            span[nameBytes] = 0x00;  // Null terminator

            int totalLength = nameBytes + 1;

            _logger.LogDebug("READDIR: Session=0x{SessionId:X4}, Handle={Handle}, Entry='{Entry}'",
                session.SessionId, handle, entryName);

            return TnfsMessage.CreateResponse(request, TnfsReturnCode.SUCCESS,
                span.Slice(0, totalLength));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "READDIR: Error reading entry '{Path}'", entryPath);
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.EIO);
        }
    }

    /// <summary>
    /// Handle READDIRX command (0x18).
    /// Reads next directory entry with extended metadata (size, timestamps).
    /// </summary>
    public TnfsMessage HandleReadDirX(TnfsMessage request)
    {
        // Validate session
        var session = _sessionManager.FindSessionAndValidateIP(
            request.Header.SessionId, request.Header.ClientIP!);

        if (session == null)
        {
            _logger.LogWarning("READDIRX: Invalid session 0x{SessionId:X4}",
                request.Header.SessionId);
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.EBADSESSION);
        }

        // Parse directory handle (1 byte)
        if (request.Data.Length < 1)
        {
            _logger.LogWarning("READDIRX: Invalid packet size");
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.EINVAL);
        }

        byte handle = request.Data.Span[0];

        // Validate handle
        if (handle >= TnfsConstants.MAX_DHND_PER_CONN ||
            !session.DirectoryHandles[handle].IsOpen)
        {
            _logger.LogWarning("READDIRX: Invalid directory handle {Handle}", handle);
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.EBADF);
        }

        var dirHandle = session.DirectoryHandles[handle];

        // Try to read next entry
        if (dirHandle.Enumerator == null || !dirHandle.Enumerator.MoveNext())
        {
            _logger.LogDebug("READDIRX: EOF for handle {Handle}", handle);
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.EOF);
        }

        string entryPath = dirHandle.Enumerator.Current;
        string entryName = CutName(dirHandle.IsVirtualRoot ? entryPath : _fileSystem.GetFileName(entryPath));

        try
        {
            // Get file/directory attributes
            // Everything in the top folder of a session with folders is a folder.
            bool isDirectory = dirHandle.IsVirtualRoot || _fileSystem.IsDirectory(session.Caller, entryPath);
            BackendFileInfo? fileInfo = isDirectory ? null : _fileSystem.GetFileInfo(session.Caller, entryPath);

            // Build response: flags(1) + size(4) + mtime(4) + ctime(4) + name + 0x00
            // 13 fixed bytes, the name (one byte per ASCII character) and the terminator. A fixed 256 bytes
            // overflowed for a name of about 243 characters or more.
            using var buffer = TnfsBuffer.Rent(13 + Encoding.ASCII.GetMaxByteCount(entryName.Length) + 1);
            var span = buffer.Span;

            int offset = 0;

            // Flags byte: bit 0 = is directory
            span[offset++] = (byte)(isDirectory ? 0x01 : 0x00);

            // Size (4 bytes, little-endian uint32)
            uint size = isDirectory ? 0u : (uint)(fileInfo?.Length ?? 0);
            span[offset++] = (byte)(size & 0xFF);
            span[offset++] = (byte)((size >> 8) & 0xFF);
            span[offset++] = (byte)((size >> 16) & 0xFF);
            span[offset++] = (byte)((size >> 24) & 0xFF);

            // Modified time (4 bytes, little-endian uint32 Unix timestamp)
            DateTime modTime = fileInfo?.LastWriteTimeUtc ?? DateTime.UtcNow;
            uint mtime = (uint)((DateTimeOffset)modTime).ToUnixTimeSeconds();
            span[offset++] = (byte)(mtime & 0xFF);
            span[offset++] = (byte)((mtime >> 8) & 0xFF);
            span[offset++] = (byte)((mtime >> 16) & 0xFF);
            span[offset++] = (byte)((mtime >> 24) & 0xFF);

            // Creation/change time (4 bytes, little-endian uint32 Unix timestamp)
            DateTime ctime = fileInfo?.CreationTimeUtc ?? DateTime.UtcNow;
            uint ctimeVal = (uint)((DateTimeOffset)ctime).ToUnixTimeSeconds();
            span[offset++] = (byte)(ctimeVal & 0xFF);
            span[offset++] = (byte)((ctimeVal >> 8) & 0xFF);
            span[offset++] = (byte)((ctimeVal >> 16) & 0xFF);
            span[offset++] = (byte)((ctimeVal >> 24) & 0xFF);

            // Entry name (null-terminated)
            int nameBytes = Encoding.ASCII.GetBytes(entryName, span.Slice(offset));
            offset += nameBytes;
            span[offset++] = 0x00;  // Null terminator

            _logger.LogDebug("READDIRX: Session=0x{SessionId:X4}, Handle={Handle}, Entry='{Entry}', IsDir={IsDir}, Size={Size}",
                session.SessionId, handle, entryName, isDirectory, size);

            return TnfsMessage.CreateResponse(request, TnfsReturnCode.SUCCESS,
                span.Slice(0, offset));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "READDIRX: Error reading entry '{Path}'", entryPath);
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.EIO);
        }
    }

    /// <summary>
    /// Cuts an entry name to the longest name tnfsd sends.
    /// </summary>
    /// <param name="name">
    /// The entry name.
    /// </param>
    /// <returns>
    /// The name, at most 255 characters long.
    /// </returns>
    /// <remarks>
    /// tnfsd (src/directory.c) copies each name with strlcpy into a buffer of MAX_FILENAME_LEN (256)
    /// bytes, in tnfs_readdir and when it loads the list for READDIRX, and still answers success. Names
    /// go out as ASCII, one byte per character, so 255 characters are 255 bytes.
    /// </remarks>
    private static string CutName(string name)
    {
        int longest = TnfsConstants.MAX_FILENAME_LEN - 1;
        return name.Length > longest ? name.Substring(0, longest) : name;
    }

    /// <summary>
    /// Handle CLOSEDIR command (0x12).
    /// Closes directory handle and releases resources.
    /// </summary>
    public TnfsMessage HandleCloseDir(TnfsMessage request)
    {
        // Validate session
        var session = _sessionManager.FindSessionAndValidateIP(
            request.Header.SessionId, request.Header.ClientIP!);

        if (session == null)
        {
            _logger.LogWarning("CLOSEDIR: Invalid session 0x{SessionId:X4}",
                request.Header.SessionId);
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.EBADSESSION);
        }

        // Parse directory handle (1 byte)
        if (request.Data.Length < 1)
        {
            _logger.LogWarning("CLOSEDIR: Invalid packet size");
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.EINVAL);
        }

        byte handle = request.Data.Span[0];

        // Validate handle
        if (handle >= TnfsConstants.MAX_DHND_PER_CONN ||
            !session.DirectoryHandles[handle].IsOpen)
        {
            _logger.LogWarning("CLOSEDIR: Invalid directory handle {Handle}", handle);
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.EBADF);
        }

        // Close directory handle
        session.DirectoryHandles[handle].Close();

        _logger.LogInformation("CLOSEDIR: Session=0x{SessionId:X4}, Handle={Handle}",
            session.SessionId, handle);

        return TnfsMessage.CreateResponse(request, TnfsReturnCode.SUCCESS);
    }

    /// <summary>
    /// Handle MKDIR command (0x14) - Create directory.
    /// Request: header + path (null-terminated)
    /// Response: header + returnCode
    /// </summary>
    public TnfsMessage HandleMkDir(TnfsMessage request)
    {
        // Validate session
        var session = _sessionManager.FindSessionAndValidateIP(
            request.Header.SessionId, request.Header.ClientIP!);

        if (session == null)
        {
            _logger.LogWarning("MKDIR: Invalid session 0x{SessionId:X4}",
                request.Header.SessionId);
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.EBADSESSION);
        }

        // An anonymous session is read-only: refused with the spec's "Permission denied" (EACCES, 0x09).
        if (session.IsReadOnly)
        {
            _logger.LogWarning("MKDIR: refused, the anonymous session 0x{SessionId:X4} is read-only", session.SessionId);
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.EACCES);
        }

        // Parse request: path\0
        string path = EndianHelper.ReadNullTerminatedString(request.Data.Span);

        if (string.IsNullOrEmpty(path))
        {
            _logger.LogWarning("MKDIR: Empty path");
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.EINVAL);
        }

        _logger.LogInformation("MKDIR: Session=0x{SessionId:X4}, Path='{Path}'",
            session.SessionId, path);

        // Resolve to absolute path, and validate path security
        TnfsPathKind kind = TnfsPaths.Resolve(_fileSystem, session, path, out string fullPath);
        if (kind != TnfsPathKind.Real)
        {
            _logger.LogWarning("MKDIR: Path '{Path}' rejected ({Kind})", path, kind);
            return TnfsMessage.CreateResponse(request, TnfsPaths.Refusal(kind));
        }

        try
        {
            // Create directory with default permissions (0755)
            // Through the backend, never the host's own calls, so the server works on any store (a disk image, FTP), not only a host folder.
            _fileSystem.CreateDirectory(session.Caller, fullPath);
            _logger.LogDebug("MKDIR: Success - {Path}", fullPath);
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.SUCCESS);
        }
        catch (RetroIO.Storage.Core.StorageNameRuleException ex)
        {
            // A name in a folder every protocol sees that breaks the name rule (docfx storage/name-rules.md).
            _logger.LogDebug("MKDIR: Name refused: {Reason}", ex.Message);
            return TnfsMessage.CreateResponse(request, ex.TooLong ? TnfsReturnCode.ENAMETOOLONG : TnfsReturnCode.EINVAL);
        }
        catch (IOException ex) when (ex.Message.Contains("already exists"))
        {
            _logger.LogDebug("MKDIR: Directory already exists: {Path}", fullPath);
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.EEXIST);
        }
        catch (UnauthorizedAccessException)
        {
            _logger.LogDebug("MKDIR: Access denied: {Path}", fullPath);
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.EACCES);
        }
        catch (DirectoryNotFoundException)
        {
            _logger.LogDebug("MKDIR: Parent directory not found: {Path}", fullPath);
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.ENOENT);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "MKDIR: Error creating directory {Path}", fullPath);
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.EIO);
        }
    }

    /// <summary>
    /// Handle RMDIR command (0x15) - Remove directory.
    /// Request: header + path (null-terminated)
    /// Response: header + returnCode
    /// </summary>
    public TnfsMessage HandleRmDir(TnfsMessage request)
    {
        // Validate session
        var session = _sessionManager.FindSessionAndValidateIP(
            request.Header.SessionId, request.Header.ClientIP!);

        if (session == null)
        {
            _logger.LogWarning("RMDIR: Invalid session 0x{SessionId:X4}",
                request.Header.SessionId);
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.EBADSESSION);
        }

        // An anonymous session is read-only: refused with the spec's "Permission denied" (EACCES, 0x09).
        if (session.IsReadOnly)
        {
            _logger.LogWarning("RMDIR: refused, the anonymous session 0x{SessionId:X4} is read-only", session.SessionId);
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.EACCES);
        }

        // Parse request: path\0
        string path = EndianHelper.ReadNullTerminatedString(request.Data.Span);

        if (string.IsNullOrEmpty(path))
        {
            _logger.LogWarning("RMDIR: Empty path");
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.EINVAL);
        }

        _logger.LogInformation("RMDIR: Session=0x{SessionId:X4}, Path='{Path}'",
            session.SessionId, path);

        // Resolve to absolute path, and validate path security
        TnfsPathKind kind = TnfsPaths.Resolve(_fileSystem, session, path, out string fullPath);
        if (kind != TnfsPathKind.Real)
        {
            _logger.LogWarning("RMDIR: Path '{Path}' rejected ({Kind})", path, kind);
            return TnfsMessage.CreateResponse(request, TnfsPaths.Refusal(kind));
        }

        try
        {
            // Remove directory (must be empty)
            // Through the backend, never the host's own calls, so the server works on any store (a disk image, FTP), not only a host folder.
            _fileSystem.DeleteDirectory(session.Caller, fullPath); // an empty folder only
            _logger.LogDebug("RMDIR: Success - {Path}", fullPath);
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.SUCCESS);
        }
        catch (DirectoryNotFoundException)
        {
            _logger.LogDebug("RMDIR: Directory not found: {Path}", fullPath);
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.ENOENT);
        }
        catch (IOException ex) when (ex.Message.Contains("not empty"))
        {
            _logger.LogDebug("RMDIR: Directory not empty: {Path}", fullPath);
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.ENOTEMPTY);
        }
        catch (UnauthorizedAccessException)
        {
            _logger.LogDebug("RMDIR: Access denied: {Path}", fullPath);
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.EACCES);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "RMDIR: Error removing directory {Path}", fullPath);
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.EIO);
        }
    }
}
