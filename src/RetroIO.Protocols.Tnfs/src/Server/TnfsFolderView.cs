//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using RetroIO.Protocols.Tnfs.Protocol;
using RetroIO.Server.Core.FileSystem;
using RetroIO.Storage.Core;

namespace RetroIO.Protocols.Tnfs.Server;

/// <summary>
/// What a client path turned out to be.
/// </summary>
public enum TnfsPathKind
{
    /// <summary>
    /// A real place on the storage.
    /// </summary>
    Real,

    /// <summary>
    /// The top folder <c>/</c> of a session that shows the storage's folders (home, public and the mapped
    /// folders). It is not a place on the storage; it only lists those folders.
    /// </summary>
    VirtualRoot,

    /// <summary>
    /// A name in the top folder that is none of the folders shown there.
    /// </summary>
    NotFound,

    /// <summary>
    /// A path that leaves the folder it belongs to.
    /// </summary>
    Denied,
}

/// <summary>
/// The folders one TNFS session sees at <c>/</c> when the storage has folders set
/// (<see cref="StorageFolderSettings"/>): the user's home as <c>home</c>, the public folder as
/// <c>public</c>, and each mapped folder under its own name. Paths below them map to the real places.
/// Made once when the session is mounted.
/// </summary>
/// <remarks>
/// FujiNet and Spectranet both open folders and move through them with full paths in each request
/// (OPENDIR, OPEN and STAT carry the whole path from the mount point), so a top folder that only
/// lists other folders works for both.
/// </remarks>
public sealed class TnfsFolderView
{
    private readonly string[] _names;
    private readonly string[] _targets;

    private TnfsFolderView(string[] names, string[] targets)
    {
        _names = names;
        _targets = targets;
    }

    /// <summary>
    /// Gets how many folders the top folder shows.
    /// </summary>
    public int Count => _names.Length;

    /// <summary>
    /// Gets the name of one folder shown at the top.
    /// </summary>
    /// <param name="index">
    /// The position, from 0.
    /// </param>
    /// <returns>
    /// The name the client sees.
    /// </returns>
    public string NameAt(int index) => _names[index];

    /// <summary>
    /// Gets the place on the storage one folder shown at the top maps to.
    /// </summary>
    /// <param name="index">
    /// The position, from 0.
    /// </param>
    /// <returns>
    /// The full path in the backend's own form.
    /// </returns>
    public string TargetAt(int index) => _targets[index];

    /// <summary>
    /// Makes the view for one session.
    /// </summary>
    /// <param name="settings">
    /// The folder settings of the storage, or null when it has none.
    /// </param>
    /// <param name="fileSystem">
    /// The storage.
    /// </param>
    /// <param name="servedRoot">
    /// The folder the TNFS server serves; every folder setting is relative to it.
    /// </param>
    /// <param name="userName">
    /// The name of the session's user (the mounted user or the default user), or null when it has none.
    /// A session without a user has no home folder.
    /// </param>
    /// <returns>
    /// The view, or null when no folder is set, in which case the session sees the served folder as before.
    /// </returns>
    public static TnfsFolderView? Build(StorageFolderSettings? settings, IFileSystemBackend fileSystem, string servedRoot, string? userName)
    {
        return Build(settings, fileSystem, servedRoot, userName, false);
    }

    /// <summary>
    /// Makes the view for one session, in the storage's shared layout when the served folder is its root.
    /// </summary>
    /// <param name="settings">
    /// The folder settings of the storage, or null when it has none.
    /// </param>
    /// <param name="fileSystem">
    /// The storage.
    /// </param>
    /// <param name="servedRoot">
    /// The folder the TNFS server serves; every folder setting is relative to it.
    /// </param>
    /// <param name="userName">
    /// The name of the session's user (the mounted user or the default user), or null when it has none.
    /// A session without a user has no home folder.
    /// </param>
    /// <param name="sharedLayout">
    /// True when the served folder is the storage's one root with the shared layout under it. Then
    /// <c>/</c> always shows <c>home</c> (the user's <c>users/&lt;USER&gt;/tnfs</c>, unless the home folder
    /// pattern says otherwise), <c>shared</c> (the user's <c>users/&lt;USER&gt;/shared</c>), <c>public</c>
    /// (the <c>public</c> folder, unless the public folder setting says otherwise) and the mapped folders;
    /// the user's folders are made on the first mount. A session without a user sees only
    /// <c>public</c> and the mapped folders.
    /// </param>
    /// <returns>
    /// The view, or null when no folder is set and the layout is not used, in which case the session
    /// sees the served folder as before.
    /// </returns>
    public static TnfsFolderView? Build(StorageFolderSettings? settings, IFileSystemBackend fileSystem, string servedRoot, string? userName, bool sharedLayout)
    {
        if (!sharedLayout && (settings == null || !settings.HasFolders()))
        {
            return null;
        }

        List<string> names = new List<string>();
        List<string> targets = new List<string>();
        if (sharedLayout)
        {
            AddLayout(names, targets, settings, fileSystem, servedRoot, userName);
        }
        else
        {
            Add(names, targets, fileSystem, servedRoot, "home", settings!.HomeFolderOf(userName));
            Add(names, targets, fileSystem, servedRoot, "public", settings.PublicFolder);
        }

        if (settings == null)
        {
            return new TnfsFolderView(names.ToArray(), targets.ToArray());
        }

        List<StorageMappedFolder>? mapped = settings.MappedFolders;
        if (mapped != null)
        {
            for (int i = 0; i < mapped.Count; i++)
            {
                Add(names, targets, fileSystem, servedRoot, mapped[i].Name, mapped[i].Path);
            }
        }

        return new TnfsFolderView(names.ToArray(), targets.ToArray());
    }

    /// <summary>
    /// Finds where a client path is.
    /// </summary>
    /// <param name="fileSystem">
    /// The storage.
    /// </param>
    /// <param name="clientPath">
    /// The path as the client sees it, from <c>/</c>.
    /// </param>
    /// <param name="fullPath">
    /// Receives the place on the storage when the result is <see cref="TnfsPathKind.Real"/>; otherwise empty.
    /// </param>
    /// <returns>
    /// What the path is.
    /// </returns>
    public TnfsPathKind Resolve(IFileSystemBackend fileSystem, string clientPath, out string fullPath)
    {
        fullPath = string.Empty;
        string path = clientPath.Replace('\\', '/').Trim('/');
        if (path.Length == 0 || path == ".")
        {
            return TnfsPathKind.VirtualRoot;
        }

        int slash = path.IndexOf('/');
        string first = slash < 0 ? path : path.Substring(0, slash);
        string rest = slash < 0 ? string.Empty : path.Substring(slash + 1);
        for (int i = 0; i < _names.Length; i++)
        {
            if (!string.Equals(_names[i], first, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // Below a shown folder, the same rule as every TNFS path: it must stay inside that folder,
            // by text and after following links.
            if (rest.Length == 0)
            {
                fullPath = _targets[i];
                return TnfsPathKind.Real;
            }

            if (!PathValidator.IsPathSafe(rest, _targets[i], fileSystem))
            {
                return TnfsPathKind.Denied;
            }

            fullPath = fileSystem.CombinePath(_targets[i], rest);
            return TnfsPathKind.Real;
        }

        return TnfsPathKind.NotFound;
    }

    /// <summary>
    /// Adds <c>home</c>, <c>shared</c> and <c>public</c> of the shared layout, making the folders that are
    /// missing. The server makes them for the user, so it asks as the system.
    /// </summary>
    private static void AddLayout(List<string> names, List<string> targets, StorageFolderSettings? settings, IFileSystemBackend fileSystem, string servedRoot, string? userName)
    {
        string? home = settings?.HomeFolderOf(userName) ?? StorageLayout.AreaOf(userName, StorageLayout.TnfsArea);
        string? shared = StorageLayout.AreaOf(userName, StorageLayout.SharedArea);
        string publicFolder = string.IsNullOrWhiteSpace(settings?.PublicFolder) ? StorageLayout.PublicFolder : settings!.PublicFolder!;
        StorageLayout.EnsureTop(fileSystem, servedRoot);
        AddMade(names, targets, fileSystem, servedRoot, "home", home);
        AddMade(names, targets, fileSystem, servedRoot, StorageLayout.SharedArea, shared);
        AddMade(names, targets, fileSystem, servedRoot, "public", publicFolder);
    }

    /// <summary>
    /// Makes a folder of the shared layout when it is missing, then adds it. A folder that would leave the
    /// served folder is neither made nor shown.
    /// </summary>
    private static void AddMade(List<string> names, List<string> targets, IFileSystemBackend fileSystem, string servedRoot, string name, string? relative)
    {
        if (string.IsNullOrWhiteSpace(relative))
        {
            return;
        }

        string trimmed = relative!.Replace('\\', '/').Trim('/');
        if (trimmed.Length == 0 || !PathValidator.IsPathSafe(trimmed, servedRoot, fileSystem))
        {
            return;
        }

        StorageLayout.EnsureFolder(fileSystem, servedRoot, trimmed);
        Add(names, targets, fileSystem, servedRoot, name, trimmed);
    }

    private static void Add(List<string> names, List<string> targets, IFileSystemBackend fileSystem, string servedRoot, string name, string? relative)
    {
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(relative))
        {
            return;
        }

        string trimmed = relative!.Replace('\\', '/').Trim('/');

        // A setting that points outside the served folder is not shown: the served folder is the
        // most a TNFS client can ever reach.
        if (trimmed.Length == 0 || !PathValidator.IsPathSafe(trimmed, servedRoot, fileSystem))
        {
            return;
        }

        names.Add(name.Trim());
        targets.Add(fileSystem.CombinePath(servedRoot, trimmed));
    }
}

/// <summary>
/// Turns the path a TNFS client sends into a place on the storage, for every command.
/// </summary>
public static class TnfsPaths
{
    /// <summary>
    /// Finds where a client path is for a session.
    /// </summary>
    /// <param name="fileSystem">
    /// The storage.
    /// </param>
    /// <param name="session">
    /// The session the path belongs to.
    /// </param>
    /// <param name="path">
    /// The path the client sent.
    /// </param>
    /// <param name="fullPath">
    /// Receives the place on the storage when the result is <see cref="TnfsPathKind.Real"/>.
    /// </param>
    /// <returns>
    /// What the path is. A session without folders gives only <see cref="TnfsPathKind.Real"/> or
    /// <see cref="TnfsPathKind.Denied"/>, the same answer as before folders existed.
    /// </returns>
    public static TnfsPathKind Resolve(IFileSystemBackend fileSystem, TnfsSession session, string path, out string fullPath)
    {
        TnfsFolderView? folders = session.Folders;
        if (folders == null)
        {
            // No folders set: the session root, exactly as before.
            fullPath = fileSystem.CombinePath(session.RootPath, path.TrimStart('/'));
            return PathValidator.IsPathSafe(path, session.RootPath, fileSystem) ? TnfsPathKind.Real : TnfsPathKind.Denied;
        }

        return folders.Resolve(fileSystem, session.MountPath.TrimEnd('/') + "/" + path.TrimStart('/'), out fullPath);
    }

    /// <summary>
    /// The answer for a command that needs a real place and did not get one.
    /// </summary>
    /// <param name="kind">
    /// What the path was.
    /// </param>
    /// <returns>
    /// ENOENT for a name that is not there; EACCES for a path that leaves its folder and for the top
    /// folder of a session with folders, which cannot be written to.
    /// </returns>
    public static TnfsReturnCode Refusal(TnfsPathKind kind)
    {
        return kind == TnfsPathKind.NotFound ? TnfsReturnCode.ENOENT : TnfsReturnCode.EACCES;
    }
}
