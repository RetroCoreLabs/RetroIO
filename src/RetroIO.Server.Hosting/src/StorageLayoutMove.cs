//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using RetroIO.Protocols.Xmsg.Ndfs;
using RetroIO.Server.Core.FileSystem;
using RetroIO.Storage.Core;

namespace RetroIO.Server.Hosting;

/// <summary>
/// The folders today's files are in, before they are moved into the storage's shared layout.
/// </summary>
public sealed class StorageLayoutSources
{
    /// <summary>
    /// Gets or sets the folder the TNFS server served, or null when there is none to move.
    /// </summary>
    public string? TnfsRoot { get; set; }

    /// <summary>
    /// Gets or sets the folder that held the Econet disc folders (0RetroSrv and so on), or null.
    /// </summary>
    public string? EconetRoot { get; set; }

    /// <summary>
    /// Gets or sets the folder settings of the storage: its home folder pattern and public folder say
    /// which old folders were whose. Null: there were none.
    /// </summary>
    public StorageFolderSettings? Folders { get; set; }

    /// <summary>
    /// Gets the folders of the COSMOS file server that hold one folder per user: the single folder store
    /// and each folder pack. Disk images are not listed here; they keep their own layout.
    /// </summary>
    public List<string> CosmosFolders { get; } = new List<string>();
}

/// <summary>
/// What happens to one file or folder when today's files are moved into the shared layout.
/// </summary>
public sealed class StorageLayoutMoveItem
{
    /// <summary>
    /// Creates an item.
    /// </summary>
    /// <param name="server">
    /// The server whose folder it is in: tnfs, econet or cosmos.
    /// </param>
    /// <param name="from">
    /// Where it is now.
    /// </param>
    /// <param name="to">
    /// Where it goes, or empty when it is not moved.
    /// </param>
    /// <param name="notMovedBecause">
    /// Why it is not moved, or null when it is.
    /// </param>
    public StorageLayoutMoveItem(string server, string from, string to, string? notMovedBecause)
    {
        Server = server;
        From = from;
        To = to;
        NotMovedBecause = notMovedBecause;
    }

    /// <summary>
    /// Gets the server whose folder it is in: tnfs, econet or cosmos.
    /// </summary>
    public string Server { get; }

    /// <summary>
    /// Gets where it is now, in the storage's own form.
    /// </summary>
    public string From { get; }

    /// <summary>
    /// Gets where it goes, in the storage's own form, or empty when it is not moved.
    /// </summary>
    public string To { get; }

    /// <summary>
    /// Gets why it is not moved, or null when it is (or will be) moved.
    /// </summary>
    public string? NotMovedBecause { get; private set; }

    /// <summary>
    /// Gets a value telling whether the move was made (only after <see cref="StorageLayoutMove.Apply"/>).
    /// </summary>
    public bool Done { get; private set; }

    /// <summary>
    /// Marks the move as made.
    /// </summary>
    internal void MarkDone()
    {
        Done = true;
    }

    /// <summary>
    /// Marks the move as failed, with the reason.
    /// </summary>
    /// <param name="reason">
    /// Why it failed.
    /// </param>
    internal void MarkFailed(string reason)
    {
        NotMovedBecause = reason;
    }
}

/// <summary>
/// Moves today's files into the storage's shared layout (users/USER/econet, cosmos, tnfs, shared, and
/// public), once, when asked. <see cref="Plan"/> only lists the moves and changes nothing (the dry run);
/// <see cref="Apply"/> makes them. Nothing here ever runs by itself.
/// </summary>
/// <remarks>
/// <para>
/// The rules (written for Ronny, 2026-12-01, in docfx storage/layout.md):
/// </para>
/// <list type="bullet">
/// <item><description>TNFS: a user's home from the home folder pattern goes to users/USER/tnfs; the public folder to public; everything else at the top of the TNFS folder to public/NAME.</description></item>
/// <item><description>Econet disc 0: a user's home from the home folder pattern goes to users/USER/econet; everything else at the top of the disc to the root itself, so $.Library stays $.Library; the shared USER folder is not moved, because it belongs to every user at once.</description></item>
/// <item><description>Econet discs other than 0: not moved; the layout serves one disc.</description></item>
/// <item><description>COSMOS: each user folder of a folder store goes to users/USER/cosmos.</description></item>
/// </list>
/// <para>
/// Nothing is overwritten: when the target is there, a folder is merged one level down, and a name that
/// is there already is listed as not moved. Disk images are never touched. Every call is made as the
/// server itself (the system), through the shared storage, so the moved files keep their stored rights.
/// </para>
/// </remarks>
public static class StorageLayoutMove
{
    /// <summary>
    /// Lists every move, without changing anything.
    /// </summary>
    /// <param name="storage">
    /// The shared storage.
    /// </param>
    /// <param name="root">
    /// The storage's one root, in the storage's own form.
    /// </param>
    /// <param name="sources">
    /// Where today's files are.
    /// </param>
    /// <returns>
    /// One item per file or folder: moved, or not moved with the reason.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="storage"/> or <paramref name="sources"/> is null.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="root"/> is empty.
    /// </exception>
    public static List<StorageLayoutMoveItem> Plan(IFileSystemBackend storage, string root, StorageLayoutSources sources)
    {
        ArgumentNullException.ThrowIfNull(storage);
        ArgumentNullException.ThrowIfNull(sources);
        if (string.IsNullOrWhiteSpace(root))
        {
            throw new ArgumentException("The root is required.", nameof(root));
        }

        List<StorageLayoutMoveItem> plan = new List<StorageLayoutMoveItem>();
        Planner planner = new Planner(storage, root.Trim(), plan);
        planner.Tnfs(sources.TnfsRoot, sources.Folders);
        planner.Econet(sources.EconetRoot, sources.Folders);
        for (int i = 0; i < sources.CosmosFolders.Count; i++)
        {
            planner.Cosmos(sources.CosmosFolders[i]);
        }

        return plan;
    }

    /// <summary>
    /// Makes the moves of a plan from <see cref="Plan"/>. A move that fails is marked with the reason and
    /// the rest go on; nothing is undone.
    /// </summary>
    /// <param name="storage">
    /// The shared storage.
    /// </param>
    /// <param name="plan">
    /// The plan.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="storage"/> or <paramref name="plan"/> is null.
    /// </exception>
    public static void Apply(IFileSystemBackend storage, List<StorageLayoutMoveItem> plan)
    {
        ArgumentNullException.ThrowIfNull(storage);
        ArgumentNullException.ThrowIfNull(plan);
        ISecurityContext system = SystemSecurityContext.Instance;
        for (int i = 0; i < plan.Count; i++)
        {
            StorageLayoutMoveItem item = plan[i];
            if (item.NotMovedBecause != null)
            {
                continue;
            }

            try
            {
                if (storage.DirectoryExists(system, item.To) || storage.FileExists(system, item.To))
                {
                    item.MarkFailed("The target is there now; nothing is overwritten.");
                    continue;
                }

                string? parent = ParentOf(item.To);
                if (parent != null && !storage.DirectoryExists(system, parent))
                {
                    storage.CreateDirectory(system, parent);
                }

                if (storage.IsDirectory(system, item.From))
                {
                    storage.MoveDirectory(system, item.From, item.To);
                }
                else
                {
                    storage.MoveFile(system, item.From, item.To);
                }

                item.MarkDone();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException)
            {
                // Recorded on the item and reported to the caller; the other moves go on.
                item.MarkFailed("The move failed: " + ex.Message);
            }
        }
    }

    /// <summary>
    /// The folder a path is in, by its last forward slash or backslash; null at the top.
    /// </summary>
    private static string? ParentOf(string path)
    {
        string trimmed = path.TrimEnd('/', '\\');
        int cut = Math.Max(trimmed.LastIndexOf('/'), trimmed.LastIndexOf('\\'));
        return cut <= 0 ? null : trimmed.Substring(0, cut);
    }

    /// <summary>
    /// Builds the list, one server at a time.
    /// </summary>
    private sealed class Planner
    {
        private readonly IFileSystemBackend _storage;
        private readonly string _root;
        private readonly List<StorageLayoutMoveItem> _plan;
        private readonly ISecurityContext _system = SystemSecurityContext.Instance;

        public Planner(IFileSystemBackend storage, string root, List<StorageLayoutMoveItem> plan)
        {
            _storage = storage;
            _root = root;
            _plan = plan;
        }

        public void Tnfs(string? tnfsRoot, StorageFolderSettings? folders)
        {
            if (!Present("tnfs", tnfsRoot))
            {
                return;
            }

            string? homeTop = PatternTop(folders?.HomeFolderPattern, out string? homeParent);
            string? publicFolder = Clean(folders?.PublicFolder);
            List<string> entries = List(tnfsRoot!);
            for (int i = 0; i < entries.Count; i++)
            {
                string entry = entries[i];
                string name = _storage.GetFileName(entry);
                if (homeTop != null && string.Equals(name, homeTop, StringComparison.OrdinalIgnoreCase))
                {
                    Homes("tnfs", _storage.CombinePath(tnfsRoot!, homeParent!), StorageLayout.TnfsArea);
                    continue;
                }

                if (publicFolder != null && string.Equals(name, publicFolder, StringComparison.OrdinalIgnoreCase))
                {
                    Merge("tnfs", entry, Target(StorageLayout.PublicFolder));
                    continue;
                }

                Into("tnfs", entry, Target(StorageLayout.PublicFolder + "/" + name));
            }
        }

        public void Econet(string? econetRoot, StorageFolderSettings? folders)
        {
            if (!Present("econet", econetRoot))
            {
                return;
            }

            string? homeTop = PatternTop(folders?.HomeFolderPattern, out string? homeParent);
            List<string> discs = List(econetRoot!);
            for (int d = 0; d < discs.Count; d++)
            {
                string disc = discs[d];
                string discName = _storage.GetFileName(disc);
                if (!_storage.IsDirectory(_system, disc) || discName.Length == 0 || !IsHex(discName[0]))
                {
                    _plan.Add(new StorageLayoutMoveItem("econet", disc, string.Empty, "Not a disc folder (a disc folder starts with its number, 0 to F)."));
                    continue;
                }

                if (discName[0] != '0')
                {
                    _plan.Add(new StorageLayoutMoveItem("econet", disc, string.Empty, "Only disc 0 is moved: the layout serves the root as one disc."));
                    continue;
                }

                List<string> entries = List(disc);
                for (int i = 0; i < entries.Count; i++)
                {
                    string entry = entries[i];
                    string name = _storage.GetFileName(entry);
                    if (string.Equals(name, "USER", StringComparison.OrdinalIgnoreCase))
                    {
                        _plan.Add(new StorageLayoutMoveItem("econet", entry, string.Empty,
                            "The shared USER folder belongs to every user at once, so there is no one user to give it to."));
                        continue;
                    }

                    if (homeTop != null && string.Equals(name, homeTop, StringComparison.OrdinalIgnoreCase))
                    {
                        Homes("econet", _storage.CombinePath(disc, homeParent!), StorageLayout.EconetArea);
                        continue;
                    }

                    // The root is the disc's $ now, so $.Library stays $.Library.
                    Into("econet", entry, Target(name));
                }
            }
        }

        public void Cosmos(string folder)
        {
            if (!Present("cosmos", folder))
            {
                return;
            }

            List<string> entries = List(folder);
            for (int i = 0; i < entries.Count; i++)
            {
                string entry = entries[i];
                string name = _storage.GetFileName(entry);
                if (!_storage.IsDirectory(_system, entry) || !FaUserFolders.IsValidUserName(name))
                {
                    _plan.Add(new StorageLayoutMoveItem("cosmos", entry, string.Empty, "Not a user folder (a user folder is named after a SINTRAN user)."));
                    continue;
                }

                Merge("cosmos", entry, Target(StorageLayout.AreaOf(name, StorageLayout.CosmosArea)!));
            }
        }

        // Each folder under the parent of the home pattern is one user's home: its files go to that user's area.
        private void Homes(string server, string parent, string area)
        {
            if (!_storage.DirectoryExists(_system, parent))
            {
                return;
            }

            List<string> homes = List(parent);
            for (int i = 0; i < homes.Count; i++)
            {
                string home = homes[i];
                string user = _storage.GetFileName(home);
                string? relative = StorageLayout.AreaOf(user, area);
                if (!_storage.IsDirectory(_system, home) || relative == null)
                {
                    _plan.Add(new StorageLayoutMoveItem(server, home, string.Empty, "Not a user's home folder."));
                    continue;
                }

                Merge(server, home, Target(relative));
            }
        }

        // A folder into a target folder: the whole folder when the target is not there, else each entry
        // one level down, never over a name that is there.
        private void Merge(string server, string from, string to)
        {
            if (!_storage.DirectoryExists(_system, to))
            {
                _plan.Add(new StorageLayoutMoveItem(server, from, to, null));
                return;
            }

            List<string> entries = List(from);
            for (int i = 0; i < entries.Count; i++)
            {
                Into(server, entries[i], _storage.CombinePath(to, _storage.GetFileName(entries[i])));
            }
        }

        // One file or folder to one target, never over a name that is there.
        private void Into(string server, string from, string to)
        {
            if (_storage.DirectoryExists(_system, to) || _storage.FileExists(_system, to))
            {
                _plan.Add(new StorageLayoutMoveItem(server, from, to, "The target is there already; nothing is overwritten."));
                return;
            }

            _plan.Add(new StorageLayoutMoveItem(server, from, to, null));
        }

        private bool Present(string server, string? folder)
        {
            if (string.IsNullOrWhiteSpace(folder))
            {
                return false;
            }

            if (!_storage.DirectoryExists(_system, folder))
            {
                _plan.Add(new StorageLayoutMoveItem(server, folder, string.Empty, "Not found on the shared storage (it is missing, or on another storage)."));
                return false;
            }

            if (string.Equals(_storage.GetFullPath(folder).TrimEnd('/', '\\'), _storage.GetFullPath(_root).TrimEnd('/', '\\'), StringComparison.OrdinalIgnoreCase))
            {
                // Already the root: nothing to move.
                return false;
            }

            return true;
        }

        private string Target(string relative)
        {
            // One part at a time, so the path uses the storage's own separator.
            string[] parts = relative.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            string path = _root;
            for (int i = 0; i < parts.Length; i++)
            {
                path = _storage.CombinePath(path, parts[i]);
            }

            return path;
        }

        private List<string> List(string folder)
        {
            List<string> entries = new List<string>();
            using (IEnumerator<string> e = _storage.EnumerateFileSystemEntries(_system, folder).GetEnumerator())
            {
                while (e.MoveNext())
                {
                    entries.Add(e.Current);
                }
            }

            entries.Sort(StringComparer.OrdinalIgnoreCase);
            return entries;
        }

        // The first folder of a home pattern such as home/{user}, and the part before {user}; null when the
        // pattern is empty or {user} is not its last part (such a home cannot be found by listing a folder).
        private static string? PatternTop(string? pattern, out string? parent)
        {
            parent = null;
            string? clean = Clean(pattern);
            if (clean == null || !clean.EndsWith("/" + StorageFolderSettings.UserToken, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            parent = clean.Substring(0, clean.Length - StorageFolderSettings.UserToken.Length - 1);
            if (parent.Contains(StorageFolderSettings.UserToken, StringComparison.OrdinalIgnoreCase))
            {
                parent = null;
                return null;
            }

            int slash = parent.IndexOf('/');
            return slash < 0 ? parent : parent.Substring(0, slash);
        }

        private static string? Clean(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return null;
            }

            string clean = path.Replace('\\', '/').Trim('/');
            return clean.Length == 0 ? null : clean;
        }

        private static bool IsHex(char c)
        {
            return (c >= '0' && c <= '9') || (c >= 'A' && c <= 'F') || (c >= 'a' && c <= 'f');
        }
    }
}
