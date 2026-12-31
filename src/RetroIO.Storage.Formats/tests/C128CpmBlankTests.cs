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
using RetroIO.Tests;

namespace RetroIO.Storage.Formats.Tests
{
    /// <summary>
    /// New C128 CP/M disks, as Commodore's FORMAT program (C128 CP/M 3, FORMAT.ASM of 08 June 1987,
    /// on the CP/M 3 system disk) makes them, checked against real disks.
    /// </summary>
    /// <remarks>
    /// What FORMAT writes, from its source:
    ///  - 1541 and 1571: track 1 sector 0 is the "CBM" boot sector (byte 255 FFh on a 1571), the
    ///    directory sectors of track 1 are E5h, and track 18 sector 0 (and track 53 sector 0 on a
    ///    1571) is a Commodore header named "CP/M PLUS" whose BAM marks every block used.
    ///  - 1581: the disk is formatted with fill byte E5h, and track 40 sectors 0 to 9 (two BAM
    ///    sectors, the header and the boot and loader code) are written.
    /// The sectors FORMAT does not write hold zeros on all four real 1541 and 1571 CP/M disks here.
    /// </remarks>
    [TestFixture]
    public class C128CpmBlankTests
    {
        private static string Image(string name) => TestData.FromVariable(TestData.TestImagesVariable, Path.Combine("cpm", "c128", name));

        [TestCase("c128-1541", 683)]
        [TestCase("c128-1571", 1366)]
        [TestCase("c128-1581", 3200)]
        [TestCase("c64-1541", 683)]
        public void ABlank_MountsEmpty_TakesAFile_AndIsFoundAgainByDetection(string layoutId, int sectors)
        {
            CpmDriverProvider cpm = new CpmDriverProvider();
            byte[] blank = cpm.CreateBlank(layoutId, new Dictionary<string, string>());
            Assert.That(blank.Length, Is.EqualTo(sectors * 256));

            MemoryStream stream = new MemoryStream();
            stream.Write(blank, 0, blank.Length);
            stream.Position = 0;
            IFileSystemDriver driver = cpm.Mount(stream, false, layoutId);
            Assert.That(driver.ListDirectory("/").Length, Is.EqualTo(0), "a new disk has no files");

            byte[] data = new byte[3000];
            for (int i = 0; i < data.Length; i++)
            {
                data[i] = (byte)(i * 7);
            }

            driver.WriteFile("/HELLO.TXT", data);
            byte[] written = stream.ToArray();

            CpmDriver again = new CpmDriver();
            again.Mount(new MemoryStream(written), true);
            byte[] back = again.ReadFile("/HELLO.TXT");
            Assert.That(back.AsSpan(0, data.Length).SequenceEqual(data), Is.True, "the file reads back");
        }

        [Test]
        public void A1541Blank_HasTheBytesFormatWrites_AsOnARealDisk()
        {
            byte[] real = File.ReadAllBytes(RequireImage(Image("28may87-1.d64")));
            byte[] blank = new CpmDriverProvider().CreateBlank("c128-1541", new Dictionary<string, string>());

            Assert.That(Sector(blank, 1, 0).SequenceEqual(Sector(real, 1, 0)), Is.True, "track 1 sector 0, the CBM boot sector");
            Assert.That(Sector(blank, 18, 0).SequenceEqual(Sector(real, 18, 0)), Is.True, "track 18 sector 0, the Commodore header");
            CheckTheRestOfTheDisk(blank, 35, new[] { 3, 4, 9, 10, 14, 15, 19, 20 });
        }

        [Test]
        public void A1571Blank_HasTheBytesFormatWrites_AsOnARealDisk()
        {
            byte[] real = File.ReadAllBytes(RequireImage(Image("MBASIC.d71")));
            byte[] blank = new CpmDriverProvider().CreateBlank("c128-1571", new Dictionary<string, string>());

            Assert.That(Sector(blank, 1, 0).SequenceEqual(Sector(real, 1, 0)), Is.True, "track 1 sector 0, the CBM boot sector with FFh last");
            Assert.That(Sector(blank, 18, 0).SequenceEqual(Sector(real, 18, 0)), Is.True, "track 18 sector 0");
            Assert.That(Sector(blank, 53, 0).SequenceEqual(Sector(real, 53, 0)), Is.True, "track 53 sector 0");
            CheckTheRestOfTheDisk(blank, 70, new[] { 1, 2, 3, 4, 7, 8, 9, 10, 12, 13, 14, 15, 17, 18, 19, 20 });
        }

        [Test]
        public void A1581Blank_HasTheBytesFormatWrites_AsOnARealDisk()
        {
            byte[] real = File.ReadAllBytes(RequireImage(Image("cpm3.0.622-5002336.d81")));
            byte[] blank = new CpmDriverProvider().CreateBlank("c128-1581", new Dictionary<string, string>());

            int track40 = 39 * 40 * 256;
            Assert.That(blank.AsSpan(track40, 2560).SequenceEqual(real.AsSpan(track40, 2560)), Is.True, "track 40 sectors 0 to 9");
            for (int i = 0; i < blank.Length; i++)
            {
                if (i >= track40 && i < track40 + 2560)
                {
                    continue;
                }

                if (blank[i] != 0xE5)
                {
                    Assert.Fail("byte " + i + " is " + blank[i].ToString("X2") + ", not the fill byte E5h");
                }
            }
        }

        [Test]
        public void AC64Blank_HasTheBytesFormatWrites()
        {
            // FORMAT.ASM c64$ss$dsk$def: track 1 sector 0 is E5h with "KMBE" first, track 3 sectors 0
            // to 7 are E5h; the drive's GCR format writes no directory or header (1571 User's Guide,
            // chapter 10), and unwritten sectors hold zeros as on the real C128 disks.
            byte[] blank = new CpmDriverProvider().CreateBlank("c64-1541", new Dictionary<string, string>());
            ReadOnlySpan<byte> boot = Sector(blank, 1, 0);
            Assert.That(boot.Slice(0, 4).SequenceEqual("KMBE"u8), Is.True, "KMBE");
            for (int track = 1; track <= 35; track++)
            {
                for (int sector = 0; sector < SectorsOn(track); sector++)
                {
                    ReadOnlySpan<byte> bytes = Sector(blank, track, sector);
                    bool e5 = (track == 1 && sector == 0) || (track == 3 && sector < 8);
                    for (int i = track == 1 && sector == 0 ? 4 : 0; i < 256; i++)
                    {
                        if (bytes[i] != (e5 ? 0xE5 : 0))
                        {
                            Assert.Fail("track " + track + " sector " + sector + " byte " + i + " is " + bytes[i].ToString("X2"));
                        }
                    }
                }
            }
        }

        // Every sector except track 1 sector 0 and the header sectors: E5h on track 1 at the listed
        // directory sectors, zero everywhere else.
        private static void CheckTheRestOfTheDisk(byte[] blank, int tracks, int[] directorySectors)
        {
            for (int track = 1; track <= tracks; track++)
            {
                for (int sector = 0; sector < SectorsOn(track); sector++)
                {
                    if ((track == 1 && sector == 0) || ((track == 18 || track == 53) && sector == 0))
                    {
                        continue;
                    }

                    byte expected = track == 1 && Array.IndexOf(directorySectors, sector) >= 0 ? (byte)0xE5 : (byte)0;
                    ReadOnlySpan<byte> bytes = Sector(blank, track, sector);
                    for (int i = 0; i < bytes.Length; i++)
                    {
                        if (bytes[i] != expected)
                        {
                            Assert.Fail("track " + track + " sector " + sector + " byte " + i + " is " + bytes[i].ToString("X2") + ", not " + expected.ToString("X2"));
                        }
                    }
                }
            }
        }

        private static int SectorsOn(int track)
        {
            int side = ((track - 1) % 35) + 1;
            return side <= 17 ? 21 : side <= 24 ? 19 : side <= 30 ? 18 : 17;
        }

        private static ReadOnlySpan<byte> Sector(byte[] image, int track, int sector)
        {
            int offset = 0;
            for (int t = 1; t < track; t++)
            {
                offset += SectorsOn(t);
            }

            return image.AsSpan((offset + sector) * 256, 256);
        }

        private static string RequireImage(string path)
        {
            if (!File.Exists(path))
            {
                Assert.Ignore("test image not found: " + path);
            }

            return path;
        }
    }
}
