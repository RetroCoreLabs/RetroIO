//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Collections.Generic;
using System.Globalization;
using System.IO;
using RetroIO.Storage.Core;
using RetroIO.Storage.Local.FileSystems;

namespace RetroIO.Storage.Local.Drivers
{
    /// <summary>
    /// Reads .lha and .lzh archives, such as the installs of WHDLoad for the Amiga.
    /// </summary>
    /// <remarks>
    /// Files packed with lh0 (not packed) and lh4 to lh7 are read; another method is said when the file is opened. An archive that
    /// is damaged is opened with the files before the damage. <see cref="VolumeLabel"/> and <see cref="GetVolumeInfo"/> say so.
    /// </remarks>
    public sealed class LhaDriver : ReadOnlyTreeDriver, IExtendedAttributeSupport, IVolumeInfoProvider
    {
        private LhaArchive? _archive;

        /// <summary>
        /// Gets the text LHA.
        /// </summary>
        public override string FileSystemType => "LHA";

        /// <summary>
        /// Gets a warning when the archive is damaged, otherwise an empty string: an archive has no name.
        /// </summary>
        public override string VolumeLabel => _archive == null || _archive.Damage.Length == 0 ? string.Empty : "DAMAGED, NOT ALL FILES";

        /// <inheritdoc/>
        public override DriverCapabilities Capabilities =>
            DriverCapabilities.Read
            | DriverCapabilities.ListDirectory
            | DriverCapabilities.Subdirectories
            | DriverCapabilities.Permissions
            | DriverCapabilities.Timestamps
            | DriverCapabilities.ExtendedAttributes
            | DriverCapabilities.CaseSensitive
            | DriverCapabilities.VolumeLabel;

        /// <inheritdoc/>
        public FileSystemCapabilities GetCapabilities() => AmigaFileProperties.ArchiveCapabilities();

        /// <inheritdoc/>
        public IDictionary<string, object>? GetFileProperties(string path) => AmigaFileProperties.ReadFromArchive(GetMetadata(path));

        /// <inheritdoc/>
        public byte[] ReadFileWithProperties(string path, IDictionary<string, object> propertyBag)
        {
            byte[] data = ReadFile(path);
            ExtendedAttributeValues.CopyInto(GetFileProperties(path), propertyBag);
            return data;
        }

        /// <inheritdoc/>
        public void SetFileProperties(string path, IReadOnlyDictionary<string, object> changes) => ExtendedAttributeValues.CheckChanges(GetCapabilities(), changes);

        /// <inheritdoc/>
        public void WriteFileWithProperties(string path, byte[] data, IDictionary<string, object> propertyBag) => throw ReadOnly();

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
            if (_archive.Damage.Length != 0)
            {
                section.Add("Damage", _archive.Damage);
            }

            return info;
        }

        /// <inheritdoc/>
        private protected override TreeNode Load(Stream image)
        {
            _archive = new LhaArchive(image);
            return _archive.Root;
        }

        /// <inheritdoc/>
        private protected override FileMetadata Describe(TreeNode node, string name, string path)
        {
            FileMetadata metadata = base.Describe(node, name, path);
            metadata.Properties[AmigaFileProperties.CommentEntry] = node.Comment;
            if (node.Protection != null)
            {
                metadata.Properties[AmigaFileProperties.ProtectionEntry] = node.Protection.Value;
            }

            return metadata;
        }
    }
}
