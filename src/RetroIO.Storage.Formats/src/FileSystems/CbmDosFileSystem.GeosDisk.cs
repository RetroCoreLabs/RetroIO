//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using RetroIO.Storage.Core;

namespace RetroIO.Storage.Formats.FileSystems
{
    // The mark that GEOS puts on its disks.
    public partial class CbmDosFileSystem
    {
        private const int GeosBorderOffset = 0xAB; // in the header: track and sector of the border block
        private const int GeosTextOffset = 0xAD;

        /// <summary>
        /// Marks a disk that was just formatted as a GEOS disk, so GEOS opens it without asking to convert it.
        /// </summary>
        /// <remarks>
        /// As SetGEOSDisk does it in the disk drivers of GEOS 2.0 (drv1541.s, drv1571.s and drv1581.s of the source at
        /// github.com/mist64/geos): it takes a block for the files that lie on the border of the deskTop, writes an empty
        /// directory block there, and puts its place and a text in the header. The blocks are the ones its search for a free block
        /// finds on an empty disk. Eight 1541 disks written by GEOS have the same block and text.
        /// </remarks>
        /// <exception cref="NotSupportedException">
        /// Thrown for a partition.
        /// </exception>
        internal void MarkAsGeosDisk()
        {
            if (IsNative || _isPartition)
            {
                throw new NotSupportedException("GEOS disk: only a whole 1541, 1571 or 1581 disk");
            }

            byte track = IsD81 ? (byte)40 : (byte)19;
            byte sector = IsD81 ? (byte)19 : _isD71 ? (byte)6 : (byte)8;
            BlockAddress header = BlockAddress.FromTrackSector((byte)_bamTrack, 0);
            int entry = 4 * track;
            BlockAddress map = IsD81 ? BamPlaceD81(track, out entry) : header;
            byte[] block = new byte[_disk!.BlockSize];
            _disk.ReadBlock(map, block);
            block[entry]--;
            block[entry + 1 + (sector >> 3)] &= (byte)~(1 << (sector & 7));
            _disk.WriteBlock(map, block);

            byte[] border = new byte[_disk.BlockSize];
            border[1] = 0xFF;
            _disk.WriteBlock(BlockAddress.FromTrackSector(track, sector), border);

            _disk.ReadBlock(header, block);
            block[GeosBorderOffset] = track;
            block[GeosBorderOffset + 1] = sector;
            "GEOS format V1.0"u8.CopyTo(block.AsSpan(GeosTextOffset));
            _disk.WriteBlock(header, block);
            _disk.Flush();
        }
    }
}
