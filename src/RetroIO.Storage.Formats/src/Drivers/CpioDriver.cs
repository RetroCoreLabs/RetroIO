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
    /// Reads cpio archives, plain or packed with compress, such as the files of the install tape of Amiga Unix.
    /// </summary>
    /// <remarks>
    /// An archive that is damaged is opened with the files before the damage. <see cref="VolumeLabel"/> and
    /// <see cref="GetVolumeInfo"/> say that it is not complete.
    /// </remarks>
    public sealed class CpioDriver : UnixTreeDriver, IVolumeInfoProvider
    {
        private CpioArchive? _archive;

        /// <summary>
        /// Gets the text CPIO.
        /// </summary>
        public override string FileSystemType => "CPIO";

        /// <summary>
        /// Gets a warning when the archive is damaged, otherwise an empty string: an archive has no name.
        /// </summary>
        public override string VolumeLabel => _archive == null || _archive.Damage.Length == 0 ? string.Empty : "DAMAGED, NOT ALL FILES";

        /// <inheritdoc/>
        public override DriverCapabilities Capabilities => base.Capabilities | DriverCapabilities.VolumeLabel;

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
            section.Add("Packed with", _archive.IsPacked ? "compress" : "nothing");
            if (_archive.Damage.Length != 0)
            {
                section.Add("Damage", _archive.Damage);
            }

            return info;
        }

        /// <inheritdoc/>
        private protected override TreeNode Load(Stream image)
        {
            _archive = new CpioArchive(image);
            return _archive.Root;
        }
    }
}
