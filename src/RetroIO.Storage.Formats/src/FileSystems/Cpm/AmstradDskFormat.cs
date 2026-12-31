//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Text;

namespace RetroIO.Storage.Formats.FileSystems.Cpm
{
    /// <summary>
    /// Makes a new, formatted single-sided Amstrad disk as a standard ("MV - CPC") DSK image file.
    /// </summary>
    /// <remarks>
    /// <para><b>The layouts</b></para>
    /// From John Elliott's Amstrad format notes (seasip.info/Cpm/amsform.html):
    ///  - CPC data format: 40 tracks of nine 512-byte sectors C1h to C9h, no reserved tracks,
    ///    read/write gap 2Ah, format gap 52h.
    ///  - PCW 180K: 40 tracks of nine 512-byte sectors 01h to 09h, one reserved track, the same gaps.
    ///    "If all bytes of the spec are 0E5h, it should be assumed that the disc is a 173k
    ///    PCW/Spectrum +3 disc", so an all-E5h disk is that format. Real PCW disks carry a 16-byte
    ///    specification record in track 0 sector 1 (00 00 28 09 02 01 03 02 2A 52 ... on the three
    ///    here); this new disk has none, which the notes say means the same format.
    /// <para><b>What was measured</b></para>
    /// Fill byte E5h on every real CPC and PCW image here. The sectors of a track are placed two
    /// apart (01h, 06h, 02h, 07h, 03h, 08h, 04h, 09h, 05h), the order on the PCW image
    /// Poste_Haste.dsk and on CPC images; readers take sectors by ID, so the order only matters to a
    /// real drive. Real disks also start each track at a different sector; how far is not documented,
    /// so every track here uses the same order.
    /// <para><b>The DSK file</b></para>
    /// A 256-byte disk header ("MV - CPCEMU Disk-File\r\nDisk-Info\r\n", creator, track count at 30h,
    /// side count at 31h, track size at 32h-33h low byte first), then per track a 256-byte
    /// "Track-Info\r\n" header (track at 10h, side at 11h, sector size code at 14h, sector count at
    /// 15h, gap at 16h, fill byte at 17h, from 18h eight bytes per sector: C, H, R, N, two status
    /// bytes, two unused) and the sector data in that order.
    /// </remarks>
    internal static class AmstradDskFormat
    {
        private const int Tracks = 40;
        private const int Sectors = 9;
        private const int SectorBytes = 512;
        private const int TrackBytes = 256 + (Sectors * SectorBytes);
        private const byte FormatGap = 0x52;
        private const byte Fill = 0xE5;

        // Sector positions on a track, as offsets from the first ID: two apart (measured).
        private static readonly int[] Order = { 0, 5, 1, 6, 2, 7, 3, 8, 4 };

        /// <summary>
        /// Makes the image.
        /// </summary>
        /// <param name="firstSectorId">
        /// C1h for the CPC data format, 01h for the PCW format.
        /// </param>
        /// <returns>
        /// The whole DSK file.
        /// </returns>
        public static byte[] NewDisk(byte firstSectorId)
        {
            byte[] dsk = new byte[256 + (Tracks * TrackBytes)];
            Encoding.ASCII.GetBytes("MV - CPCEMU Disk-File\r\nDisk-Info\r\n").CopyTo(dsk, 0);
            Encoding.ASCII.GetBytes("RetroIO").CopyTo(dsk, 0x22);
            dsk[0x30] = Tracks;
            dsk[0x31] = 1;
            dsk[0x32] = TrackBytes & 0xFF;
            dsk[0x33] = TrackBytes >> 8;

            for (int track = 0; track < Tracks; track++)
            {
                int at = 256 + (track * TrackBytes);
                Encoding.ASCII.GetBytes("Track-Info\r\n").CopyTo(dsk, at);
                dsk[at + 0x10] = (byte)track;
                dsk[at + 0x11] = 0;
                dsk[at + 0x14] = 2;
                dsk[at + 0x15] = Sectors;
                dsk[at + 0x16] = FormatGap;
                dsk[at + 0x17] = Fill;
                for (int s = 0; s < Sectors; s++)
                {
                    int info = at + 0x18 + (s * 8);
                    dsk[info] = (byte)track;
                    dsk[info + 1] = 0;
                    dsk[info + 2] = (byte)(firstSectorId + Order[s]);
                    dsk[info + 3] = 2;
                }

                dsk.AsSpan(at + 256, Sectors * SectorBytes).Fill(Fill);
            }

            return dsk;
        }
    }
}
