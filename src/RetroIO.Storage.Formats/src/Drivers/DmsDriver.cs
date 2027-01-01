//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.IO;
using RetroIO.Storage.Formats.Images;

namespace RetroIO.Storage.Formats.Drivers
{
    /// <summary>
    /// Reads packed floppies of the Amiga (.dms, see <see cref="DmsImage"/>). The disk in it is that of <see cref="AmigaFloppyDriver"/>.
    /// </summary>
    /// <remarks>
    /// A floppy with a damaged or missing cylinder is refused, because a file can be in it without that showing. To get what can be
    /// read of it, use <see cref="DmsImage.Unpack"/>.
    /// </remarks>
    public sealed class DmsDriver : UnpackedImageDriver
    {
        /// <summary>
        /// Makes a driver without a disk in it.
        /// </summary>
        public DmsDriver()
            : base(new AmigaFloppyDriver())
        {
        }

        private protected override byte[] Unpack(Stream file, out bool writeProtected)
        {
            writeProtected = true; // new .dms files are not made
            byte[] packed = new byte[file.Length];
            file.Position = 0;
            file.ReadExactly(packed);
            DmsImage image = DmsImage.Unpack(packed);
            string more = image.Damage.Length > 1 ? $" (and {image.Damage.Length - 1} more)" : string.Empty;
            return image.Damage.Length == 0 ? image.Sectors : throw new InvalidDataException($"This .dms file is not whole. {image.Damage[0]}{more}");
        }

        private protected override byte[]? Pack(byte[] sectors) => null;
    }
}
