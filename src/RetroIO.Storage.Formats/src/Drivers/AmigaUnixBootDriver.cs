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
    /// Reads the boot floppy of Amiga Unix. It has no file system; the programs on it are shown as the files <c>loader</c> and
    /// <c>kernel</c>, the kernel unpacked.
    /// </summary>
    /// <remarks>
    /// A program with a wrong checksum can still be read, as the loader of Amiga Unix only warns for it. <see cref="VolumeLabel"/>
    /// and <see cref="GetVolumeInfo"/> say so.
    /// </remarks>
    public sealed class AmigaUnixBootDriver : ReadOnlyTreeDriver, IVolumeInfoProvider
    {
        private AmigaUnixBootFloppy? _floppy;

        /// <summary>
        /// Gets the text AMIX-BOOT.
        /// </summary>
        public override string FileSystemType => "AMIX-BOOT";

        /// <summary>
        /// Gets a warning when a checksum is wrong, otherwise an empty string: the floppy has no name.
        /// </summary>
        public override string VolumeLabel
        {
            get
            {
                for (int i = 0; _floppy != null && i < _floppy.Parts.Count; i++)
                {
                    if (_floppy.Parts[i].ChecksumIsRight == false)
                    {
                        return "DAMAGED, WRONG CHECKSUM";
                    }
                }

                return string.Empty;
            }
        }

        /// <inheritdoc/>
        public override DriverCapabilities Capabilities => DriverCapabilities.Read | DriverCapabilities.ListDirectory | DriverCapabilities.CaseSensitive | DriverCapabilities.VolumeLabel;

        /// <inheritdoc/>
        public VolumeInfo? GetVolumeInfo()
        {
            if (_floppy == null)
            {
                return null;
            }

            VolumeInfo info = new VolumeInfo { FileSystemType = FileSystemType, VolumeLabel = VolumeLabel, IsReadOnly = true };
            for (int i = 0; i < _floppy.Parts.Count; i++)
            {
                AmigaUnixBootFloppy.Part part = _floppy.Parts[i];
                VolumeInfoSection section = info.AddSection(part.Name);
                section.Add("Starts at byte", part.Offset.ToString(CultureInfo.InvariantCulture));
                section.Add("Bytes on the disk", part.Stored.ToString(CultureInfo.InvariantCulture));
                section.Add("Packed with", part.Unpacked == 0 ? "nothing" : "compress");
                section.Add("Checksum", part.ChecksumIsRight switch { null => "none", true => "right", false => "wrong" });
            }

            return info;
        }

        /// <inheritdoc/>
        private protected override TreeNode Load(Stream image)
        {
            _floppy = new AmigaUnixBootFloppy(image);
            return _floppy.Root;
        }
    }
}
