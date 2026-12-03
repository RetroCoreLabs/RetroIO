//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Net;
using RetroIO.Storage.Core;
using RetroIO.Protocols.Tnfs.Protocol;
using RetroIO.Protocols.Tnfs.Server;

namespace RetroIO.Protocols.Tnfs.Server;

/// <summary>
/// TNFS session state.
/// Tracks active session, open files, and directory handles.
/// </summary>
public sealed class TnfsSession
{
    /// <summary>
    /// Session ID (unique identifier).
    /// </summary>
    public ushort SessionId { get; init; }

    /// <summary>
    /// Client IP address.
    /// </summary>
    public IPAddress ClientIP { get; init; } = IPAddress.None;

    /// <summary>
    /// Authenticated user ID (Guid.Empty = UNKNOWN/anonymous)
    /// </summary>
    public Guid UserId { get; set; } = Guid.Empty;

    /// <summary>
    /// Username (for audit logging)
    /// </summary>
    public string Username { get; set; } = "UNKNOWN";

    /// <summary>
    /// Is authenticated user an admin (RetroIDP)?
    /// </summary>
    public bool IsAdmin { get; set; }

    /// <summary>
    /// Is user authenticated?
    /// </summary>
    public bool IsAuthenticated => UserId != Guid.Empty;

    /// <summary>
    /// Who is asking, passed with every call to the storage: the user ID, the user name and the groups
    /// of the mounted user. Made once when the session is made. A session with no user carries the
    /// anonymous context.
    /// </summary>
    public ISecurityContext Caller { get; init; } = AnonymousSecurityContext.Instance;

    /// <summary>
    /// The folders the session sees at <c>/</c> when the storage has folders set, or null when it has
    /// none, in which case the session sees its root folder as before. Made once at mount.
    /// </summary>
    public TnfsFolderView? Folders { get; init; }

    /// <summary>
    /// The mount point the client gave, used with <see cref="Folders"/>: every path the client sends is
    /// taken from here. <c>/</c> when the client mounted the top.
    /// </summary>
    public string MountPath { get; init; } = "/";

    /// <summary>
    /// True for an anonymous session (no user name at MOUNT): it may list and read, and every write,
    /// create, rename, delete and folder change is refused with EACCES (Ronny, 2026-12-01).
    /// </summary>
    public bool IsReadOnly { get; init; }

    /// <summary>
    /// Makes the context that says who is asking, for a mounted user or for no user.
    /// </summary>
    /// <param name="userId">
    /// The ID of the user, or an empty ID when the client gave no user.
    /// </param>
    /// <param name="username">
    /// The name of the user.
    /// </param>
    /// <param name="isAdmin">
    /// True when the user is an administrator.
    /// </param>
    /// <param name="groups">
    /// The IDs of the groups of the user, or null for none.
    /// </param>
    /// <returns>
    /// A user context with the ID in the "D" text form of the GUID, or the anonymous context when the ID is empty.
    /// </returns>
    public static ISecurityContext MakeCaller(Guid userId, string username, bool isAdmin, string[]? groups)
    {
        if (userId == Guid.Empty)
        {
            return AnonymousSecurityContext.Instance;
        }

        return new UserSecurityContext(userId.ToString("D"), username, groups, isAdmin);
    }

    /// <summary>
    /// Root directory path for this session.
    /// </summary>
    public string RootPath { get; init; } = "/";

    /// <summary>
    /// Session creation timestamp (UTC) — set once when the session is created, unlike
    /// LastContact which updates on every request.
    /// </summary>
    public DateTime CreatedAt { get; init; }

    /// <summary>
    /// Last contact timestamp (UTC).
    /// </summary>
    public DateTime LastContact { get; set; }

    /// <summary>
    /// Last sequence number received.
    /// </summary>
    public byte LastSequenceNumber { get; set; }

    /// <summary>
    /// Last message sent (for retry support).
    /// Cached to handle duplicate sequence numbers.
    /// </summary>
    public byte[] LastMessage { get; init; } = new byte[TnfsConstants.MAXMSGSZ];

    /// <summary>
    /// Length of last message sent.
    /// </summary>
    public int LastMessageLength { get; set; }

    /// <summary>
    /// TCP connection ID (0 if session uses UDP).
    /// </summary>
    public int TcpConnectionId { get; set; }

    /// <summary>
    /// Open file descriptors (FileStream objects).
    /// Index is the TNFS file descriptor number.
    /// Null = slot available.
    /// </summary>
    public FileStream?[] FileDescriptors { get; init; } = new FileStream?[TnfsConstants.MAX_FD_PER_CONN];

    /// <summary>
    /// Which open files were opened with the append flag (0x0008), by file descriptor number.
    /// </summary>
    /// <remarks>
    /// tnfsd hands the open flags to the POSIX open call, and there an append open puts every write
    /// at the end of the file, wherever the file position is.
    /// </remarks>
    public bool[] AppendDescriptors { get; init; } = new bool[TnfsConstants.MAX_FD_PER_CONN];

    /// <summary>
    /// Open directory handles.
    /// Index is the TNFS directory handle number.
    /// </summary>
    public DirectoryHandle[] DirectoryHandles { get; init; } = new DirectoryHandle[TnfsConstants.MAX_DHND_PER_CONN];

    /// <summary>
    /// Find first available file descriptor slot.
    /// Returns -1 if no slots available.
    /// </summary>
    public int FindFreeFileDescriptor()
    {
        for (int i = 0; i < FileDescriptors.Length; i++)
        {
            if (FileDescriptors[i] == null)
                return i;
        }
        return -1;
    }

    /// <summary>
    /// Find first available directory handle slot.
    /// Returns -1 if no slots available.
    /// </summary>
    public int FindFreeDirectoryHandle()
    {
        for (int i = 0; i < DirectoryHandles.Length; i++)
        {
            if (!DirectoryHandles[i].IsOpen)
                return i;
        }
        return -1;
    }

    /// <summary>
    /// Close all open file descriptors.
    /// Called when session is terminated.
    /// </summary>
    public void CloseAllFiles()
    {
        for (int i = 0; i < FileDescriptors.Length; i++)
        {
            if (FileDescriptors[i] != null)
            {
                try
                {
                    FileDescriptors[i]?.Dispose();
                }
                catch
                {
                    // Ignore errors during cleanup
                }
                FileDescriptors[i] = null;
                AppendDescriptors[i] = false;
            }
        }
    }

    /// <summary>
    /// Close all directory handles.
    /// Called when session is terminated.
    /// </summary>
    public void CloseAllDirectories()
    {
        for (int i = 0; i < DirectoryHandles.Length; i++)
        {
            DirectoryHandles[i].Close();
        }
    }

    /// <summary>
    /// Check if session has timed out.
    /// </summary>
    public bool IsExpired(TimeSpan timeout)
    {
        return DateTime.UtcNow - LastContact > timeout;
    }

    /// <summary>
    /// Returns the session as text.
    /// </summary>
    /// <returns>
    /// Text with the session ID in hex, the client IP, the root path and the last contact time.
    /// </returns>
    public override string ToString()
    {
        return $"Session 0x{SessionId:X4}: IP={ClientIP}, Root={RootPath}, LastContact={LastContact:HH:mm:ss}";
    }
}

/// <summary>
/// Directory handle state.
/// Tracks open directory, current position, and cached entries.
/// </summary>
public struct DirectoryHandle
{
    /// <summary>
    /// Is this handle currently open?
    /// </summary>
    public bool IsOpen { get; set; }

    /// <summary>
    /// True when OPENDIRX built the entry list (tnfsd's "loaded"). READDIRX answers only on such a handle; a
    /// plain OPENDIR handle also holds a list, for READDIR, TELLDIR and SEEKDIR, but READDIRX answers EOF on it.
    /// </summary>
    public bool IsLoaded { get; set; }

    /// <summary>
    /// Directory path.
    /// </summary>
    public string Path { get; set; }

    /// <summary>
    /// Directory options (for OPENDIRX).
    /// </summary>
    public byte DirectoryOptions { get; set; }

    /// <summary>
    /// Sort options (for OPENDIRX).
    /// </summary>
    public byte SortOptions { get; set; }

    /// <summary>
    /// Pattern filter (for OPENDIRX).
    /// </summary>
    public string? Pattern { get; set; }

    /// <summary>
    /// Timestamp when handle was opened.
    /// </summary>
    public DateTime OpenedAt { get; set; }

    /// <summary>
    /// The entries of the folder, read when the handle was opened: every name for plain OPENDIR, the filtered
    /// and sorted list for OPENDIRX. READDIR, READDIRX, TELLDIR and SEEKDIR all work on it.
    /// </summary>
    public DirectoryEntry[]? CachedEntries { get; set; }

    /// <summary>
    /// Index of the next entry in <see cref="CachedEntries"/>; the position TELLDIR gives and SEEKDIR sets.
    /// </summary>
    public int CurrentPosition { get; set; }

    /// <summary>
    /// Directory enumerator. The directory handler no longer sets it: READDIR reads <see cref="CachedEntries"/>.
    /// </summary>
    public IEnumerator<string>? Enumerator { get; set; }

    /// <summary>
    /// True when this handle lists the top folder of a session with <see cref="TnfsSession.Folders"/>:
    /// the entries are then the names of the folders shown there, not entries on the storage.
    /// </summary>
    public bool IsVirtualRoot { get; set; }

    /// <summary>
    /// Close directory handle and free resources.
    /// </summary>
    public void Close()
    {
        IsOpen = false;
        Enumerator?.Dispose();
        Enumerator = null;
        IsVirtualRoot = false;
        IsLoaded = false;
        CachedEntries = null;
        CurrentPosition = 0;
    }
}

/// <summary>
/// Directory entry with metadata (for READDIRX).
/// </summary>
public struct DirectoryEntry
{
    /// <summary>
    /// Gets or sets the entry name.
    /// </summary>
    public string Name { get; set; }
    /// <summary>
    /// Gets or sets the entry size.
    /// </summary>
    public uint Size { get; set; }
    /// <summary>
    /// Gets or sets the modified time.
    /// </summary>
    public uint ModifiedTime { get; set; }
    /// <summary>
    /// Gets or sets the created time.
    /// </summary>
    public uint CreatedTime { get; set; }
    /// <summary>
    /// Gets or sets the entry flags, made of the TNFS_DIRENTRY constants.
    /// </summary>
    public byte Flags { get; set; }

    /// <summary>
    /// Gets whether the directory flag is set.
    /// </summary>
    public bool IsDirectory => (Flags & TnfsConstants.TNFS_DIRENTRY_DIR) != 0;
    /// <summary>
    /// Gets whether the hidden flag is set.
    /// </summary>
    public bool IsHidden => (Flags & TnfsConstants.TNFS_DIRENTRY_HIDDEN) != 0;
    /// <summary>
    /// Gets whether the special flag is set.
    /// </summary>
    public bool IsSpecial => (Flags & TnfsConstants.TNFS_DIRENTRY_SPECIAL) != 0;
}
