//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Numerics;
using NUnit.Framework;
using RetroIO.Storage.Core;
using RetroIO.Storage.Local.Drivers;
using static RetroIO.Storage.Local.Tests.CbmTestDisk;

namespace RetroIO.Storage.Local.Tests
{
    /// <summary>
    /// 1581 (.d81) tests that make their own disk with <see cref="CbmImageFactory"/>, so they run
    /// without any image files. Everything goes through <see cref="CommodoreDiskDriver"/>, the class a
    /// program uses. Only the test that compares with the VICE program c1541 needs something from
    /// outside, and it says so when the C1541 environment variable is not set.
    /// </summary>
    [TestFixture]
    [Category("CBM")]
    public class CbmD81Tests
    {
        private const int ImageSize = 819200;
        private const int ErrorMapSize = 3200;       // one byte for each of the 3200 sectors
        private const int SectorsPerTrack = 40;
        private const int FreshFreeBlocks = 3160;    // 79 tracks of 40; track 40 is the directory's
        private const int BlocksBeforeTrack40 = 39 * SectorsPerTrack;

        private static int BamEntryOffset(int track)
        {
            // Tracks 1-40 are in sector 1 of track 40, tracks 41-80 in sector 2: 6 bytes each from 10h.
            int sector = track <= 40 ? 1 : 2;
            int index = (track - 1) % 40;
            return (BlocksBeforeTrack40 + sector) * BlockSize + 0x10 + index * 6;
        }

        // The free count of every track must be the number of bits set in its bitmap.
        private static void AssertBamCountsMatchBitmaps(byte[] image)
        {
            for (int track = 1; track <= 80; track++)
            {
                int entry = BamEntryOffset(track);
                int bits = 0;
                for (int i = 1; i <= 5; i++)
                {
                    bits += BitOperations.PopCount(image[entry + i]);
                }

                Assert.That(image[entry], Is.EqualTo(bits), $"free count of track {track}");
            }
        }

        [Test]
        public void Blank_MountsEmpty_WithAllBlocksFree()
        {
            using MemoryStream stream = Blank(CbmDiskType.D81);
            using CommodoreDiskDriver driver = Mount(stream);

            Assert.That(driver.ListDirectory("/"), Is.Empty);
            Assert.That(driver.VolumeLabel, Is.EqualTo("TESTDISK"));
            Assert.That(FreeBlocks(driver), Is.EqualTo(FreshFreeBlocks));
        }

        /// <summary>
        /// Sizes on both sides of a block edge, and one file that goes past the directory track, so
        /// both BAM sectors are used. The disk is mounted again to read from the image, not from memory.
        /// </summary>
        [Test]
        public void Files_WriteRemountReadDelete()
        {
            int[] sizes = { 0, 1, 254, 255, 508, 509, (BlocksBeforeTrack40 + 100) * DataPerBlock };
            using MemoryStream stream = Blank(CbmDiskType.D81);
            int used = 0;
            CommodoreDiskDriver driver = Mount(stream);
            for (int i = 0; i < sizes.Length; i++)
            {
                driver.WriteFile("/FILE" + i, Content(i, sizes[i]));
                used += Math.Max(1, (sizes[i] + DataPerBlock - 1) / DataPerBlock);
                Assert.That(FreeBlocks(driver), Is.EqualTo(FreshFreeBlocks - used), $"after {sizes[i]} bytes");
            }

            driver.Dispose();
            byte[] written = stream.ToArray();
            Assert.That(written, Has.Length.EqualTo(ImageSize));
            AssertBamCountsMatchBitmaps(written);

            using MemoryStream second = ToStream(written);
            driver = Mount(second);
            DirectoryEntry[] entries = driver.ListDirectory("/");
            Assert.That(entries, Has.Length.EqualTo(sizes.Length));
            for (int i = 0; i < sizes.Length; i++)
            {
                Assert.That(entries[i].Name, Is.EqualTo("FILE" + i));
                Assert.That(driver.ReadFile("/FILE" + i), Is.EqualTo(Content(i, sizes[i])), $"{sizes[i]} bytes");
            }

            for (int i = 0; i < sizes.Length; i++)
            {
                driver.DeleteFile("/FILE" + i);
            }

            Assert.That(driver.ListDirectory("/"), Is.Empty);
            Assert.That(FreeBlocks(driver), Is.EqualTo(FreshFreeBlocks), "every block came back");
            driver.Dispose();
            AssertBamCountsMatchBitmaps(second.ToArray());
        }

        [Test]
        public void DiskFull_IsRefused_AndLosesNoBlocks()
        {
            using MemoryStream stream = Blank(CbmDiskType.D81);
            using CommodoreDiskDriver driver = Mount(stream);
            byte[] big = Content(1, (FreshFreeBlocks - 1) * DataPerBlock);
            driver.WriteFile("/BIG", big);
            Assert.That(FreeBlocks(driver), Is.EqualTo(1));

            Assert.Throws<IOException>(() => driver.WriteFile("/TOOBIG", Content(2, 2 * DataPerBlock)));

            Assert.That(FreeBlocks(driver), Is.EqualTo(1), "a refused file keeps no blocks");
            Assert.That(driver.ListDirectory("/"), Has.Length.EqualTo(1));
            Assert.That(driver.ReadFile("/BIG"), Is.EqualTo(big));
        }

        /// <summary>
        /// A directory sector holds 8 entries, so the ninth file needs a second one on track 40.
        /// </summary>
        [Test]
        public void Directory_GrowsPastOneSector()
        {
            const int FileCount = 20;
            using MemoryStream stream = Blank(CbmDiskType.D81);
            using CommodoreDiskDriver driver = Mount(stream);
            for (int i = 0; i < FileCount; i++)
            {
                driver.WriteFile("/FILE" + i, Content(i, 300));
            }

            Assert.That(driver.ListDirectory("/"), Has.Length.EqualTo(FileCount));
            Assert.That(FreeBlocks(driver), Is.EqualTo(FreshFreeBlocks - 2 * FileCount), "the directory takes no file blocks");
            for (int i = 0; i < FileCount; i++)
            {
                Assert.That(driver.ReadFile("/FILE" + i), Is.EqualTo(Content(i, 300)));
            }
        }

        /// <summary>
        /// On a blank disk only sectors 0-3 of track 40 are taken. The six bytes were read from a disk
        /// formatted by c1541 of VICE 3.9.
        /// </summary>
        [Test]
        public void Blank_BamOfDirectoryTrack_IsAsC1541WritesIt()
        {
            byte[] image = CbmImageFactory.CreateBlank(CbmDiskType.D81, "TESTDISK", "01");
            byte[] entry = image.AsSpan(BamEntryOffset(40), 6).ToArray();
            Assert.That(entry, Is.EqualTo(new byte[] { 0x24, 0xF0, 0xFF, 0xFF, 0xFF, 0xFF }));
        }

        private static MemoryStream BlankWithErrorMap()
        {
            byte[] image = CbmImageFactory.CreateBlank(CbmDiskType.D81, "TESTDISK", "01");
            Array.Resize(ref image, ImageSize + ErrorMapSize);
            for (int i = 0; i < ErrorMapSize; i++)
            {
                image[ImageSize + i] = (byte)(i * 3 + 1);
            }

            return ToStream(image);
        }

        [Test]
        public void ImageWithErrorMap_KeepsItsSizeAndMap()
        {
            using MemoryStream stream = BlankWithErrorMap();
            byte[] before = stream.ToArray();
            CommodoreDiskDriver driver = Mount(stream);
            byte[] content = Content(3, 5000);
            driver.WriteFile("/HELLO", content);
            Assert.That(driver.ReadFile("/HELLO"), Is.EqualTo(content));
            driver.Dispose();

            byte[] after = stream.ToArray();
            Assert.That(after, Has.Length.EqualTo(ImageSize + ErrorMapSize));
            Assert.That(after.AsSpan(ImageSize).ToArray(), Is.EqualTo(before.AsSpan(ImageSize).ToArray()));
        }

        // A blank disk with one partition entry, "PART": type CBM (85h), 3 tracks from 60/0. The first
        // block starts with 60 and 3, the link a partition used as a subdirectory has to its first
        // directory sector, so code that takes the partition for a file follows it.
        // The entry is made here from the layout in the code; it is not from a real 1581.
        private static byte[] DiskWithPartition()
        {
            const int FirstTrack = 60;
            const int Tracks = 3;
            byte[] image = CbmImageFactory.CreateBlank(CbmDiskType.D81, "TESTDISK", "01");
            int entry = (BlocksBeforeTrack40 + 3) * BlockSize;
            image[entry + 2] = 0x85;
            image[entry + 3] = FirstTrack;
            image[entry + 4] = 0;
            image.AsSpan(entry + 5, 16).Fill(0xA0);
            "PART"u8.CopyTo(image.AsSpan(entry + 5));
            image[entry + 30] = Tracks * SectorsPerTrack;
            for (int track = FirstTrack; track < FirstTrack + Tracks; track++)
            {
                image.AsSpan(BamEntryOffset(track), 6).Clear();
            }

            int first = (FirstTrack - 1) * SectorsPerTrack * BlockSize;
            image[first] = FirstTrack;
            image[first + 1] = 3;
            return image;
        }

        /// <summary>
        /// A partition is a range of blocks, not a chain, so what is right for a file is wrong for it:
        /// each is refused and the image stays as it was.
        /// </summary>
        [Test]
        public void Partition_IsNotTreatedAsAFile()
        {
            byte[] image = DiskWithPartition();
            using MemoryStream stream = ToStream(image);
            CommodoreDiskDriver driver = Mount(stream);
            DirectoryEntry[] entries = driver.ListDirectory("/");
            Assert.That(entries, Has.Length.EqualTo(1));
            Assert.That(driver.GetMetadata("/PART")!.IsDirectory, Is.False, "never formatted, so there is no directory in it");

            Assert.Throws<IOException>(() => driver.ReadFile("/PART"));
            Assert.Throws<IOException>(() => driver.DeleteFile("/PART"));
            Assert.Throws<IOException>(() => driver.WriteFile("/PART", Content(1, 300)));
            Dictionary<string, object> toProgram = new Dictionary<string, object> { { CommodoreDiskDriver.FileTypeKey, "PRG" } };
            Assert.Throws<IOException>(() => driver.SetFileProperties("/PART", toProgram));

            driver.Dispose();
            Assert.That(stream.ToArray().AsSpan().SequenceEqual(image), Is.True, "the image is unchanged");
        }

        /// <summary>
        /// Both ways against a second program: RetroIO reads a disk c1541 formatted and filled, and
        /// c1541 reads a file RetroIO added to it.
        /// </summary>
        [Test]
        public void DiskMadeByC1541_ReadsAndWritesBothWays()
        {
            string? c1541 = Environment.GetEnvironmentVariable("C1541");
            if (string.IsNullOrEmpty(c1541) || !File.Exists(c1541))
            {
                Assert.Ignore("Set C1541 to the VICE c1541 program to run this test");
                return;
            }

            string folder = Directory.CreateTempSubdirectory("retroio_d81_").FullName;
            try
            {
                string image = Path.Combine(folder, "vice.d81");
                string input = Path.Combine(folder, "in.bin");
                string output = Path.Combine(folder, "out.bin");
                byte[] theirs = Content(4, 5000);
                byte[] ours = Content(5, 7000);
                File.WriteAllBytes(input, theirs);
                RunC1541(c1541, "-format", "testdisk,01", "d81", image);
                const int TheirCount = 10; // more than one directory sector
                for (int i = 0; i < TheirCount; i++)
                {
                    RunC1541(c1541, "-attach", image, "-write", input, "theirs" + i);
                }

                int free;
                using (FileStream stream = new FileStream(image, FileMode.Open, FileAccess.ReadWrite))
                using (CommodoreDiskDriver driver = Mount(stream))
                {
                    Assert.That(driver.ListDirectory("/"), Has.Length.EqualTo(TheirCount));
                    Assert.That(FreeBlocks(driver), Is.EqualTo(FreshFreeBlocks - TheirCount * 20), "5000 bytes are 20 blocks");
                    for (int i = 0; i < TheirCount; i++)
                    {
                        Assert.That(driver.ReadFile("/THEIRS" + i), Is.EqualTo(theirs));
                    }

                    driver.DeleteFile("/THEIRS0");
                    driver.WriteFile("/OURS", ours);
                    free = FreeBlocks(driver);
                }

                string listing = RunC1541(c1541, "-attach", image, "-list");
                Assert.That(listing, Does.Contain($"{free} blocks free"));
                Assert.That(listing.ToLowerInvariant(), Does.Not.Contain("\"theirs0\""));

                // c1541 finds a name stored as a C64 types it (41h-5Ah) when it is given in lower case.
                RunC1541(c1541, "-attach", image, "-read", "ours", output);
                Assert.That(File.ReadAllBytes(output), Is.EqualTo(ours));
            }
            finally
            {
                Directory.Delete(folder, recursive: true);
            }
        }

        private static string RunC1541(string program, params string[] arguments)
        {
            ProcessStartInfo start = new ProcessStartInfo(program)
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (string argument in arguments)
            {
                start.ArgumentList.Add(argument);
            }

            using Process process = Process.Start(start)!;
            string text = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            Assert.That(process.ExitCode, Is.EqualTo(0), "c1541 " + string.Join(' ', arguments) + "\n" + text);
            return text;
        }
    }
}
