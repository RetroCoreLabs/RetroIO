//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;

namespace RetroIO.Storage.Formats.FileSystems.Cpm
{
    /// <summary>
    /// The bytes Commodore's C128 CP/M FORMAT program writes on a new disk, taken from real disks.
    /// </summary>
    /// <remarks>
    /// FORMAT.ASM (C128 CP/M 3, 08 June 1987, on the CP/M 3 system disk, user 3) says which sectors
    /// it writes; the bytes below are those sectors read from real disks, where they match the source:
    ///  - Boot: track 1 sector 0 bytes 0 to 23h of 1541 and 1571 disks ("CBM" and the 8502 code
    ///    that hands over to the Z80, FORMAT's sect$1$0), from 28may87-1.d64; the same on the 1571 disks.
    ///  - Header1541: track 18 sector 0 of a 1541 disk ("CP/M PLUS", ID 65, DOS 2A, every block used
    ///    except track 18), from 28may87-1.d64; FORMAT's ST$sect$18$0.
    ///  - Header1571: track 18 sector 0 and track 53 sector 0 of a 1571 disk, from MBASIC.d71; the
    ///    same on TurboPascal.d71. Unlike the source it holds a copy of the boot code at bytes E0h to
    ///    FFh. The real disks are followed.
    ///  - Track40: track 40 sectors 0 to 9 of a 1581 disk (BAM, header, boot and loader code), from
    ///    cpm3.0.622-5002336.d81; the same on all five real 1581 CP/M disks here.
    /// The sectors FORMAT does not write hold zeros on all four real 1541 and 1571 CP/M disks here.
    /// </remarks>
    internal static class C128CpmFormatBytes
    {
        private const string BootB64 = "Q0JNAAAAAAAAeCCE/6k+jQD/qcON7v+pCI3v/6kAjfD/TND/";

        private const string Header1541B64 = "AQVBgAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAEfz/BwAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAQ1AvTSBQTFVToKCgoKCgoKCgNjWgMkGgoKCgAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA==";

        private const string Header1571B64 = "AQVBgAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAEfz/BwAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAQ1AvTSBQTFVToKCgoKCgoKCgNjWgMkGgoKCgAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAABDQk0AAAAAAAB4IIT/qT6NAP+pw43u/6kIje//qQCN8A==";

        private const string Track40B64 =
            "KANEAENQL00gUExVU6CgoKCgoKCgoDgwoDNEoKAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAACgCRLs4MECAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA/0S7ODBAgAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAP+DKARDT1BZUklHSFQgQ0JNIDg2AAAAAAAAAAAAAQAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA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";

        /// <summary>
        /// Gets track 1 sector 0 bytes 0 to 23h of a 1541 or 1571 C128 CP/M disk.
        /// </summary>
        public static byte[] Boot => Convert.FromBase64String(BootB64);

        /// <summary>
        /// Gets track 18 sector 0 of a 1541 C128 CP/M disk.
        /// </summary>
        public static byte[] Header1541 => Convert.FromBase64String(Header1541B64);

        /// <summary>
        /// Gets track 18 and track 53 sector 0 of a 1571 C128 CP/M disk.
        /// </summary>
        public static byte[] Header1571 => Convert.FromBase64String(Header1571B64);

        /// <summary>
        /// Gets track 40 sectors 0 to 9 of a 1581 C128 CP/M disk.
        /// </summary>
        public static byte[] Track40 => Convert.FromBase64String(Track40B64);

        /// <summary>
        /// Makes a new C128 CP/M disk as FORMAT does.
        /// </summary>
        /// <param name="drive">
        /// 1541, 1571 or 1581 for a C128 disk; 64 for a C64 CP/M 2.2 disk on a 1541.
        /// </param>
        /// <returns>
        /// The whole image.
        /// </returns>
        public static byte[] NewDisk(int drive)
        {
            if (drive == 1581)
            {
                // Formatted with fill byte E5h (fmt$tbl$c1581), then track 40 sectors 0 to 9 written.
                byte[] image1581 = new byte[3200 * 256];
                image1581.AsSpan().Fill(0xE5);
                byte[] track40 = Track40;
                Array.Copy(track40, 0, image1581, 39 * 40 * 256, track40.Length);
                return image1581;
            }

            if (drive == 64)
            {
                // c64$ss$dsk$def: the drive's GCR format writes no directory and no header (1571
                // User's Guide, chapter 10, "Format GCR (no directory)"); FORMAT then writes track 1
                // sector 0 (E5h with "KMBE" first, ST$c64$1$0) and the directory, track 3 sectors 0
                // to 7, as E5h. Not checked against a real disk FORMAT made: none is here.
                byte[] c64 = new byte[683 * 256];
                c64.AsSpan(Offset(1, 0), 256).Fill(0xE5);
                c64[Offset(1, 0)] = (byte)'K';
                c64[Offset(1, 0) + 1] = (byte)'M';
                c64[Offset(1, 0) + 2] = (byte)'B';
                c64[Offset(1, 0) + 3] = (byte)'E';
                c64.AsSpan(Offset(3, 0), 8 * 256).Fill(0xE5);
                return c64;
            }

            bool doubleSided = drive == 1571;
            byte[] image = new byte[(doubleSided ? 1366 : 683) * 256];
            byte[] boot = Boot;
            Array.Copy(boot, 0, image, Offset(1, 0), boot.Length);
            if (doubleSided)
            {
                // ST$c128$1$0$ds: the last byte of the boot sector is FFh on a double-sided disk.
                image[Offset(1, 0) + 255] = 0xFF;
            }

            // The directory sectors of track 1 (c128$ss$dsk$def and c128$ds$dsk$def).
            int[] directory = doubleSided
                ? new[] { 1, 2, 3, 4, 7, 8, 9, 10, 12, 13, 14, 15, 17, 18, 19, 20 }
                : new[] { 3, 4, 9, 10, 14, 15, 19, 20 };
            for (int i = 0; i < directory.Length; i++)
            {
                image.AsSpan(Offset(1, directory[i]), 256).Fill(0xE5);
            }

            byte[] header = doubleSided ? Header1571 : Header1541;
            Array.Copy(header, 0, image, Offset(18, 0), 256);
            if (doubleSided)
            {
                Array.Copy(header, 0, image, Offset(53, 0), 256);
            }

            return image;
        }

        // Byte offset of a Commodore track and sector: 21, 19, 18 and 17 sectors a track, and side 2
        // (tracks 36 to 70) laid out the same way.
        private static int Offset(int track, int sector)
        {
            int offset = 0;
            for (int t = 1; t < track; t++)
            {
                int side = ((t - 1) % 35) + 1;
                offset += side <= 17 ? 21 : side <= 24 ? 19 : side <= 30 ? 18 : 17;
            }

            return (offset + sector) * 256;
        }
    }
}
