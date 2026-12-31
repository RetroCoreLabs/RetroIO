//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Globalization;
using System.IO;
using RetroIO.Storage.Core;
using RetroIO.Storage.Formats.FileSystems;

namespace RetroIO.Storage.Formats.Drivers
{
    /// <summary>
    /// Reads .zip archives.
    /// </summary>
    /// <remarks>
    /// Files that are not packed, or packed with Deflate, Deflate64, or the methods Shrink and Implode of PKZIP 1, are read. For a file
    /// with a password or with another method the reason is said when it is opened; the other files are not affected. Every size and
    /// checksum is checked.
    /// </remarks>
    public sealed class ZipDriver : ReadOnlyTreeDriver, IVolumeInfoProvider
    {
        private ZipTree? _archive;

        /// <summary>
        /// Gets the text ZIP.
        /// </summary>
        public override string FileSystemType => "ZIP";

        /// <inheritdoc/>
        public override DriverCapabilities Capabilities =>
            DriverCapabilities.Read
            | DriverCapabilities.ListDirectory
            | DriverCapabilities.Subdirectories
            | DriverCapabilities.Timestamps
            | DriverCapabilities.CaseSensitive;

        /// <inheritdoc/>
        public VolumeInfo? GetVolumeInfo()
        {
            if (_archive == null)
            {
                return null;
            }

            VolumeInfo info = new VolumeInfo { FileSystemType = FileSystemType, VolumeLabel = VolumeLabel, IsReadOnly = true };
            VolumeInfoSection section = info.AddSection("Archive");
            section.Add("Files and folders", _archive.Count.ToString(CultureInfo.InvariantCulture));
            if (_archive.Comment.Length != 0)
            {
                section.Add("Comment", _archive.Comment);
            }

            return info;
        }

        /// <inheritdoc/>
        private protected override TreeNode Load(Stream image)
        {
            Close();
            _archive = new ZipTree(image);
            return _archive.Root;
        }

        /// <inheritdoc/>
        private protected override void Close()
        {
            _archive?.Dispose();
            _archive = null;
        }
    }
}
