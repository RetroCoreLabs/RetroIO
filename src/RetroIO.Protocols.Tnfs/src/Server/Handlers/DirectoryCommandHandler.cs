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
/// Handles TNFS directory commands (OPENDIR, READDIR, CLOSEDIR, OPENDIRX, READDIRX, TELLDIR, SEEKDIR,
/// MKDIR, RMDIR).
/// </summary>
/// <remarks>
/// Every open folder handle holds the list of its entries, read when the handle is opened, and the index of
/// the next entry. That index is the position TELLDIR gives and SEEKDIR sets. OPENDIRX builds the list the
/// way the reference daemon tnfsd does (src/directory.c, _load_directory): filtered, sorted, folders first.
/// Plain OPENDIR keeps every name in the order the storage gives them.
/// </remarks>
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
            // Read the names now, in the order the storage gives them, so TELLDIR and SEEKDIR have a position
            // to work with: the index into this list. Plain OPENDIR keeps every name with no filter and no
            // sorting, as tnfsd's tnfs_opendir hands the folder to readdir (src/directory.c). It is not marked
            // loaded, so READDIRX answers EOF on it, as tnfsd does (tnfs_readdirx finds no entry list).
            List<DirectoryEntry> list = new List<DirectoryEntry>();
            using (IEnumerator<string> entries = _fileSystem.EnumerateFileSystemEntries(session.Caller, fullPath).GetEnumerator())
            {
                while (entries.MoveNext())
                {
                    list.Add(new DirectoryEntry { Name = CutName(_fileSystem.GetFileName(entries.Current)) });
                }
            }

            session.DirectoryHandles[handle] = new DirectoryHandle
            {
                IsOpen = true,
                IsLoaded = false,
                Path = fullPath,
                CachedEntries = list.ToArray(),
                CurrentPosition = 0,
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
        DirectoryEntry[] names = new DirectoryEntry[folders.Count];
        for (int i = 0; i < names.Length; i++)
        {
            names[i] = new DirectoryEntry { Name = CutName(folders.NameAt(i)), Flags = TnfsConstants.TNFS_DIRENTRY_DIR };
        }

        session.DirectoryHandles[handle] = new DirectoryHandle
        {
            IsOpen = true,
            IsLoaded = false,
            Path = "/",
            CachedEntries = names,
            CurrentPosition = 0,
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
        // tnfsd (src/directory.c, tnfs_readdir) answers EBADF unless the data is exactly the one handle byte.
        if (request.Data.Length != 1)
        {
            _logger.LogWarning("READDIR: Invalid packet size");
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.EBADF);
        }

        byte handle = request.Data.Span[0];

        // Validate handle
        if (handle >= TnfsConstants.MAX_DHND_PER_CONN ||
            !session.DirectoryHandles[handle].IsOpen)
        {
            _logger.LogWarning("READDIR: Invalid directory handle {Handle}", handle);
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.EBADF);
        }

        ref DirectoryHandle dirHandle = ref session.DirectoryHandles[handle];

        // Try to read next entry. The list is the one the handle was opened with: every name for plain
        // OPENDIR, the filtered and sorted list for OPENDIRX. tnfsd itself answers READDIR on an OPENDIRX
        // handle from its own readdir stream, which _load_directory has already read to the end, so it gives
        // EOF there; this server walks the OPENDIRX list instead, so both commands see the same entries.
        DirectoryEntry[] list = dirHandle.CachedEntries ?? Array.Empty<DirectoryEntry>();
        if (dirHandle.CurrentPosition >= list.Length)
        {
            _logger.LogDebug("READDIR: EOF for handle {Handle}", handle);
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.EOF);
        }

        string entryName = list[dirHandle.CurrentPosition].Name;
        dirHandle.CurrentPosition++;
        string entryPath = entryName;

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
    /// Handle OPENDIRX command (0x17).
    /// Opens a folder and builds its list of entries with the options the client gives.
    /// </summary>
    /// <param name="request">
    /// The request. Data: directory options (1), sort options (1), most results (2, little-endian, 0 for no
    /// limit), the pattern ending in 0, the path ending in 0.
    /// </param>
    /// <returns>
    /// On success the handle (1) and the number of entries (2, little-endian).
    /// </returns>
    /// <remarks>
    /// Follows tnfsd src/directory.c, tnfs_opendirx and _load_directory. A path that leaves the session's
    /// folder is refused with EACCES, as OPENDIR here does; tnfsd lists its root folder instead.
    /// </remarks>
    public TnfsMessage HandleOpenDirX(TnfsMessage request)
    {
        TnfsSession? session = _sessionManager.FindSessionAndValidateIP(
            request.Header.SessionId, request.Header.ClientIP!);

        if (session == null)
        {
            _logger.LogWarning("OPENDIRX: Invalid session 0x{SessionId:X4}",
                request.Header.SessionId);
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.EBADSESSION);
        }

        ReadOnlySpan<byte> data = request.Data.Span;

        // tnfs_opendirx: at least 7 bytes, and the last one must end a string.
        if (data.Length < 7 || data[data.Length - 1] != 0)
        {
            _logger.LogWarning("OPENDIRX: Invalid request ({Length} bytes)", data.Length);
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.EINVAL);
        }

        byte dirOptions = data[0];
        byte sortOptions = data[1];
        ushort maxResults = (ushort)(data[2] | (data[3] << 8));
        ReadOnlySpan<byte> strings = data.Slice(4);
        int patternLength = strings.IndexOf((byte)0);

        // tnfs_opendirx: when the first string runs to the end of the data there is no pattern, and that
        // string is the path. An empty pattern is no pattern.
        string? pattern;
        string dirPath;
        if (patternLength + 5 == data.Length)
        {
            dirPath = Encoding.ASCII.GetString(strings.Slice(0, patternLength));
            pattern = null;
        }
        else
        {
            pattern = Encoding.ASCII.GetString(strings.Slice(0, patternLength));
            ReadOnlySpan<byte> pathBytes = strings.Slice(patternLength + 1);
            int pathLength = pathBytes.IndexOf((byte)0);
            dirPath = Encoding.ASCII.GetString(pathBytes.Slice(0, pathLength));
        }

        if (patternLength == 0)
        {
            pattern = null;
        }

        if (string.IsNullOrEmpty(dirPath))
        {
            dirPath = "/";
        }

        _logger.LogInformation("OPENDIRX: Session=0x{SessionId:X4}, Path='{Path}', DirOpt=0x{DirOpt:X2}, SortOpt=0x{SortOpt:X2}, Max={Max}, Pattern='{Pattern}'",
            session.SessionId, dirPath, dirOptions, sortOptions, maxResults, pattern ?? string.Empty);

        TnfsPathKind kind = TnfsPaths.Resolve(_fileSystem, session, dirPath, out string fullPath);

        if (kind == TnfsPathKind.Denied)
        {
            _logger.LogWarning("OPENDIRX: Path '{Path}' rejected (security)", dirPath);
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.EACCES);
        }

        bool virtualRoot = kind == TnfsPathKind.VirtualRoot;
        if (!virtualRoot && (kind == TnfsPathKind.NotFound || !_fileSystem.DirectoryExists(session.Caller, fullPath)))
        {
            _logger.LogWarning("OPENDIRX: Directory '{Path}' not found", fullPath);
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.ENOENT);
        }

        int handle = session.FindFreeDirectoryHandle();
        if (handle < 0)
        {
            _logger.LogWarning("OPENDIRX: No free directory handles for session 0x{SessionId:X4}",
                session.SessionId);
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.EMFILE);
        }

        // TRAVERSE asks for every entry in every sub-folder (tnfsd src/traverse.c). That is not done here. It is
        // refused out loud, so a client never takes a one-level list for the whole tree.
        if ((dirOptions & TnfsConstants.TNFS_DIROPT_TRAVERSE) != 0)
        {
            _logger.LogWarning("OPENDIRX: TRAVERSE (0x10) is not supported, refused with ENOSYS");
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.ENOSYS);
        }

        try
        {
            DirectoryEntry[] list = LoadDirectory(session, virtualRoot, fullPath, dirOptions, sortOptions, maxResults, pattern);

            session.DirectoryHandles[handle] = new DirectoryHandle
            {
                IsOpen = true,
                IsLoaded = true,
                Path = virtualRoot ? "/" : fullPath,
                DirectoryOptions = dirOptions,
                SortOptions = sortOptions,
                Pattern = pattern,
                CachedEntries = list,
                CurrentPosition = 0,
                IsVirtualRoot = virtualRoot,
                OpenedAt = DateTime.UtcNow
            };

            _logger.LogInformation("OPENDIRX: Session=0x{SessionId:X4}, Handle={Handle}, Entries={Count}",
                session.SessionId, handle, list.Length);

            // Handle, then the entry count. tnfsd keeps the count in a uint16_t, so it is sent the same way.
            Span<byte> responseData = stackalloc byte[3];
            responseData[0] = (byte)handle;
            responseData[1] = (byte)(list.Length & 0xFF);
            responseData[2] = (byte)((list.Length >> 8) & 0xFF);
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.SUCCESS, responseData);
        }
        catch (UnauthorizedAccessException)
        {
            _logger.LogWarning("OPENDIRX: Access denied to '{Path}'", fullPath);
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.EACCES);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "OPENDIRX: Error opening directory '{Path}'", fullPath);
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.EIO);
        }
    }

    /// <summary>
    /// Builds the entry list for OPENDIRX, as tnfsd src/directory.c _load_directory does.
    /// </summary>
    /// <param name="session">
    /// The session.
    /// </param>
    /// <param name="virtualRoot">
    /// True for the top folder of a session with folders: its entries are the folder names.
    /// </param>
    /// <param name="fullPath">
    /// The folder on the storage, when it is not the top folder.
    /// </param>
    /// <param name="dirOptions">
    /// The TNFS_DIROPT bits.
    /// </param>
    /// <param name="sortOptions">
    /// The TNFS_DIRSORT bits.
    /// </param>
    /// <param name="maxResults">
    /// The most entries to keep, 0 for no limit.
    /// </param>
    /// <param name="pattern">
    /// The pattern, or null for none.
    /// </param>
    /// <returns>
    /// The folders list followed by the files list.
    /// </returns>
    /// <remarks>
    /// Hidden and special entries. tnfsd asks src/fileinfo.c get_fileinfo. Its POSIX build marks a name that
    /// starts with a dot as hidden and never marks anything special; its Windows build uses the hidden and
    /// system attributes of the file. The storage backends here give no hidden or system attribute, so this
    /// follows the POSIX build: a leading dot means hidden, and no entry is ever special.
    /// The "." and ".." entries that readdir gives tnfsd are not listed by the backends here.
    /// Sizes and times come from the backend. A folder, or a backend that keeps no time, gives 0 for the
    /// missing values (tnfsd always has stat values). The ctime field is the creation time, as the backends
    /// keep no change time; tnfsd's POSIX build sends st_ctime, the change time.
    /// </remarks>
    private DirectoryEntry[] LoadDirectory(TnfsSession session, bool virtualRoot, string fullPath,
        byte dirOptions, byte sortOptions, ushort maxResults, string? pattern)
    {
        List<DirectoryEntry> dirs = new List<DirectoryEntry>();
        List<DirectoryEntry> files = new List<DirectoryEntry>();
        string[] ignorePatterns = virtualRoot ? Array.Empty<string>() : ReadIgnorePatterns(session, fullPath);
        int entryCount = 0;

        List<string> paths = new List<string>();
        if (virtualRoot)
        {
            TnfsFolderView folders = session.Folders!;
            for (int i = 0; i < folders.Count; i++)
            {
                paths.Add(folders.NameAt(i));
            }
        }
        else
        {
            using IEnumerator<string> entries = _fileSystem.EnumerateFileSystemEntries(session.Caller, fullPath).GetEnumerator();
            while (entries.MoveNext())
            {
                paths.Add(entries.Current);
            }
        }

        for (int i = 0; i < paths.Count; i++)
        {
            string name = virtualRoot ? paths[i] : _fileSystem.GetFileName(paths[i]);

            // Names a .ignore pattern matches are left out before anything else is looked at.
            bool ignored = false;
            for (int p = 0; p < ignorePatterns.Length; p++)
            {
                if (TnfsIgnoreGlob.IsMatch(name, ignorePatterns[p]))
                {
                    ignored = true;
                    break;
                }
            }
            if (ignored)
            {
                continue;
            }

            bool isDirectory = virtualRoot || _fileSystem.IsDirectory(session.Caller, paths[i]);
            byte flags = isDirectory ? TnfsConstants.TNFS_DIRENTRY_DIR : (byte)0;
            if (name.Length > 0 && name[0] == '.')
            {
                flags |= TnfsConstants.TNFS_DIRENTRY_HIDDEN;
            }

            // The pattern applies to files, and to folders only with DIR_PATTERN.
            if ((dirOptions & TnfsConstants.TNFS_DIROPT_DIR_PATTERN) != 0 || !isDirectory)
            {
                if (pattern != null && !PatternMatch(name, pattern))
                {
                    continue;
                }
            }

            if ((dirOptions & TnfsConstants.TNFS_DIROPT_NO_SKIPHIDDEN) == 0 && (flags & TnfsConstants.TNFS_DIRENTRY_HIDDEN) != 0)
            {
                continue;
            }

            if ((dirOptions & TnfsConstants.TNFS_DIROPT_NO_SKIPSPECIAL) == 0 && (flags & TnfsConstants.TNFS_DIRENTRY_SPECIAL) != 0)
            {
                continue;
            }

            if ((dirOptions & TnfsConstants.TNFS_DIROPT_NO_FOLDERS) != 0 && isDirectory)
            {
                continue;
            }

            BackendFileInfo? info = virtualRoot ? null : _fileSystem.GetFileInfo(session.Caller, paths[i]);
            DirectoryEntry entry = new DirectoryEntry
            {
                Name = CutName(name),
                Flags = flags,
                // tnfsd stores the size in a uint32_t, so only the low 32 bits go out.
                Size = info == null ? 0u : unchecked((uint)info.Length),
                ModifiedTime = ToUnixTime(info?.LastWriteTimeUtc),
                CreatedTime = ToUnixTime(info?.CreationTimeUtc)
            };

            if (isDirectory && (dirOptions & TnfsConstants.TNFS_DIROPT_NO_FOLDERSFIRST) == 0)
            {
                dirs.Add(entry);
            }
            else
            {
                files.Add(entry);
            }

            // tnfsd counts in a uint16_t and stops at maxresults when one is given.
            entryCount = (entryCount + 1) & 0xFFFF;
            if (maxResults > 0 && entryCount >= maxResults)
            {
                break;
            }
        }

        // tnfsd's dirlist_push puts each new entry at the front of its list, so before any sorting the
        // lists hold the entries in the reverse of the order the folder gave them.
        dirs.Reverse();
        files.Reverse();
        DirectoryEntry[] dirArray = dirs.ToArray();
        DirectoryEntry[] fileArray = files.ToArray();

        if ((sortOptions & TnfsConstants.TNFS_DIRSORT_NONE) == 0)
        {
            MergeSort(dirArray, 0, dirArray.Length, sortOptions);
            MergeSort(fileArray, 0, fileArray.Length, sortOptions);
        }

        DirectoryEntry[] list = new DirectoryEntry[dirArray.Length + fileArray.Length];
        dirArray.AsSpan().CopyTo(list);
        fileArray.AsSpan().CopyTo(list.AsSpan(dirArray.Length));
        return list;
    }

    /// <summary>
    /// Reads the patterns of the .ignore file in a folder, as tnfsd src/directory.c _load_ignore_for_dhandle does.
    /// </summary>
    /// <param name="session">
    /// The session.
    /// </param>
    /// <param name="fullPath">
    /// The folder.
    /// </param>
    /// <returns>
    /// One pattern per line, with spaces and tabs cut from both ends; blank lines and lines starting with # are
    /// left out. No file gives no patterns.
    /// </returns>
    /// <remarks>
    /// tnfsd reads lines with fgets into 1024 bytes, so a longer line becomes two patterns there; here a line is
    /// always one pattern.
    /// </remarks>
    private string[] ReadIgnorePatterns(TnfsSession session, string fullPath)
    {
        string ignorePath = _fileSystem.CombinePath(fullPath, ".ignore");
        if (!_fileSystem.FileExists(session.Caller, ignorePath))
        {
            return Array.Empty<string>();
        }

        List<string> patterns = new List<string>();
        using FileStream stream = _fileSystem.OpenFile(session.Caller, ignorePath, FileMode.Open, FileAccess.Read);
        using StreamReader reader = new StreamReader(stream, Encoding.ASCII);
        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            string trimmed = line.TrimStart(' ', '\t').TrimEnd('\r', '\n', ' ', '\t');
            if (trimmed.Length == 0 || trimmed[0] == '#')
            {
                continue;
            }
            patterns.Add(trimmed);
        }
        return patterns.ToArray();
    }

    /// <summary>
    /// Matches a name against an OPENDIRX pattern, as tnfsd src/directory.c _pattern_match does.
    /// </summary>
    /// <param name="name">
    /// The entry name.
    /// </param>
    /// <param name="pattern">
    /// The pattern: * matches any run of characters, ? any one character, letters match in either case.
    /// </param>
    /// <returns>
    /// True when the whole name matches.
    /// </returns>
    private static bool PatternMatch(string name, string pattern)
    {
        int n = name.Length;
        int m = pattern.Length;

        // An empty pattern matches only an empty name.
        if (m == 0)
        {
            return n == 0;
        }

        // matched[j] says whether the first i characters of the name match the first j of the pattern, for the
        // row i being worked on; previous holds row i - 1.
        bool[] previous = new bool[m + 1];
        bool[] matched = new bool[m + 1];
        previous[0] = true;
        for (int j = 1; j <= m; j++)
        {
            previous[j] = pattern[j - 1] == '*' && previous[j - 1];
        }

        for (int i = 1; i <= n; i++)
        {
            matched[0] = false;
            for (int j = 1; j <= m; j++)
            {
                char p = pattern[j - 1];
                if (p == '*')
                {
                    matched[j] = matched[j - 1] || previous[j];
                }
                else if (p == '?' || p == name[i - 1] || AsciiLower(p) == AsciiLower(name[i - 1]))
                {
                    matched[j] = previous[j - 1];
                }
                else
                {
                    matched[j] = false;
                }
            }

            bool[] swap = previous;
            previous = matched;
            matched = swap;
        }

        return previous[m];
    }

    /// <summary>
    /// Sorts part of a list the way tnfsd src/directory.c _mergesort does, including the order of equal keys.
    /// </summary>
    /// <param name="list">
    /// The list.
    /// </param>
    /// <param name="start">
    /// The first index of the part.
    /// </param>
    /// <param name="count">
    /// How many entries the part holds.
    /// </param>
    /// <param name="sortOptions">
    /// The TNFS_DIRSORT bits.
    /// </param>
    /// <remarks>
    /// tnfsd splits a linked list at its middle (the left half gets the extra entry when the count is odd),
    /// sorts both halves and merges them, taking the left entry only when the compare is below zero. For equal
    /// keys the right entry goes first, so this sort is not stable; the same split and the same rule are used
    /// here so equal keys come out in the same order.
    /// </remarks>
    private static void MergeSort(DirectoryEntry[] list, int start, int count, byte sortOptions)
    {
        if (count < 2)
        {
            return;
        }

        int leftCount = (count + 1) / 2;
        int rightCount = count - leftCount;
        MergeSort(list, start, leftCount, sortOptions);
        MergeSort(list, start + leftCount, rightCount, sortOptions);

        DirectoryEntry[] merged = new DirectoryEntry[count];
        int left = start;
        int leftEnd = start + leftCount;
        int right = leftEnd;
        int rightEnd = start + count;
        int at = 0;
        while (left < leftEnd && right < rightEnd)
        {
            if (Compare(list[left], list[right], sortOptions) < 0)
            {
                merged[at++] = list[left++];
            }
            else
            {
                merged[at++] = list[right++];
            }
        }
        while (left < leftEnd)
        {
            merged[at++] = list[left++];
        }
        while (right < rightEnd)
        {
            merged[at++] = list[right++];
        }

        merged.AsSpan().CopyTo(list.AsSpan(start, count));
    }

    /// <summary>
    /// Compares two entries as tnfsd src/directory.c _mergesort_merge does.
    /// </summary>
    /// <param name="left">
    /// The left entry.
    /// </param>
    /// <param name="right">
    /// The right entry.
    /// </param>
    /// <param name="sortOptions">
    /// The TNFS_DIRSORT bits.
    /// </param>
    /// <returns>
    /// Below zero when the left entry goes first.
    /// </returns>
    /// <remarks>
    /// Size and time are uint32_t values in tnfsd and are compared by subtracting them into an int, so two values
    /// more than 2^31 apart compare the wrong way round there; the same wrapping is done here. Names: strcmp
    /// (byte order) with CASE, else strcasecmp (each letter lowered first).
    /// </remarks>
    private static int Compare(DirectoryEntry left, DirectoryEntry right, byte sortOptions)
    {
        int r;
        if ((sortOptions & TnfsConstants.TNFS_DIRSORT_SIZE) != 0)
        {
            r = unchecked((int)(left.Size - right.Size));
        }
        else if ((sortOptions & TnfsConstants.TNFS_DIRSORT_MODIFIED) != 0)
        {
            r = unchecked((int)(left.ModifiedTime - right.ModifiedTime));
        }
        else if ((sortOptions & TnfsConstants.TNFS_DIRSORT_CASE) != 0)
        {
            r = string.CompareOrdinal(left.Name, right.Name);
        }
        else
        {
            r = CompareIgnoringCase(left.Name, right.Name);
        }

        if ((sortOptions & TnfsConstants.TNFS_DIRSORT_DESCENDING) != 0)
        {
            r = unchecked(r * -1);
        }

        return r;
    }

    /// <summary>
    /// Compares two names with each ASCII letter lowered first, as strcasecmp does.
    /// </summary>
    /// <param name="a">
    /// The first name.
    /// </param>
    /// <param name="b">
    /// The second name.
    /// </param>
    /// <returns>
    /// Below zero, zero or above zero.
    /// </returns>
    private static int CompareIgnoringCase(string a, string b)
    {
        int length = a.Length < b.Length ? a.Length : b.Length;
        for (int i = 0; i < length; i++)
        {
            int difference = AsciiLower(a[i]) - AsciiLower(b[i]);
            if (difference != 0)
            {
                return difference;
            }
        }
        return a.Length - b.Length;
    }

    /// <summary>
    /// Lowers an ASCII capital letter, as C tolower does in the C locale; any other character is left alone.
    /// </summary>
    /// <param name="c">
    /// The character.
    /// </param>
    /// <returns>
    /// The lowered character.
    /// </returns>
    private static char AsciiLower(char c)
    {
        return c >= 'A' && c <= 'Z' ? (char)(c + 32) : c;
    }

    /// <summary>
    /// Turns a time into the 32-bit seconds since 1970 that TNFS sends.
    /// </summary>
    /// <param name="time">
    /// The time in UTC, or null when the backend keeps none.
    /// </param>
    /// <returns>
    /// The seconds, cut to 32 bits as tnfsd stores them; 0 when no time is known.
    /// </returns>
    private static uint ToUnixTime(DateTime? time)
    {
        if (time == null)
        {
            return 0;
        }
        long seconds = new DateTimeOffset(DateTime.SpecifyKind(time.Value, DateTimeKind.Utc)).ToUnixTimeSeconds();
        return unchecked((uint)seconds);
    }

    /// <summary>
    /// Handle READDIRX command (0x18).
    /// Sends as many entries of an OPENDIRX list as are asked for and fit in one reply.
    /// </summary>
    /// <param name="request">
    /// The request. Data: the handle (1) and the most entries to send (1, 0 for as many as fit).
    /// </param>
    /// <returns>
    /// The reply: count (1), status (1, bit 0x01 when the list is used up), the position of the first entry
    /// (2, little-endian), then per entry flags (1), size (4), mtime (4), ctime (4), the name and a 0.
    /// </returns>
    /// <remarks>
    /// Follows tnfsd src/directory.c tnfs_readdirx. Wrong data length or a handle number out of range is EBADF.
    /// A handle with no list (not open, or opened with plain OPENDIR) answers EOF, as tnfsd does because it
    /// finds no current entry. tnfsd keeps the list of a closed OPENDIRX handle until the slot is reused, so a
    /// READDIRX after CLOSEDIR can still give entries there; here closing drops the list and READDIRX answers EOF.
    /// </remarks>
    public TnfsMessage HandleReadDirX(TnfsMessage request)
    {
        TnfsSession? session = _sessionManager.FindSessionAndValidateIP(
            request.Header.SessionId, request.Header.ClientIP!);

        if (session == null)
        {
            _logger.LogWarning("READDIRX: Invalid session 0x{SessionId:X4}",
                request.Header.SessionId);
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.EBADSESSION);
        }

        ReadOnlySpan<byte> data = request.Data.Span;
        if (data.Length != 2 || data[0] >= TnfsConstants.MAX_DHND_PER_CONN)
        {
            _logger.LogWarning("READDIRX: Bad request ({Length} bytes)", data.Length);
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.EBADF);
        }

        byte handle = data[0];
        int requested = data[1];
        ref DirectoryHandle dirHandle = ref session.DirectoryHandles[handle];
        DirectoryEntry[]? list = dirHandle.IsOpen && dirHandle.IsLoaded ? dirHandle.CachedEntries : null;

        if (list == null || dirHandle.CurrentPosition >= list.Length)
        {
            _logger.LogDebug("READDIRX: EOF for handle {Handle}", handle);
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.EOF);
        }

        // Header: count (1) + status (1) + position (2). Each entry: flags (1) + size (4) + mtime (4) +
        // ctime (4) + the terminating 0 (1) = 14 bytes plus the name. The reply is at most TNFS_MAX_PAYLOAD.
        const int headerSize = 4;
        const int entrySize = 14;
        Span<byte> reply = stackalloc byte[TnfsConstants.TNFS_MAX_PAYLOAD];
        reply[0] = 0;
        reply[1] = 0;
        int firstPosition = dirHandle.CurrentPosition;
        reply[2] = (byte)(firstPosition & 0xFF);
        reply[3] = (byte)((firstPosition >> 8) & 0xFF);

        int total = headerSize;
        int sent = 0;
        while (dirHandle.CurrentPosition < list.Length)
        {
            if (requested != 0 && sent >= requested)
            {
                break;
            }

            DirectoryEntry entry = list[dirHandle.CurrentPosition];
            int nameLength = Encoding.ASCII.GetByteCount(entry.Name);
            if (total + entrySize + nameLength > reply.Length)
            {
                break;
            }

            Span<byte> at = reply.Slice(total);
            at[0] = entry.Flags;
            WriteUInt32(at.Slice(1), entry.Size);
            WriteUInt32(at.Slice(5), entry.ModifiedTime);
            WriteUInt32(at.Slice(9), entry.CreatedTime);
            Encoding.ASCII.GetBytes(entry.Name, at.Slice(13));
            at[13 + nameLength] = 0;

            total += entrySize + nameLength;
            sent++;
            dirHandle.CurrentPosition++;
        }

        reply[0] = (byte)sent;
        if (dirHandle.CurrentPosition >= list.Length)
        {
            reply[1] |= TnfsConstants.TNFS_DIRSTATUS_EOF;
        }

        _logger.LogDebug("READDIRX: Session=0x{SessionId:X4}, Handle={Handle}, Sent={Sent}, Status=0x{Status:X2}",
            session.SessionId, handle, sent, reply[1]);

        return TnfsMessage.CreateResponse(request, TnfsReturnCode.SUCCESS, reply.Slice(0, total));
    }

    /// <summary>
    /// Handle TELLDIR command (0x15).
    /// Gives the position of the next entry of a folder handle.
    /// </summary>
    /// <param name="request">
    /// The request. Data: the handle (1).
    /// </param>
    /// <returns>
    /// The position, 4 bytes little-endian; at the end of the list it is the number of entries.
    /// </returns>
    /// <remarks>
    /// Follows tnfsd src/directory.c tnfs_telldir: data that is not exactly the handle, or a handle that is not
    /// open, is EBADF. For an OPENDIRX handle tnfsd gives the index of the current entry, as here. For a plain
    /// OPENDIR handle tnfsd gives the value of the C library telldir, which a client may only hand back to
    /// SEEKDIR; here it is the index too.
    /// </remarks>
    public TnfsMessage HandleTellDir(TnfsMessage request)
    {
        TnfsSession? session = _sessionManager.FindSessionAndValidateIP(
            request.Header.SessionId, request.Header.ClientIP!);

        if (session == null)
        {
            _logger.LogWarning("TELLDIR: Invalid session 0x{SessionId:X4}",
                request.Header.SessionId);
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.EBADSESSION);
        }

        ReadOnlySpan<byte> data = request.Data.Span;
        if (data.Length != 1 || data[0] >= TnfsConstants.MAX_DHND_PER_CONN || !session.DirectoryHandles[data[0]].IsOpen)
        {
            _logger.LogWarning("TELLDIR: Bad request or handle");
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.EBADF);
        }

        Span<byte> reply = stackalloc byte[4];
        WriteUInt32(reply, (uint)session.DirectoryHandles[data[0]].CurrentPosition);
        return TnfsMessage.CreateResponse(request, TnfsReturnCode.SUCCESS, reply);
    }

    /// <summary>
    /// Handle SEEKDIR command (0x16).
    /// Moves a folder handle to a position.
    /// </summary>
    /// <param name="request">
    /// The request. Data: the handle (1) and the position (4, little-endian).
    /// </param>
    /// <returns>
    /// Success with no data.
    /// </returns>
    /// <remarks>
    /// Follows tnfsd src/directory.c tnfs_seekdir: data that is not exactly 5 bytes, or a handle that is not open,
    /// is EBADF. A position past the end leaves the handle at the end (tnfsd's dirlist_get_node_at_index gives no
    /// entry there).
    /// </remarks>
    public TnfsMessage HandleSeekDir(TnfsMessage request)
    {
        TnfsSession? session = _sessionManager.FindSessionAndValidateIP(
            request.Header.SessionId, request.Header.ClientIP!);

        if (session == null)
        {
            _logger.LogWarning("SEEKDIR: Invalid session 0x{SessionId:X4}",
                request.Header.SessionId);
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.EBADSESSION);
        }

        ReadOnlySpan<byte> data = request.Data.Span;
        if (data.Length != 5 || data[0] >= TnfsConstants.MAX_DHND_PER_CONN || !session.DirectoryHandles[data[0]].IsOpen)
        {
            _logger.LogWarning("SEEKDIR: Bad request or handle");
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.EBADF);
        }

        ref DirectoryHandle dirHandle = ref session.DirectoryHandles[data[0]];
        uint position = (uint)(data[1] | (data[2] << 8) | (data[3] << 16) | (data[4] << 24));
        int count = dirHandle.CachedEntries?.Length ?? 0;
        dirHandle.CurrentPosition = position > (uint)count ? count : (int)position;

        _logger.LogDebug("SEEKDIR: Session=0x{SessionId:X4}, Handle={Handle}, Position={Position}",
            session.SessionId, data[0], position);

        return TnfsMessage.CreateResponse(request, TnfsReturnCode.SUCCESS);
    }

    /// <summary>
    /// Writes a 32-bit value little-endian.
    /// </summary>
    /// <param name="span">
    /// Where to write; at least 4 bytes.
    /// </param>
    /// <param name="value">
    /// The value.
    /// </param>
    private static void WriteUInt32(Span<byte> span, uint value)
    {
        span[0] = (byte)(value & 0xFF);
        span[1] = (byte)((value >> 8) & 0xFF);
        span[2] = (byte)((value >> 16) & 0xFF);
        span[3] = (byte)((value >> 24) & 0xFF);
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
        // tnfsd (src/directory.c, tnfs_closedir) answers EBADF unless the data is exactly the one handle byte.
        if (request.Data.Length != 1)
        {
            _logger.LogWarning("CLOSEDIR: Invalid packet size");
            return TnfsMessage.CreateResponse(request, TnfsReturnCode.EBADF);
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
