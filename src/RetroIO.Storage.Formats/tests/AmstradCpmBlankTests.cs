//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using RetroIO.Storage.Core;
using RetroIO.Storage.Formats.Drivers;

namespace RetroIO.Storage.Formats.Tests
{
    /// <summary>
    /// New Amstrad CPC data-format and PCW disks, as DSK image files.
    /// </summary>
    /// <remarks>
    /// The layouts are John Elliott's Amstrad format notes (seasip.info/Cpm/amsform.html): CPC data
    /// format 40 tracks of nine 512-byte sectors C1h to C9h, no reserved tracks, format gap 52h; PCW
    /// 180K 40 tracks of sectors 01h to 09h, one reserved track, format gap 52h, and a disk whose
    /// specification sector is all E5h is that format. Fill byte E5h as on every real CPC and PCW
    /// image here.
    /// </remarks>
    [TestFixture]
    public class AmstradCpmBlankTests
    {
        [TestCase("amstrad-cpc-data", 0xC1)]
        [TestCase("amstrad-pcw-180k", 0x01)]
        public void ABlank_IsAStandardDskFile_OfNineE5SectorsATrack(string layoutId, int firstId)
        {
            byte[] dsk = new CpmDriverProvider().CreateBlank(layoutId, new Dictionary<string, string>());
            Assert.That(System.Text.Encoding.ASCII.GetString(dsk, 0, 8), Is.EqualTo("MV - CPC"));
            Assert.That(dsk[0x30], Is.EqualTo(40), "tracks");
            Assert.That(dsk[0x31], Is.EqualTo(1), "sides");
            Assert.That(dsk[0x32] | (dsk[0x33] << 8), Is.EqualTo(0x1300), "track size: header and nine 512-byte sectors");
            Assert.That(dsk.Length, Is.EqualTo(256 + (40 * 0x1300)));

            for (int track = 0; track < 40; track++)
            {
                int at = 256 + (track * 0x1300);
                Assert.That(System.Text.Encoding.ASCII.GetString(dsk, at, 10), Is.EqualTo("Track-Info"));
                Assert.That(dsk[at + 0x10], Is.EqualTo(track), "track number");
                Assert.That(dsk[at + 0x14], Is.EqualTo(2), "512-byte sectors");
                Assert.That(dsk[at + 0x15], Is.EqualTo(9), "sectors");
                Assert.That(dsk[at + 0x16], Is.EqualTo(0x52), "format gap");
                Assert.That(dsk[at + 0x17], Is.EqualTo(0xE5), "fill byte");
                bool[] seen = new bool[9];
                for (int s = 0; s < 9; s++)
                {
                    int id = dsk[at + 0x18 + (s * 8) + 2] - firstId;
                    Assert.That(id, Is.InRange(0, 8));
                    Assert.That(seen[id], Is.False, "each sector ID once");
                    seen[id] = true;
                    Assert.That(dsk[at + 0x18 + (s * 8)], Is.EqualTo(track), "C");
                    Assert.That(dsk[at + 0x18 + (s * 8) + 3], Is.EqualTo(2), "N");
                }

                for (int i = at + 256; i < at + 0x1300; i++)
                {
                    if (dsk[i] != 0xE5)
                    {
                        Assert.Fail("track " + track + " data byte " + (i - at - 256) + " is not E5h");
                    }
                }
            }
        }

        [TestCase("cpm86-160k", 163840, 0)]
        [TestCase("cpm86-320k", 327680, 1)]
        public void ACpm86Blank_IsE5_WithTheSideCountInTheLastByteOfTheFirstSector(string layoutId, int size, int last)
        {
            // Commodore's C128 FORMAT.ASM, ST$ibm$ss and ST$ibm$ds: E5h throughout, and track 0
            // sector 1 ends in 0 (one side) or 1 (two sides), as on the real IBM CP/M-86 disks here.
            byte[] blank = new CpmDriverProvider().CreateBlank(layoutId, new Dictionary<string, string>());
            Assert.That(blank.Length, Is.EqualTo(size));
            Assert.That(blank[511], Is.EqualTo(last));
            for (int i = 0; i < blank.Length; i++)
            {
                if (i != 511 && blank[i] != 0xE5)
                {
                    Assert.Fail("byte " + i + " is not E5h");
                }
            }
        }

        [TestCase("amstrad-cpc-data")]
        [TestCase("amstrad-pcw-180k")]
        [TestCase("cpm86-160k")]
        [TestCase("cpm86-320k")]
        public void ABlank_MountsEmpty_TakesAFile_AndIsFoundAgainByDetection(string layoutId)
        {
            CpmDriverProvider cpm = new CpmDriverProvider();
            byte[] blank = cpm.CreateBlank(layoutId, new Dictionary<string, string>());
            MemoryStream stream = new MemoryStream();
            stream.Write(blank, 0, blank.Length);
            stream.Position = 0;
            IFileSystemDriver driver = cpm.Mount(stream, false, layoutId);
            Assert.That(driver.ListDirectory("/").Length, Is.EqualTo(0));

            byte[] data = new byte[5000];
            for (int i = 0; i < data.Length; i++)
            {
                data[i] = (byte)(i * 3);
            }

            driver.WriteFile("/GAME.BAS", data);
            CpmDriver again = new CpmDriver();
            again.Mount(new MemoryStream(stream.ToArray()), true);
            Assert.That(again.ReadFile("/GAME.BAS").AsSpan(0, data.Length).SequenceEqual(data), Is.True);
        }
    }
}
