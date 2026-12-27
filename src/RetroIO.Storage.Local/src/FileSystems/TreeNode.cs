//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;

namespace RetroIO.Storage.Local.FileSystems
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
        /// Gives the contents. It is called each time they are needed.
        /// </summary>
        public Func<byte[]> Read { get; set; } = Array.Empty<byte>;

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
    }
}
