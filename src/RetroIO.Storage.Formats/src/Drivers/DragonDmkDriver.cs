//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.IO;

namespace RetroIO.Storage.Formats.Drivers
{
    /// <summary>
    /// Driver for Dragon and Color Computer DMK disk images (DragonDOS, DECB and OS-9 volumes).
    /// </summary>
    /// <remarks>
    /// The DMK file is decoded by <see cref="DmkDiskImage"/>, which also describes the format. The decoded sectors are handed to a
    /// <see cref="DragonDskDriver"/> behind a JVC header, so the choice of file system and everything after it is the DSK driver's.
    /// <para><b>Writing</b></para>
    /// A change made through the DSK driver lands in the decoded sectors. After every write, delete, rename or block write this driver gives the
    /// decoded sectors back to <see cref="DmkDiskImage.SetSectorImage"/>, which rebuilds the sector headers, data and both CRCs of the changed
    /// sectors, and writes the DMK file back to the stream from its start. An image whose header marks it write protected is mounted read-only.
    /// </remarks>
    public sealed class DragonDmkDriver : UnpackedImageDriver
    {
        private readonly DragonDskDriver _disk;
        private DmkDiskImage? _image;

        /// <summary>
        /// Makes a driver without a disk in it.
        /// </summary>
        public DragonDmkDriver()
            : this(new DragonDskDriver())
        {
        }

        private DragonDmkDriver(DragonDskDriver disk)
            : base(disk) => _disk = disk;

        /// <summary>
        /// Gets the number of free sectors of the mounted volume.
        /// </summary>
        /// <returns>
        /// The free sectors.
        /// </returns>
        public int GetBlocksFree() => _disk.GetBlocksFree();

        // The header can mark the disk write protected.
        private protected override byte[] Unpack(Stream file, out bool writeProtected)
        {
            _image = DmkDiskImage.Parse(file);
            writeProtected = _image.WriteProtected;
            return _image.ToJvcImage();
        }

        // The DMK image makes the changed sectors again (headers, data, checksums). A JVC image has 5 bytes before its sectors. The
        // DSK driver puts each change in the stream by itself.
        private protected override byte[]? Pack(byte[] sectors)
        {
            int changed = _image!.SetSectorImage(new ReadOnlySpan<byte>(sectors, 5, sectors.Length - 5));
            return changed == 0 ? null : _image.ToFileBytes();
        }
    }
}
