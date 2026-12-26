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
using NUnit.Framework;
using RetroIO.Storage.Core;
using RetroIO.Storage.Local.Drivers;
using static RetroIO.Storage.Local.Tests.CbmTestDisk;

namespace RetroIO.Storage.Local.Tests
{
    /// <summary>
    /// 1581 partitions used as directories: listed, read, written, and kept apart from the rest of the disk.
    /// </summary>
    /// <remarks>
    /// The partitions are made here byte by byte, as c1541 formats them, because no driver makes them yet.
    /// </remarks>
    [TestFixture]
    [Category("CBM")]
    public sealed class CbmPartitionTests
    {
        private const int Tracks = 5;
        private const int BlocksInside = (Tracks - 1) * 40; // the first track is for the directory

        // On both sides of track 40, because the two halves are in different BAM sectors.
        [Test]
        public void FilesInAPartition_AreKeptApartFromTheDisk([Values(10, 41, 76)] int start)
        {
            using MemoryStream stream = DiskWithPartition(start, Tracks);
            CommodoreDiskDriver driver = Mount(stream);
            int free = FreeBlocks(driver);
            driver.WriteFile("/SAME", Content(1, 1000));
            driver.WriteFile("/SUB/SAME", Content(2, 2000));
            driver.WriteFile("/sub/other", Content(3, 10));
            Assert.That(FreeBlocks(driver), Is.EqualTo(free - 4), "only the root file takes blocks of the disk");
            driver.Dispose();

            using CommodoreDiskDriver again = Mount(ToStream(stream.ToArray()));
            Assert.That(again.ReadFile("/SAME"), Is.EqualTo(Content(1, 1000)));
            Assert.That(again.ReadFile("/SUB/SAME"), Is.EqualTo(Content(2, 2000)));
            Assert.That(Names(again, "/"), Is.EqualTo("SUB SAME"));
            Assert.That(Names(again, "/SUB"), Is.EqualTo("SAME OTHER"));
            Assert.That(Names(again, "/SUB/"), Is.EqualTo("SAME OTHER"));
            Assert.That(again.ListDirectory("/")[0].Metadata.IsDirectory, Is.True);
            Assert.That(again.ListDirectory("/SUB")[0].Metadata.Path, Is.EqualTo("/SUB/SAME"));
            Assert.That(again.GetMetadata("/SUB/SAME")!.Path, Is.EqualTo("/SUB/SAME"));
            Assert.That(again.GetMetadata("/SUB/NONE"), Is.Null);

            again.RenameFile("/SUB/OTHER", "/SUB/THIRD");
            again.DeleteFile("/SUB/SAME");
            Assert.That(Names(again, "/SUB"), Is.EqualTo("THIRD"));
            Assert.That(again.ReadFile("/SAME"), Is.EqualTo(Content(1, 1000)));
        }

        [Test]
        public void AFullPartition_RefusesTheNextFile_AndWritesNothingOutside()
        {
            using MemoryStream stream = DiskWithPartition(41, Tracks);
            using CommodoreDiskDriver driver = Mount(stream);
            byte[] before = stream.ToArray();
            driver.WriteFile("/SUB/ALL", new byte[BlocksInside * DataPerBlock]);
            Assert.Throws<IOException>(() => driver.WriteFile("/SUB/MORE", new byte[1]));
            Assert.That(Names(driver, "/SUB"), Is.EqualTo("ALL"));

            byte[] after = stream.ToArray();
            int first = Offset(41, 0);
            int end = Offset(41 + Tracks, 0);
            Assert.That(after.AsSpan(0, first).SequenceEqual(before.AsSpan(0, first)), Is.True, "before the partition");
            Assert.That(after.AsSpan(end).SequenceEqual(before.AsSpan(end)), Is.True, "after the partition");

            driver.DeleteFile("/SUB/ALL");
            driver.WriteFile("/SUB/ALL", new byte[BlocksInside * DataPerBlock]);
        }

        [Test]
        public void MoreThanEightFiles_GrowTheDirectoryOfThePartition([Values(10, 41)] int start)
        {
            using MemoryStream stream = DiskWithPartition(start, Tracks);
            using CommodoreDiskDriver driver = Mount(stream);
            for (int i = 0; i < 20; i++)
            {
                driver.WriteFile("/SUB/F" + i, Content(i, 300));
            }

            Assert.That(driver.ListDirectory("/SUB"), Has.Length.EqualTo(20));
            Assert.That(driver.ReadFile("/SUB/F19"), Is.EqualTo(Content(19, 300)));
            Assert.That(driver.ListDirectory("/"), Has.Length.EqualTo(1));
        }

        [Test]
        public void PropertiesAndRelativeFiles_WorkInAPartition()
        {
            using MemoryStream stream = DiskWithPartition(41, Tracks);
            using CommodoreDiskDriver driver = Mount(stream);
            Dictionary<string, object> relative = new Dictionary<string, object>
            {
                { CommodoreDiskDriver.FileTypeKey, "REL" }, { CommodoreDiskDriver.RecordLengthKey, 50 }, { CommodoreDiskDriver.LockedKey, true },
            };
            driver.WriteFileWithProperties("/SUB/DATA", Content(1, 500), relative);
            IDictionary<string, object> read = driver.GetFileProperties("/SUB/DATA")!;
            Assert.That(read[CommodoreDiskDriver.FileTypeKey], Is.EqualTo("REL"));
            Assert.That(read[CommodoreDiskDriver.RecordLengthKey], Is.EqualTo(50));
            Assert.That(read[CommodoreDiskDriver.LockedKey], Is.True);
        }

        [Test]
        public void APartitionInAPartition_IsOpenedToo()
        {
            byte[] image = DiskWithPartition(41, 10).ToArray();
            AddPartition(image, 41, "INNER", 45, 3);
            using CommodoreDiskDriver driver = Mount(ToStream(image));
            driver.WriteFile("/SUB/INNER/DEEP", Content(4, 600));
            Assert.That(Names(driver, "/SUB/INNER"), Is.EqualTo("DEEP"));
            Assert.That(driver.ReadFile("/SUB/INNER/DEEP"), Is.EqualTo(Content(4, 600)));
            Assert.That(Names(driver, "/SUB"), Is.EqualTo("INNER"));
        }

        [Test]
        public void APartitionThatIsNotFormatted_IsAFile_AndNothingIsWrittenIntoIt()
        {
            byte[] image = DiskWithPartition(41, Tracks).ToArray();
            Array.Clear(image, Offset(41, 0), 4 * BlockSize);
            using MemoryStream stream = ToStream(image);
            using CommodoreDiskDriver driver = Mount(stream);
            Assert.That(driver.ListDirectory("/")[0].Metadata.IsDirectory, Is.False);
            Assert.Throws<IOException>(() => driver.ListDirectory("/SUB"));
            Assert.Throws<IOException>(() => driver.WriteFile("/SUB/FILE", new byte[1]));
            Assert.Throws<IOException>(() => driver.DeleteFile("/SUB"));
            Assert.That(stream.ToArray(), Is.EqualTo(image));
        }

        [Test]
        public void RenameIntoOrOutOfAPartition_IsRefused()
        {
            using MemoryStream stream = DiskWithPartition(41, Tracks);
            using CommodoreDiskDriver driver = Mount(stream);
            driver.WriteFile("/A", new byte[1]);
            driver.WriteFile("/SUB/B", new byte[1]);
            Assert.Throws<IOException>(() => driver.RenameFile("/A", "/SUB/A"));
            Assert.Throws<IOException>(() => driver.RenameFile("/SUB/B", "/B"));
            Assert.That(Names(driver, "/"), Is.EqualTo("SUB A"));
        }

        /// <summary>
        /// c1541 formats the partition and writes into it, RetroIO reads that and writes more, and c1541 reads
        /// RetroIO's file back.
        /// </summary>
        [Test]
        public void C1541_AndThisDriver_ReadEachOthersFiles([Values(10, 41)] int start)
        {
            string? c1541 = Environment.GetEnvironmentVariable("C1541");
            if (string.IsNullOrEmpty(c1541) || !File.Exists(c1541))
            {
                Assert.Ignore("Set C1541 to the VICE c1541 program to run this test");
                return;
            }

            string folder = Directory.CreateTempSubdirectory("retroio_part_").FullName;
            try
            {
                string image = Path.Combine(folder, "part.d81");
                byte[] disk = DiskWithPartition(start, Tracks).ToArray();
                byte[] ourFormat = disk.AsSpan(Offset(start, 0), 4 * BlockSize).ToArray();
                Array.Clear(disk, Offset(start, 0), 4 * BlockSize);
                File.WriteAllBytes(image, disk);
                File.WriteAllBytes(Path.Combine(folder, "theirs.bin"), Content(7, 3000));

                Run(c1541, folder, "attach part.d81", "@ \"/0:sub\"", "@ \"n0:sub,01\"");
                Assert.That(File.ReadAllBytes(image).AsSpan(Offset(start, 0), 4 * BlockSize).ToArray(), Is.EqualTo(ourFormat), "the test's own format");

                Run(c1541, folder, "attach part.d81", "@ \"/0:sub\"", "write theirs.bin theirs");
                using (FileStream stream = new FileStream(image, FileMode.Open, FileAccess.ReadWrite))
                {
                    using CommodoreDiskDriver driver = Mount(stream);
                    Assert.That(driver.ReadFile("/SUB/THEIRS"), Is.EqualTo(Content(7, 3000)));
                    driver.WriteFile("/SUB/OURS", Content(8, 4000));
                }

                string text = Run(c1541, folder, "attach part.d81", "@ \"/0:sub\"", "dir", "read ours ours.bin", "validate", "dir");
                Assert.That(File.ReadAllBytes(Path.Combine(folder, "ours.bin")), Is.EqualTo(Content(8, 4000)), text);
                string left = (BlocksInside - 12 - 16) + " blocks free";
                Assert.That(text.Split(left), Has.Length.EqualTo(3), "the same number free before and after validate\n" + text);
            }
            finally
            {
                Directory.Delete(folder, recursive: true);
            }
        }

        internal static string Run(string c1541, string folder, params string[] commands)
        {
            ProcessStartInfo start = new ProcessStartInfo(c1541)
            {
                RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false, WorkingDirectory = folder,
            };
            using Process process = Process.Start(start)!;
            for (int i = 0; i < commands.Length; i++)
            {
                process.StandardInput.WriteLine(commands[i]);
            }

            process.StandardInput.WriteLine("quit");
            process.StandardInput.Close();
            string text = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            return text;
        }

        internal static string Names(CommodoreDiskDriver driver, string path)
        {
            DirectoryEntry[] entries = driver.ListDirectory(path);
            string[] names = new string[entries.Length];
            for (int i = 0; i < entries.Length; i++)
            {
                names[i] = entries[i].Name;
            }

            return string.Join(" ", names);
        }

        internal static MemoryStream DiskWithPartition(int start, int tracks)
        {
            byte[] image = CbmImageFactory.CreateBlank(CbmDiskType.D81, "TESTDISK", "01");
            AddPartition(image, 40, "SUB", start, tracks);
            return ToStream(image);
        }

        // Puts a formatted partition first in the empty directory on dirTrack.
        internal static void AddPartition(byte[] image, int dirTrack, string name, int start, int tracks)
        {
            int entry = Offset(dirTrack, 3) + 2;
            image[entry] = 0x85;
            image[entry + 1] = (byte)start;
            PutName(image, entry + 3, name);
            image[entry + 28] = (byte)(tracks * 40);
            image[entry + 29] = (byte)(tracks * 40 >> 8);

            int header = Offset(start, 0);
            byte[] fields = { (byte)start, 3, 0x44, 0 };
            fields.CopyTo(image, header);
            byte[] id = { 0xA0, 0xA0, (byte)'0', (byte)'1', 0xA0, (byte)'3', (byte)'D', 0xA0, 0xA0 };
            PutName(image, header + 4, name);
            id.CopyTo(image, header + 0x14);
            for (int s = 1; s <= 2; s++)
            {
                byte[] bam = { s == 1 ? (byte)start : (byte)0, s == 1 ? (byte)2 : (byte)0xFF, 0x44, 0xBB, (byte)'0', (byte)'1', 0xC0 };
                bam.CopyTo(image, Offset(start, s));
            }

            image[Offset(start, 3) + 1] = 0xFF;
            byte[] used = new byte[6];
            byte[] free = { 40, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF };
            byte[] directory = { 36, 0xF0, 0xFF, 0xFF, 0xFF, 0xFF };
            for (int t = start; t < start + tracks; t++)
            {
                int place = Offset(0, t <= 40 ? 1 : 2) + 0x10 + (t - 1) % 40 * 6;
                used.CopyTo(image, place + Offset(dirTrack + 1, 0));
                (t == start ? directory : free).CopyTo(image, place + Offset(start + 1, 0));
            }
        }

        private static void PutName(byte[] image, int at, string name)
        {
            for (int i = 0; i < 16; i++)
            {
                image[at + i] = i < name.Length ? (byte)name[i] : (byte)0xA0;
            }
        }

        internal static int Offset(int track, int sector) => ((track - 1) * 40 + sector) * BlockSize;
    }
}
