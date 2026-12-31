//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.IO;
using RetroIO.Storage.Core;
using RetroIO.Storage.Formats.FileSystems;

namespace RetroIO.Storage.Formats.Drivers
{
    /// <summary>
    /// Reads a disk with the "s5" file system of AT&amp;T Unix System V, such as the root floppy of Amiga Unix.
    /// </summary>
    public sealed class S5Driver : UnixTreeDriver, ISpaceReport
    {
        private S5FileSystem? _disk;

        /// <summary>
        /// Gets the text S5.
        /// </summary>
        public override string FileSystemType => "S5";

        /// <summary>
        /// Gets the name of the file system, often empty.
        /// </summary>
        public override string VolumeLabel => _disk?.Name ?? string.Empty;

        /// <inheritdoc/>
        public override DriverCapabilities Capabilities => base.Capabilities | DriverCapabilities.VolumeLabel;

        /// <inheritdoc/>
        public bool TryGetSpace(out long freeBytes, out long totalBytes)
        {
            freeBytes = _disk?.FreeBytes ?? 0;
            totalBytes = _disk?.DataBytes ?? 0;
            return _disk != null;
        }

        /// <inheritdoc/>
        private protected override TreeNode Load(Stream image)
        {
            S5FileSystem disk = new S5FileSystem(image);
            TreeNode root = disk.ReadTree();
            _disk = disk;
            return root;
        }
    }
}
