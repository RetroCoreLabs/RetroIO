//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using RetroIO.Storage.Core;

namespace RetroIO.Storage.Formats.FileSystems
{
    /// <summary>
    /// A file or folder of a disk or archive, as <see cref="Drivers.ReadOnlyTreeDriver"/> shows it.
    /// </summary>
    internal sealed class TreeNode
    {
        private readonly List<TreeNode> _children = new List<TreeNode>();
        private readonly Dictionary<string, TreeNode> _byName = new Dictionary<string, TreeNode>(StringComparer.Ordinal);

        /// <summary>
        /// The 16-bit mode, as Unix has it: the kind of file in the top four bits, then the permission bits.
        /// </summary>
        public int Mode { get; set; }

        /// <summary>
        /// How many names the file has.
        /// </summary>
        public int Links { get; set; }

        /// <summary>
        /// The number of the owner.
        /// </summary>
        public int Uid { get; set; }

        /// <summary>
        /// The number of the group.
        /// </summary>
        public int Gid { get; set; }

        /// <summary>
        /// The size in bytes.
        /// </summary>
        public long Size { get; set; }

        /// <summary>
        /// When the contents were last changed, in seconds from the start of 1970, or null when that is not kept.
        /// </summary>
        public uint? Modified { get; set; }

        /// <summary>
        /// When the file was last read, or null when that is not kept.
        /// </summary>
        public uint? Accessed { get; set; }

        /// <summary>
        /// The major and minor number of a device, or null when they are not known.
        /// </summary>
        public (int Major, int Minor)? Device { get; set; }

        /// <summary>
        /// The protection bits of an Amiga, or null when they are not known.
        /// </summary>
        public uint? Protection { get; set; }

        /// <summary>
        /// The note an Amiga keeps with a file, or an empty string.
        /// </summary>
        public string Comment { get; set; } = string.Empty;

        /// <summary>
        /// Gives the contents. It is called each time they are needed.
        /// </summary>
        public Func<byte[]> Read { get; set; } = Array.Empty<byte>;

        /// <summary>
        /// Puts the files in a folder when it is opened for the first time, or null when they are there already.
        /// </summary>
        public Action<TreeNode>? Fill { get; set; }

        /// <summary>
        /// Why the contents cannot be given, or an empty string.
        /// </summary>
        public string Problem { get; set; } = string.Empty;

        /// <summary>
        /// The kind of file, the top four bits of <see cref="Mode"/>.
        /// </summary>
        public int Type => (Mode >> 12) & 0xF;

        /// <summary>
        /// The names in a folder, in the order they are on the disk.
        /// </summary>
        public List<string> Names { get; } = new List<string>();

        /// <summary>
        /// The files and folders behind <see cref="Names"/>.
        /// </summary>
        public IReadOnlyList<TreeNode> Children => _children;

        /// <summary>
        /// Puts a file or folder in this folder. A name that is there already is replaced, as unpacking would do.
        /// </summary>
        /// <param name="name">
        /// The name.
        /// </param>
        /// <param name="child">
        /// The file or folder.
        /// </param>
        public void Add(string name, TreeNode child)
        {
            if (_byName.TryAdd(name, child))
            {
                Names.Add(name);
                _children.Add(child);
                return;
            }

            _byName[name] = child;
            _children[Names.IndexOf(name)] = child;
        }

        /// <summary>
        /// Finds a file or folder in this folder.
        /// </summary>
        /// <param name="name">
        /// The name; capitals count.
        /// </param>
        /// <returns>
        /// It, or null.
        /// </returns>
        public TreeNode? Find(string name) => _byName.GetValueOrDefault(name);

        /// <summary>
        /// Puts a file or folder where its path says, as unpacking an archive in this folder would. ".." never leaves this folder.
        /// </summary>
        /// <param name="names">
        /// The names of the folders on the way, and its own name last.
        /// </param>
        /// <param name="node">
        /// The file or folder.
        /// </param>
        public void Place(string[] names, TreeNode node)
        {
            List<TreeNode> way = new List<TreeNode> { this };
            int last = names.Length - 1;
            while (last >= 0 && names[last] == ".")
            {
                last--;
            }

            for (int i = 0; i < last; i++)
            {
                if (names[i] == "..")
                {
                    way.RemoveRange(Math.Max(1, way.Count - 1), way.Count > 1 ? 1 : 0);
                }
                else if (names[i] != ".")
                {
                    TreeNode? next = way[^1].Find(names[i]);
                    if (next == null || next.Type != UnixFileProperties.TypeDirectory)
                    {
                        // A folder that the archive does not list itself: its rights are not known.
                        next = new TreeNode { Mode = UnixFileProperties.TypeDirectory << 12, Links = 1, Modified = node.Modified };
                        way[^1].Add(names[i], next);
                    }

                    way.Add(next);
                }
            }

            TreeNode? there = last < 0 ? this : names[last] == ".." ? way[Math.Max(0, way.Count - 2)] : way[^1].Find(names[last]);
            if (there != null && there.Type == UnixFileProperties.TypeDirectory && node.Type == UnixFileProperties.TypeDirectory)
            {
                there.Mode = node.Mode;
                there.Uid = node.Uid;
                there.Gid = node.Gid;
                there.Links = node.Links;
                there.Modified = node.Modified;
                there.Protection = node.Protection;
                there.Comment = node.Comment;
            }
            else if (last >= 0 && names[last] != "..")
            {
                way[^1].Add(names[last], node);
            }
        }
    }
}
