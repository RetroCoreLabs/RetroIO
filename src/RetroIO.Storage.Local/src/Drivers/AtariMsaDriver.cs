//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.IO;
using RetroIO.Storage.Local.Images;

namespace RetroIO.Storage.Local.Drivers
{
    /// <summary>
    /// Reads and writes packed floppies of the Atari ST (.msa, see <see cref="MsaImage"/>). The disk in it is FAT12.
    /// </summary>
    public sealed class AtariMsaDriver : UnpackedImageDriver
    {
        private readonly PcFloppyDriver _disk;
        private MsaImage? _image;

        /// <summary>
        /// Makes a driver without a disk in it.
        /// </summary>
        public AtariMsaDriver()
            : this(new PcFloppyDriver())
        {
        }

        private AtariMsaDriver(PcFloppyDriver disk)
            : base(disk) => _disk = disk;

        private protected override byte[] Unpack(Stream file, out bool writeProtected)
        {
            writeProtected = false;
            byte[] packed = new byte[file.Length];
            file.Position = 0;
            file.ReadExactly(packed);
            _image = MsaImage.ReadHeader(packed) ?? throw new InvalidDataException("Not an .msa file: the header is wrong");
            if (_image.FirstTrack != 0)
            {
                throw new InvalidDataException("This .msa file is a part of a disk: it starts at track " + _image.FirstTrack);
            }

            return _image.Unpack(packed);
        }

        private protected override byte[]? Pack(byte[] sectors) => _image!.ToFile(sectors, pack: true);

        private protected override void FlushInner() => _disk.Flush();
    }
}
