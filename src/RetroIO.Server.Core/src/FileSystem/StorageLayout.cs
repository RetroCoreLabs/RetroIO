//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using RetroIO.Storage.Core;

namespace RetroIO.Server.Core.FileSystem
{
    /// <summary>
    /// The folder layout every file server uses under one storage root (decided by Ronny, 2026-12-01).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Under the root:
    /// </para>
    /// <list type="bullet">
    /// <item>
    /// <description><c>users/&lt;USER&gt;/econet</c>: that user's Acorn files (the Econet home).</description>
    /// </item>
    /// <item>
    /// <description><c>users/&lt;USER&gt;/cosmos</c>: that user's ND files (the COSMOS (USER) folder).</description>
    /// </item>
    /// <item>
    /// <description><c>users/&lt;USER&gt;/tnfs</c>: that user's Atari and Spectrum files (the TNFS home).</description>
    /// </item>
    /// <item>
    /// <description><c>users/&lt;USER&gt;/shared</c>: that user's files seen by every protocol.</description>
    /// </item>
    /// <item>
    /// <description><c>public</c>: seen by everyone, in every protocol.</description>
    /// </item>
    /// </list>
    /// <para>
    /// Disk images (NDFS packs, Acorn disc images) keep their own layout; this one does not apply to them.
    /// The paths here are relative to the root, with forward slashes, so they work on every storage
    /// (a local folder, Azure, a composite of discs).
    /// </para>
    /// </remarks>
    public static class StorageLayout
    {
        /// <summary>
        /// The folder under the root that holds one folder per user.
        /// </summary>
        public const string UsersFolder = "users";

        /// <summary>
        /// The folder under the root that everyone sees.
        /// </summary>
        public const string PublicFolder = "public";

        /// <summary>
        /// The area of a user's Acorn files, used by the Econet file server.
        /// </summary>
        public const string EconetArea = "econet";

        /// <summary>
        /// The area of a user's ND files, used by the COSMOS file server.
        /// </summary>
        public const string CosmosArea = "cosmos";

        /// <summary>
        /// The area of a user's Atari and Spectrum files, used by the TNFS server.
        /// </summary>
        public const string TnfsArea = "tnfs";

        /// <summary>
        /// The area of a user's files that every protocol sees.
        /// </summary>
        public const string SharedArea = "shared";

        /// <summary>
        /// Gives the folder of one user, relative to the root.
        /// </summary>
        /// <param name="userName">
        /// The user name, as the user store keeps it. Spaces at either end are removed.
        /// </param>
        /// <returns>
        /// <c>users/&lt;USER&gt;</c>, or null when the name is empty or could leave the users folder.
        /// </returns>
        public static string? UserFolderOf(string? userName)
        {
            string? name = SafeName(userName);
            return name == null ? null : UsersFolder + "/" + name;
        }

        /// <summary>
        /// Gives one area of one user, relative to the root.
        /// </summary>
        /// <param name="userName">
        /// The user name, as the user store keeps it. Spaces at either end are removed.
        /// </param>
        /// <param name="area">
        /// The area: <see cref="EconetArea"/>, <see cref="CosmosArea"/>, <see cref="TnfsArea"/> or
        /// <see cref="SharedArea"/>.
        /// </param>
        /// <returns>
        /// <c>users/&lt;USER&gt;/&lt;area&gt;</c>, or null when the name is empty or could leave the users folder.
        /// </returns>
        /// <exception cref="ArgumentException">
        /// Thrown when <paramref name="area"/> is empty.
        /// </exception>
        public static string? AreaOf(string? userName, string area)
        {
            if (string.IsNullOrWhiteSpace(area))
            {
                throw new ArgumentException("An area is required.", nameof(area));
            }

            string? folder = UserFolderOf(userName);
            return folder == null ? null : folder + "/" + area;
        }

        /// <summary>
        /// Makes the folders of a path relative to the root, one level at a time, when they are missing.
        /// The server does this for itself, so it asks as the system.
        /// </summary>
        /// <param name="backend">
        /// The storage.
        /// </param>
        /// <param name="root">
        /// The root, in the storage's own form.
        /// </param>
        /// <param name="relative">
        /// The folder to make, relative to the root, with forward slashes.
        /// </param>
        /// <returns>
        /// The full path of the folder, in the storage's own form.
        /// </returns>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="backend"/> is null.
        /// </exception>
        public static string EnsureFolder(IFileSystemBackend backend, string root, string relative)
        {
            ArgumentNullException.ThrowIfNull(backend);
            string path = root;
            if (!backend.DirectoryExists(SystemSecurityContext.Instance, path))
            {
                backend.CreateDirectory(SystemSecurityContext.Instance, path);
            }

            string[] parts = relative.Split('/', StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                path = backend.CombinePath(path, parts[i]);
                if (!backend.DirectoryExists(SystemSecurityContext.Instance, path))
                {
                    backend.CreateDirectory(SystemSecurityContext.Instance, path);
                }
            }

            return path;
        }

        /// <summary>
        /// Makes the top of the layout (<c>users</c> and <c>public</c>) when it is missing.
        /// </summary>
        /// <param name="backend">
        /// The storage.
        /// </param>
        /// <param name="root">
        /// The root, in the storage's own form.
        /// </param>
        public static void EnsureTop(IFileSystemBackend backend, string root)
        {
            EnsureFolder(backend, root, UsersFolder);
            EnsureFolder(backend, root, PublicFolder);
        }

        /// <summary>
        /// Checks a user name for use as one folder name. A name that is empty, is <c>.</c> or <c>..</c>,
        /// or holds a slash, a backslash, a colon or a control character is refused rather than cleaned:
        /// a cleaned attempt to leave the users folder is still an attempt.
        /// </summary>
        /// <param name="userName">
        /// The user name.
        /// </param>
        /// <returns>
        /// The name with spaces at either end removed, or null when it is refused.
        /// </returns>
        public static string? SafeName(string? userName)
        {
            if (string.IsNullOrWhiteSpace(userName))
            {
                return null;
            }

            string name = userName.Trim();
            if (name == "." || name == "..")
            {
                return null;
            }

            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                if (c == '/' || c == '\\' || c == ':' || char.IsControl(c))
                {
                    return null;
                }
            }

            return name;
        }
    }
}
