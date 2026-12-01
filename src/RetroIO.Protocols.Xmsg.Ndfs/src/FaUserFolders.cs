//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;

using RetroIO.Server.Core.FileSystem;
using RetroIO.Storage.Core;

namespace RetroIO.Protocols.Xmsg.Ndfs
{
    /// <summary>
    /// The served root of a COSMOS file server: one folder per SINTRAN user under it, that user's
    /// files in it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>(ROLF)LETTER:SYMB</c> is <c>&lt;root&gt;\ROLF\LETTER.SYMB</c>. A user with no folder under the
    /// root does not exist: <see cref="ForUser(string)"/> returns null and the server answers SINTRAN error 39,
    /// "No such user name in main directory". The server never creates a user folder by itself; a user
    /// is made by creating the folder (Ronny, 2026-11-22: per-user always, no flat-folder setting).
    /// </para>
    /// <para>
    /// The folder name is matched without regard to case, as SINTRAN user names are. Each user's files
    /// are a <see cref="FolderFileStore"/>, made the first time the user is asked for and kept, so its
    /// file numbers stay the same for the life of the server.
    /// </para>
    /// </remarks>
    public sealed class FaUserFolders
    {
        /// <summary>
        /// The longest user name accepted: the reserve's 16-byte user field less its terminator.
        /// </summary>
        public const int MaxUserNameLength = 15;

        private readonly string _root;
        private readonly IFileSystemBackend? _backend;
        private readonly string _location;
        private readonly Dictionary<string, FolderFileStore> _stores =
            new Dictionary<string, FolderFileStore>(StringComparer.OrdinalIgnoreCase);
        private readonly object _gate = new object();

        // The shared layout: each user's files are in <root>/<USER>/<area>, not in <root>/<USER> itself.
        // Null for the old layout.
        private readonly string? _area;

        // Answers whether the shared user store knows a user, so a known user's area is made on first
        // use. Null: no folder is ever made, as before.
        private readonly Func<string, bool>? _userExists;

        /// <summary>
        /// Initialises the user folders over a local folder.
        /// </summary>
        /// <param name="rootFolder">
        /// The folder that holds one folder per user. It is created when it does not exist.
        /// </param>
        /// <exception cref="ArgumentException">
        /// Thrown when <paramref name="rootFolder"/> is empty.
        /// </exception>
        public FaUserFolders(string rootFolder)
        {
            if (string.IsNullOrWhiteSpace(rootFolder))
            {
                throw new ArgumentException("A root folder is required.", nameof(rootFolder));
            }

            _root = Path.GetFullPath(rootFolder);
            _location = _root;
            Directory.CreateDirectory(_root);
        }

        /// <summary>
        /// Initialises the user folders over any storage the backend reaches (TNFS, a mounts.json volume).
        /// </summary>
        /// <param name="backend">
        /// The storage.
        /// </param>
        /// <param name="rootFolder">
        /// The folder on that storage that holds one folder per user.
        /// </param>
        /// <param name="location">
        /// How the storage is named in logs, for example <c>tnfs:tnfs://host/cosmos</c>.
        /// </param>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="backend"/> is null.
        /// </exception>
        /// <exception cref="ArgumentException">
        /// Thrown when <paramref name="rootFolder"/> is empty.
        /// </exception>
        public FaUserFolders(IFileSystemBackend backend, string rootFolder, string location)
        {
            if (string.IsNullOrWhiteSpace(rootFolder))
            {
                throw new ArgumentException("A root folder is required.", nameof(rootFolder));
            }

            _backend = backend ?? throw new ArgumentNullException(nameof(backend));
            _root = backend.GetFullPath(rootFolder);
            _location = string.IsNullOrEmpty(location) ? _root : location;
            // The server does this for itself (start-up layout, the list of discs, finding users), not for a user, so it asks as the system.
            if (!backend.DirectoryExists(SystemSecurityContext.Instance, _root))
            {
                backend.CreateDirectory(SystemSecurityContext.Instance, _root);
            }
        }

        /// <summary>
        /// Initialises the user folders in the shared layout: user BOB's files are in
        /// <c>&lt;usersFolder&gt;/BOB/&lt;area&gt;</c> (for the COSMOS file server, <c>users/BOB/cosmos</c>).
        /// A user the shared user store knows gets that folder made on first use. Nothing is read or made
        /// on the storage until then, so the storage may be one that is made later
        /// (<see cref="FileSystemBackendSlot"/>).
        /// </summary>
        /// <param name="backend">
        /// The storage, with its rights check in front.
        /// </param>
        /// <param name="usersFolder">
        /// The folder on that storage that holds one folder per user (<c>&lt;root&gt;/users</c>).
        /// </param>
        /// <param name="location">
        /// How the storage is named in logs.
        /// </param>
        /// <param name="area">
        /// The area of each user's folder that holds these files, for example <c>cosmos</c>.
        /// </param>
        /// <param name="userExists">
        /// Answers whether the shared user store knows a user; null makes no folder by itself.
        /// </param>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="backend"/> is null.
        /// </exception>
        /// <exception cref="ArgumentException">
        /// Thrown when <paramref name="usersFolder"/> or <paramref name="area"/> is empty.
        /// </exception>
        public FaUserFolders(IFileSystemBackend backend, string usersFolder, string location, string area, Func<string, bool>? userExists)
        {
            if (string.IsNullOrWhiteSpace(usersFolder))
            {
                throw new ArgumentException("A users folder is required.", nameof(usersFolder));
            }

            if (string.IsNullOrWhiteSpace(area))
            {
                throw new ArgumentException("An area is required.", nameof(area));
            }

            _backend = backend ?? throw new ArgumentNullException(nameof(backend));
            _root = usersFolder;
            _location = string.IsNullOrEmpty(location) ? usersFolder : location;
            _area = area;
            _userExists = userExists;
        }

        /// <summary>
        /// Gets the area of each user's folder these files are in, or null for the old layout (the user
        /// folder itself).
        /// </summary>
        public string? Area
        {
            get { return _area; }
        }

        /// <summary>
        /// Gets the storage the user folders are on, as the file server reaches it (with the rights check
        /// in front when there is one), or null for a local folder served straight from disk.
        /// </summary>
        public IFileSystemBackend? Backend
        {
            get { return _backend; }
        }

        /// <summary>
        /// Gets the folder on <see cref="Backend"/> that holds one folder per user.
        /// </summary>
        public string Root
        {
            get { return _root; }
        }

        /// <summary>
        /// Gets or sets the folder settings of the rights check in front of these folders when that check
        /// belongs to the pack: its <see cref="StorageFolderSettings.CheckRights"/> follows the pack's
        /// security switch (<see cref="FaPack"/>). Null when the rights check reads somebody else's
        /// settings (a mounts.json volume) or there is none.
        /// </summary>
        public StorageFolderSettings? PackRights { get; set; }

        /// <summary>
        /// Gets where the user folders are, for logs.
        /// </summary>
        public string Location
        {
            get { return _location; }
        }

        /// <summary>
        /// Gets the files of one user.
        /// </summary>
        /// <param name="user">
        /// The SINTRAN user name, as the client sent it.
        /// </param>
        /// <returns>
        /// The user's files, or null when the name is not a valid user name or no folder of that name
        /// is under the root.
        /// </returns>
        public IFaFileStore? ForUser(string? user)
        {
            return OwnStore(user);
        }

        /// <summary>
        /// Gets the files of one user, reached by a caller who may be someone else: every storage call is
        /// made as the caller, so the rights check in front of the storage judges the caller (owner,
        /// friend or public) and not the user whose files these are.
        /// </summary>
        /// <param name="user">
        /// The SINTRAN user whose files are reached, as the client sent it.
        /// </param>
        /// <param name="caller">
        /// Who is asking: the user logged in on the conversation.
        /// </param>
        /// <returns>
        /// The user's files as the caller reaches them, or null when the name is not a valid user name or
        /// no folder of that name is under the root.
        /// </returns>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="caller"/> is null.
        /// </exception>
        public IFaFileStore? ForUser(string? user, ISecurityContext caller)
        {
            ArgumentNullException.ThrowIfNull(caller);

            // On the shared layout, (SHARED) is the caller's own shared folder, users/CALLER/shared, the
            // folder every protocol sees (Ronny, 2026-12-01). A real user called SHARED is not reachable
            // there.
            if (_area != null && user != null && string.Equals(user, SharedPseudoUser, StringComparison.OrdinalIgnoreCase))
            {
                FolderFileStore? shared = SharedStore(caller);
                return shared?.ForCaller(caller);
            }

            FolderFileStore? own = OwnStore(user);
            if (own == null || _backend == null)
            {
                // A local folder served straight from disk has no rights check to ask.
                return own;
            }

            return own.ForCaller(caller);
        }

        /// <summary>
        /// The user name COSMOS shows each user's own shared folder under on the shared layout: (SHARED).
        /// </summary>
        public const string SharedPseudoUser = "SHARED";

        /// <summary>
        /// Gets the store of the caller's own shared folder, users/CALLER/shared, made the first time.
        /// </summary>
        /// <param name="caller">
        /// Who is asking; the folder is theirs.
        /// </param>
        /// <returns>
        /// The store, or null when the caller has no user name that can be a folder name, or the user
        /// store does not know the caller.
        /// </returns>
        private FolderFileStore? SharedStore(ISecurityContext caller)
        {
            string? name = caller.UserDisplayName?.Trim();
            if (string.IsNullOrEmpty(name) || !IsValidUserName(name) || _backend == null
                || ReferenceEquals(caller, SystemSecurityContext.Instance) || ReferenceEquals(caller, AnonymousSecurityContext.Instance))
            {
                return null;
            }

            if (_userExists == null || !_userExists(name))
            {
                return null;
            }

            string key = SharedPseudoUser + ":" + name;
            lock (_gate)
            {
                if (_stores.TryGetValue(key, out FolderFileStore? known))
                {
                    return known;
                }

                ISecurityContext system = SystemSecurityContext.Instance;
                string userFolder = _backend.CombinePath(_root, name);
                if (!_backend.DirectoryExists(system, userFolder))
                {
                    _backend.CreateDirectory(system, userFolder);
                }

                string folder = _backend.CombinePath(userFolder, RetroIO.Server.Core.FileSystem.StorageLayout.SharedArea);
                if (!_backend.DirectoryExists(system, folder))
                {
                    _backend.CreateDirectory(system, folder);
                }

                FolderFileStore store = new FolderFileStore(_backend, folder, _location + "/" + name + "/" + RetroIO.Server.Core.FileSystem.StorageLayout.SharedArea, MakeCaller(name));
                _stores[key] = store;
                return store;
            }
        }

        /// <summary>
        /// Gets the store of a user's folder made as that user, made once and kept.
        /// </summary>
        /// <param name="user">
        /// The SINTRAN user name.
        /// </param>
        /// <returns>
        /// The store, or null when there is no such user.
        /// </returns>
        private FolderFileStore? OwnStore(string? user)
        {
            if (user == null || !IsValidUserName(user))
            {
                return null;
            }

            lock (_gate)
            {
                if (_stores.TryGetValue(user, out FolderFileStore? known))
                {
                    return known;
                }

                string? folder = FindUserFolder(user);
                if (folder == null)
                {
                    return null;
                }

                FolderFileStore store = _backend == null
                    ? new FolderFileStore(folder)
                    : new FolderFileStore(_backend, folder, _location + "/" + user, MakeCaller(user));
                _stores[user] = store;
                return store;
            }
        }

        /// <summary>
        /// Makes the context that says who is asking for a COSMOS user. COSMOS gives only the user name
        /// today, so the name is both the ID and the display name, and there are no groups.
        /// </summary>
        /// <param name="user">
        /// The SINTRAN user name.
        /// </param>
        /// <returns>
        /// A user context for the name.
        /// </returns>
        private static ISecurityContext MakeCaller(string user)
        {
            return new UserSecurityContext(user, user);
        }

        /// <summary>
        /// Lists the users: the folders under the root whose names can be user names.
        /// </summary>
        /// <returns>
        /// The folder names, in name order.
        /// </returns>
        public IReadOnlyList<string> ListUsers()
        {
            List<string> users = new List<string>();
            string[] folders = ListFolders();
            for (int i = 0; i < folders.Length; i++)
            {
                string name = LastPart(folders[i]);
                if (IsValidUserName(name))
                {
                    users.Add(name);
                }
            }

            // On the shared layout every named user also has (SHARED), their own shared folder.
            if (_area != null && !users.Contains(SharedPseudoUser))
            {
                users.Add(SharedPseudoUser);
            }

            users.Sort(StringComparer.OrdinalIgnoreCase);
            return users;
        }

        /// <summary>
        /// Tells whether a name can be a SINTRAN user name and is safe as a folder name.
        /// </summary>
        /// <param name="user">
        /// The name.
        /// </param>
        /// <returns>
        /// True for 1 to <see cref="MaxUserNameLength"/> letters, digits and hyphens.
        /// </returns>
        /// <remarks>
        /// Anything else is refused rather than cleaned, so a name like <c>..</c> or one with a
        /// separator can never reach the storage: a cleaned traversal attempt is still an attempt.
        /// </remarks>
        public static bool IsValidUserName(string user)
        {
            if (string.IsNullOrEmpty(user) || user.Length > MaxUserNameLength)
            {
                return false;
            }

            for (int i = 0; i < user.Length; i++)
            {
                char c = user[i];
                bool ok = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-';
                if (!ok)
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Gets the last part of a path, with either separator.
        /// </summary>
        private static string LastPart(string path)
        {
            string trimmed = path.TrimEnd('/', '\\');
            int cut = Math.Max(trimmed.LastIndexOf('/'), trimmed.LastIndexOf('\\'));
            return cut < 0 ? trimmed : trimmed.Substring(cut + 1);
        }

        /// <summary>
        /// Finds the folder for a user, matching the name without regard to case.
        /// </summary>
        private string? FindUserFolder(string user)
        {
            string[] folders = ListFolders();
            string? found = null;
            for (int i = 0; i < folders.Length; i++)
            {
                if (string.Equals(LastPart(folders[i]), user, StringComparison.OrdinalIgnoreCase))
                {
                    found = folders[i];
                    break;
                }
            }

            if (_area == null)
            {
                return found;
            }

            // The shared layout: the files are in the user's area. A user the shared user store knows
            // gets the folders made on first use; anybody else does not exist here, as before.
            ISecurityContext system = SystemSecurityContext.Instance;
            if (found == null)
            {
                if (_userExists == null || !_userExists(user))
                {
                    return null;
                }

                found = _backend!.CombinePath(_root, user);
                _backend.CreateDirectory(system, found);
            }

            string area = _backend!.CombinePath(found, _area);
            if (!_backend.DirectoryExists(system, area))
            {
                _backend.CreateDirectory(system, area);
            }

            return area;
        }

        /// <summary>
        /// Lists the folders directly under the root.
        /// </summary>
        private string[] ListFolders()
        {
            if (_backend == null)
            {
                return Directory.GetDirectories(_root);
            }

            List<string> folders = new List<string>();
            if (_area != null && !_backend.DirectoryExists(SystemSecurityContext.Instance, _root))
            {
                // The shared layout makes nothing until it is used: no users folder yet, no users.
                return folders.ToArray();
            }

            // The server does this for itself (start-up layout, the list of discs, finding users), not for a user, so it asks as the system.
            using (IEnumerator<string> entries = _backend.EnumerateFileSystemEntries(SystemSecurityContext.Instance, _root).GetEnumerator())
            {
                while (entries.MoveNext())
                {
                    if (_backend.IsDirectory(SystemSecurityContext.Instance, entries.Current))
                    {
                        folders.Add(entries.Current);
                    }
                }
            }

            return folders.ToArray();
        }
    }
}
