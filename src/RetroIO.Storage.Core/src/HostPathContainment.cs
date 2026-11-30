//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.IO;

namespace RetroIO.Storage.Core
{
    /// <summary>
    /// The one rule for "is this path on this computer inside that served folder?".
    /// </summary>
    /// <remarks>
    /// Path.GetFullPath only tidies the text of a path: it removes "." and "..", but it does not
    /// look at the disk. A symbolic link or a directory junction inside the served folder can
    /// point anywhere, so a path that looks inside can open a file outside. This rule follows
    /// every link on every part of the path, for both the folder and the path, until it reaches
    /// the real place on the disk, and only then compares them. The compare puts a separator
    /// after the folder, so a sibling folder such as "volumes-x" is not inside "volumes".
    /// Every server and file source that reads or writes the host disk uses this rule; none
    /// keeps its own copy.
    /// </remarks>
    public static class HostPathContainment
    {
        // More link hops than this means a loop of links; the path is then refused.
        private const int MaxLinkHops = 40;

        /// <summary>
        /// Tells whether a path on this computer, after following every link, is the folder itself
        /// or lies inside it.
        /// </summary>
        /// <param name="rootFolder">
        /// The served folder on this computer.
        /// </param>
        /// <param name="path">
        /// The path to check. It does not have to exist; the parts that exist are followed.
        /// </param>
        /// <returns>
        /// True when the real place of the path is the real place of the folder, or inside it.
        /// False when it is outside, when the links loop, or when the path cannot be read.
        /// </returns>
        public static bool IsInside(string rootFolder, string path)
        {
            if (string.IsNullOrEmpty(rootFolder) || string.IsNullOrEmpty(path))
            {
                return false;
            }

            try
            {
                string? realRoot = ResolveFinalPath(rootFolder);
                string? realPath = ResolveFinalPath(path);
                if (realRoot == null || realPath == null)
                {
                    return false;
                }

                return IsSameOrBelow(realRoot, realPath, Path.DirectorySeparatorChar, HostComparison);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException
                || e is ArgumentException || e is NotSupportedException)
            {
                // A path that cannot be looked at cannot be proved inside, so it is refused.
                return false;
            }
        }

        /// <summary>
        /// Tells whether a path is the folder itself or lies under it, by text only, with a
        /// separator after the folder. No link is followed.
        /// </summary>
        /// <param name="rootFolder">
        /// The folder, already made absolute.
        /// </param>
        /// <param name="path">
        /// The path, already made absolute.
        /// </param>
        /// <param name="separator">
        /// The separator the two paths use.
        /// </param>
        /// <param name="comparison">
        /// How names are compared.
        /// </param>
        /// <returns>
        /// True when the path equals the folder or starts with the folder and a separator.
        /// </returns>
        public static bool IsSameOrBelow(string rootFolder, string path, char separator, StringComparison comparison)
        {
            string root = rootFolder;
            while (root.Length > 1 && root[root.Length - 1] == separator && !IsDriveRoot(root))
            {
                root = root.Substring(0, root.Length - 1);
            }

            string p = path;
            while (p.Length > 1 && p[p.Length - 1] == separator && !IsDriveRoot(p))
            {
                p = p.Substring(0, p.Length - 1);
            }

            if (string.Equals(root, p, comparison))
            {
                return true;
            }

            string rootWithSeparator = root[root.Length - 1] == separator ? root : root + separator;
            return p.StartsWith(rootWithSeparator, comparison);
        }

        /// <summary>
        /// Gives the real place on the disk of a path, with every link on every part followed.
        /// </summary>
        /// <param name="path">
        /// A path on this computer. The parts past the first one that does not exist are kept as text.
        /// </param>
        /// <returns>
        /// The absolute real path, or null when the links loop.
        /// </returns>
        public static string? ResolveFinalPath(string path)
        {
            string current = Path.GetFullPath(path);
            int hops = 0;
            bool changed = true;
            while (changed)
            {
                changed = false;
                string root = Path.GetPathRoot(current) ?? string.Empty;
                string rest = current.Substring(root.Length);
                string[] parts = rest.Split(new char[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);
                string built = root;
                for (int i = 0; i < parts.Length; i++)
                {
                    string next = Path.Combine(built, parts[i]);

                    // FileInfo reads the link itself, for a file link, a folder link or a junction,
                    // and even when the link points at nothing.
                    string? target = new FileInfo(next).LinkTarget;
                    if (target == null)
                    {
                        built = next;
                        continue;
                    }

                    hops++;
                    if (hops > MaxLinkHops)
                    {
                        return null;
                    }

                    // A relative link target counts from the folder that holds the link.
                    string resolved = Path.GetFullPath(target, built);
                    for (int j = i + 1; j < parts.Length; j++)
                    {
                        resolved = Path.Combine(resolved, parts[j]);
                    }

                    current = Path.GetFullPath(resolved);
                    changed = true;
                    break;
                }

                if (!changed)
                {
                    current = built;
                }
            }

            return current;
        }

        // Windows names are not case sensitive; on other systems they are.
        private static StringComparison HostComparison => OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        // "C:\" and "/" keep their separator.
        private static bool IsDriveRoot(string path)
        {
            return path.Length == 1 || (path.Length == 3 && path[1] == ':');
        }
    }
}
