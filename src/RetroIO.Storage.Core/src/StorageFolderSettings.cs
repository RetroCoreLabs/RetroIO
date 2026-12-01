//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;

namespace RetroIO.Storage.Core
{
    /// <summary>
    /// The folders a storage offers its users, and the user a client without a user name gets. Set per
    /// storage (per configured back end), not per server, so every server that serves the storage sees
    /// the same folders.
    /// </summary>
    /// <remarks>
    /// Every path here is relative to the folder the server serves from this storage (for TNFS its
    /// served folder, for Econet the root of the disc). With nothing set, every server behaves exactly as
    /// it did before these settings existed. Rights are not checked with these settings yet.
    /// </remarks>
    public sealed class StorageFolderSettings : System.Text.Json.Serialization.IJsonOnDeserialized
    {
        /// <summary>
        /// The text in <see cref="HomeFolderPattern"/> that is replaced by the user name.
        /// </summary>
        public const string UserToken = "{user}";

        /// <summary>
        /// Gets or sets the one root folder of this storage that every file server uses (TNFS, Econet, the
        /// COSMOS file server and the management browse), in the storage's own form. Under it is the
        /// shared layout: <c>users/&lt;USER&gt;/econet</c>, <c>users/&lt;USER&gt;/cosmos</c>,
        /// <c>users/&lt;USER&gt;/tnfs</c>, <c>users/&lt;USER&gt;/shared</c> and <c>public</c>. Empty means
        /// every server keeps its own root, as before (TNFS its tnfs-root, Econet its econet-root, each
        /// COSMOS pack its own folder). A server whose own root is given on the command line or in
        /// appsettings.json (<c>Tnfs:RootDirectory</c>, <c>Econet:RootDirectory</c>) or a COSMOS file
        /// server with its own single store keeps that one instead. Read at start-up: a change takes effect
        /// after a restart.
        /// </summary>
        public string? Root { get; set; }

        /// <summary>
        /// Tells whether the storage has one root with the shared layout under it (<see cref="Root"/> is set).
        /// </summary>
        /// <returns>
        /// True when <see cref="Root"/> is set.
        /// </returns>
        public bool UsesLayout()
        {
            return !string.IsNullOrWhiteSpace(Root);
        }

        /// <summary>
        /// Gets or sets where each user's home folder is, with <c>{user}</c> standing for the user name, for
        /// example <c>home/{user}</c>. Empty means users have no home folder here: TNFS shows no <c>home</c>
        /// and Econet keeps its own rule (the USER folder of the disc, or the disc root).
        /// </summary>
        public string? HomeFolderPattern { get; set; }

        /// <summary>
        /// Gets or sets the folder every user sees, for example <c>public</c>. TNFS shows it as <c>public</c>.
        /// Empty means there is no public folder.
        /// </summary>
        public string? PublicFolder { get; set; }

        /// <summary>
        /// Gets or sets other folders to show, each with the name users see and the path it maps to.
        /// Empty means there are none.
        /// </summary>
        public List<StorageMappedFolder>? MappedFolders { get; set; }

        /// <summary>
        /// Gets or sets the user name a client that gives no user is treated as, for example <c>guest</c>.
        /// Empty means such a client has no user, which is how it was before (no home folder, and the same
        /// rights as before).
        /// </summary>
        public string? DefaultUser { get; set; }

        /// <summary>
        /// Gets or sets the groups of the default user. Empty means none. Not used without <see cref="DefaultUser"/>.
        /// </summary>
        public List<string>? DefaultUserGroups { get; set; }

        /// <summary>
        /// True to check file rights on this storage: who may read, write, append to, create, delete,
        /// rename and change the rights of each file. On by default since 2026-12-01, also for a storage set
        /// up before; set it to false to let every user do everything, as before. When on, a file with no rights of its own gets the SINTRAN
        /// defaults (others read, friends read, write and append, the owner everything), the owner of
        /// a file is the user who created it, and administrators and the server's own work pass every
        /// check. A change reaches the running servers at once, except one case: an Econet disc made
        /// from a volume, whose own settings were all empty at start-up, reads the volume's settings, so
        /// setting anything in the disc's own settings later takes effect only after a restart.
        /// </summary>
        public bool CheckRights { get; set; } = true;

        /// <summary>
        /// True once <see cref="CheckRights"/> was saved after the 2026-12-01 update, when checking became
        /// the default. Every save through the management API sets it. A saved <see cref="CheckRights"/>
        /// of false without it was written by an earlier version, which wrote every value whether the admin
        /// chose it or not, so it is ignored when read: the storage checks rights. With it, an admin's
        /// "off" stays off.
        /// </summary>
        public bool CheckRightsChosen { get; set; }

        /// <summary>
        /// Called when the settings are read from a saved record: a false <see cref="CheckRights"/> that was
        /// saved before the 2026-12-01 update (no <see cref="CheckRightsChosen"/>) is ignored.
        /// </summary>
        public void OnDeserialized()
        {
            if (!CheckRightsChosen)
            {
                CheckRights = true;
            }
        }

        /// <summary>
        /// Tells whether any folder is set: a home folder pattern, a public folder or a mapped folder.
        /// When none is, a server shows the storage exactly as before.
        /// </summary>
        /// <returns>
        /// True when at least one folder is set.
        /// </returns>
        public bool HasFolders()
        {
            return !string.IsNullOrWhiteSpace(HomeFolderPattern)
                || !string.IsNullOrWhiteSpace(PublicFolder)
                || (MappedFolders != null && MappedFolders.Count > 0);
        }

        /// <summary>
        /// Gives the home folder of a user from <see cref="HomeFolderPattern"/>.
        /// </summary>
        /// <param name="userName">
        /// The user name.
        /// </param>
        /// <returns>
        /// The relative path of the home folder, with forward slashes and no slash at either end, or null
        /// when no pattern is set or the user name is empty.
        /// </returns>
        public string? HomeFolderOf(string? userName)
        {
            if (string.IsNullOrWhiteSpace(HomeFolderPattern) || string.IsNullOrWhiteSpace(userName))
            {
                return null;
            }

            return HomeFolderPattern!.Replace(UserToken, userName!.Trim(), StringComparison.OrdinalIgnoreCase)
                .Replace('\\', '/').Trim('/');
        }

        /// <summary>
        /// Makes the context for a client that gives no user.
        /// </summary>
        /// <returns>
        /// A user context for <see cref="DefaultUser"/>, with the name as both the ID and the display name
        /// and <see cref="DefaultUserGroups"/> as the groups; or the anonymous context when no default user is set.
        /// </returns>
        public ISecurityContext MakeDefaultCaller()
        {
            if (string.IsNullOrWhiteSpace(DefaultUser))
            {
                return AnonymousSecurityContext.Instance;
            }

            string name = DefaultUser!.Trim();
            string[] groups = Array.Empty<string>();
            if (DefaultUserGroups != null && DefaultUserGroups.Count > 0)
            {
                groups = new string[DefaultUserGroups.Count];
                for (int i = 0; i < groups.Length; i++)
                {
                    groups[i] = DefaultUserGroups[i];
                }
            }

            return new UserSecurityContext(name, name, groups);
        }
    }

    /// <summary>
    /// One extra folder a storage shows: the name users see and the path it maps to.
    /// </summary>
    public sealed class StorageMappedFolder
    {
        /// <summary>
        /// Gets or sets the name users see, for example <c>games</c>. One folder level, no slashes.
        /// </summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the folder it maps to, relative to the folder the server serves, for example <c>shared/games</c>.
        /// </summary>
        public string Path { get; set; } = string.Empty;
    }
}
