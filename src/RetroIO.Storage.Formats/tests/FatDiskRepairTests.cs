//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using NUnit.Framework;
using RetroIO.Storage.Core;
using RetroIO.Storage.Formats.Drivers;

namespace RetroIO.Storage.Formats.Tests
{
    /// <summary>
    /// Faults found on 27 December 2026 in the PC disks made and changed here: no sectors per track and heads in the boot sector, the
    /// wrong media byte, no dates, and files or clusters lost when a folder is full. mtools and fsck.fat look at the result.
    /// </summary>
    [TestFixture]
    [Category("PC")]
    public sealed class FatDiskRepairTests
    {
        private const int EntrySize = 32;
        private static readonly Dictionary<string, string> NoOptions = new Dictionary<string, string>();

        // The media byte and the geometry that mformat of mtools 4.0.49 writes for the same sizes.
        [TestCase("pc-360k", 0xFD, 9, 2)]
        [TestCase("pc-720k", 0xF9, 9, 2)]
        [TestCase("pc-1200k", 0xF9, 15, 2)]
        [TestCase("pc-1440k", 0xF0, 18, 2)]
        [TestCase("pc-2880k", 0xF0, 36, 2)]
        public void NewFloppy_TellsItsKindAndGeometry(string layout, int media, int sectors, int heads)
        {
            byte[] disk = Blank(layout);
            Assert.That(disk[21], Is.EqualTo(media), "in the boot sector");
            Assert.That(disk[512], Is.EqualTo(media), "in the table");
            Assert.That(disk[24] | disk[25] << 8, Is.EqualTo(sectors));
            Assert.That(disk[26] | disk[27] << 8, Is.EqualTo(heads));
            Assert.That(disk[36], Is.Zero, "the first floppy drive");
        }

        [TestCase("pc-hd-xt-10m", 17, 4)]
        [TestCase("pc-hd-at-20m", 17, 4)]
        [TestCase("pc-hd-at-62m", 17, 8)]
        public void NewHardDisk_TellsItsGeometry_AndWhereItsPartitionStarts(string layout, int sectors, int heads)
        {
            ReadOnlySpan<byte> boot = Blank(layout).AsSpan(17 * 512, 512);
            Assert.That(boot[21], Is.EqualTo(0xF8));
            Assert.That(boot[24] | boot[25] << 8, Is.EqualTo(sectors));
            Assert.That(boot[26] | boot[27] << 8, Is.EqualTo(heads));
            Assert.That(boot[28] | boot[29] << 8, Is.EqualTo(17), "sectors before the partition");
            Assert.That(boot[36], Is.EqualTo(0x80), "the first hard disk");
        }

        [Test]
        public void NewDisks_HaveTheirLabelInBothPlaces_AndDifferentSerialNumbers()
        {
            Dictionary<string, string> options = new Dictionary<string, string> { { "volumeLabel", "Games" } };
            byte[] one = new PcFloppyDriverProvider().CreateBlank("pc-720k", options);
            byte[] two = new PcFloppyDriverProvider().CreateBlank("pc-720k", options);
            Assert.That(one[38], Is.EqualTo(0x29));
            Assert.That(Encoding.ASCII.GetString(one, 43, 11), Is.EqualTo("GAMES      "));
            Assert.That(one.AsSpan(39, 4).SequenceEqual(two.AsSpan(39, 4)), Is.False);
            Assert.That(Encoding.ASCII.GetString(Blank("pc-720k"), 43, 11), Is.EqualTo("NO NAME    "));
        }

        [Test]
        public void FilesAndFolders_GetTheTimeTheyAreWritten()
        {
            using MemoryStream stream = Stream("pc-720k");
            using PcFloppyDriver driver = Mount(stream);
            DateTime before = DateTime.Now.AddSeconds(-2); // FAT counts in steps of two seconds
            driver.WriteFile("/NEW.TXT", new byte[] { 1 });
            driver.CreateDirectory("/SUB");
            Assert.That(driver.GetMetadata("/NEW.TXT")!.ModifiedTime, Is.InRange(before, DateTime.Now));
            Assert.That(driver.GetMetadata("/SUB")!.ModifiedTime, Is.InRange(before, DateTime.Now));
            Assert.That(driver.ListDirectory("/")[0].Metadata.ModifiedTime, Is.InRange(before, DateTime.Now));
        }

        // 6 May 1991 12:34:56 is A6h 16h and 5Ch 64h: (1991 - 1980) * 512 + 5 * 32 + 6, and 12 * 2048 + 34 * 32 + 28.
        [Test]
        public void Dates_AreReadAsDosWritesThem_AndAnImpossibleOneIsNone()
        {
            using MemoryStream stream = Stream("pc-720k");
            using (PcFloppyDriver driver = Mount(stream))
            {
                driver.WriteFile("/OLD.TXT", new byte[] { 1 });
                driver.WriteFile("/NONE.TXT", new byte[] { 1 });
                driver.WriteFile("/BAD.TXT", new byte[] { 1 });
                byte[] sector = Read(driver, 7);
                Set(sector, 0, 0x645C, 0x16A6);
                Set(sector, 1, 0, 0);
                Set(sector, 2, 0xFFFF, 0xFFFF);
                driver.WriteBlock(BlockAddress.FromLBA(7), sector);
                Assert.That(driver.GetMetadata("/OLD.TXT")!.ModifiedTime, Is.EqualTo(new DateTime(1991, 5, 6, 12, 34, 56)));
                Assert.That(driver.GetMetadata("/NONE.TXT")!.ModifiedTime, Is.Null);
                Assert.That(driver.GetMetadata("/BAD.TXT")!.ModifiedTime, Is.Null);

                driver.RenameFile("/OLD.TXT", "/OTHER.TXT");
                driver.CreateDirectory("/SUB");
                driver.RenameFile("/OTHER.TXT", "/SUB/MOVED.TXT");
                Assert.That(driver.GetMetadata("/SUB/MOVED.TXT")!.ModifiedTime, Is.EqualTo(new DateTime(1991, 5, 6, 12, 34, 56)), "a move keeps the date");
                driver.WriteFile("/SUB/MOVED.TXT", new byte[] { 2 });
                Assert.That(driver.GetMetadata("/SUB/MOVED.TXT")!.ModifiedTime, Is.GreaterThan(new DateTime(2020, 1, 1)), "new contents, new date");
            }
        }

        [Test]
        public void NewFile_TakesNothingFromTheDeletedOne()
        {
            using MemoryStream stream = Stream("pc-720k");
            using PcFloppyDriver driver = Mount(stream);
            driver.WriteFile("/FIRST.TXT", new byte[] { 1 });
            byte[] sector = Read(driver, 7);
            sector.AsSpan(12, 14).Fill(0x5A);
            driver.WriteBlock(BlockAddress.FromLBA(7), sector);
            driver.DeleteFile("/FIRST.TXT");
            driver.WriteFile("/SECOND.TXT", new byte[] { 2 });
            Assert.That(Read(driver, 7).AsSpan(12, 10).ToArray(), Is.All.Zero);
        }

        // Everything after the first never-used entry is unused, whatever is in it. Old DOS versions left F6h there.
        [Test]
        public void EntriesAfterTheEnd_DoNotAppear()
        {
            using MemoryStream stream = Stream("pc-720k");
            using PcFloppyDriver driver = Mount(stream);
            byte[] sector = new byte[512];
            sector.AsSpan().Fill(0xF6);
            for (int i = 0; i < 16; i++)
            {
                sector[i * EntrySize] = i == 0 ? (byte)0 : (byte)0xF6;
                sector[i * EntrySize + 11] = 0x20;
            }

            driver.WriteBlock(BlockAddress.FromLBA(7), sector);
            driver.WriteFile("/ONE.TXT", new byte[] { 1 });
            driver.WriteFile("/TWO.TXT", new byte[] { 1 });
            Assert.That(driver.ListDirectory("/"), Has.Length.EqualTo(2));
        }

        [Test]
        public void FullTopFolder_LosesNoFileAndNoRoom()
        {
            using MemoryStream stream = Stream("pc-720k");
            using PcFloppyDriver driver = Mount(stream);
            driver.CreateDirectory("/SUB");
            driver.WriteFile("/SUB/KEEP.TXT", new byte[] { 1, 2, 3 });
            for (int i = 1; i < 112; i++)
            {
                driver.WriteFile("/F" + i, Array.Empty<byte>());
            }

            driver.TryGetSpace(out long free, out _);
            Assert.Throws<IOException>(() => driver.RenameFile("/SUB/KEEP.TXT", "/KEEP.TXT"));
            Assert.That(driver.ReadFile("/SUB/KEEP.TXT"), Is.EqualTo(new byte[] { 1, 2, 3 }), "the file is where it was");
            Assert.Throws<IOException>(() => driver.CreateDirectory("/MORE"));
            driver.TryGetSpace(out long after, out _);
            Assert.That(after, Is.EqualTo(free), "no cluster is taken");
        }

        [Test]
        public void Folder_CannotBeMovedIntoItself()
        {
            using MemoryStream stream = Stream("pc-720k");
            using PcFloppyDriver driver = Mount(stream);
            driver.CreateDirectory("/A");
            driver.CreateDirectory("/A/B");
            Assert.Throws<IOException>(() => driver.RenameFile("/A", "/A/B/C"));
            Assert.That(driver.ListDirectory("/A"), Has.Length.EqualTo(1));
        }

        [Test]
        [CancelAfter(20000)]
        public void FolderWhoseChainIsALoop_IsRefused()
        {
            using MemoryStream stream = Stream("pc-720k");
            using (PcFloppyDriver driver = Mount(stream))
            {
                driver.CreateDirectory("/A"); // cluster 2
                byte[] table = Read(driver, 1);
                table[3] = 0x02; // cluster 2 goes on in cluster 2
                table[4] = (byte)(table[4] & 0xF0);
                driver.WriteBlock(BlockAddress.FromLBA(1), table);
            }

            using PcFloppyDriver again = Mount(new MemoryStream(stream.ToArray()));
            Assert.Throws<InvalidDataException>(() => again.ListDirectory("/A"));
        }

        /// <summary>
        /// Disks made before 27 December 2026 have no geometry. They open and change as before.
        /// </summary>
        [Test]
        public void DiskWithoutGeometry_StillOpens()
        {
            byte[] disk = Blank("pc-1440k");
            disk.AsSpan(24, 4).Clear();
            disk.AsSpan(36, 18).Clear();
            disk[21] = disk[512] = 0xF8;
            using MemoryStream stream = ToStream(disk);
            using PcFloppyDriver driver = Mount(stream);
            driver.WriteFile("/A.TXT", new byte[] { 1, 2 });
            Assert.That(driver.ReadFile("/A.TXT"), Is.EqualTo(new byte[] { 1, 2 }));
            Assert.That(new PcFloppyDriverProvider().DetectConfidence(new DetectionHints { FilePath = "old.img", FileSize = disk.Length, HeaderBytes = disk.AsSpan(0, 4096).ToArray() }), Is.GreaterThan(0.5f));
        }

        [Test]
        public void Mtools_AndFsck_AcceptTheDisks([Values("pc-360k", "pc-720k", "pc-1200k", "pc-1440k", "pc-2880k", "pc-hd-xt-10m", "pc-hd-at-20m")] string layout)
        {
            string mtools = OutsideProgram.FromVariable("MTOOLS");
            string fsck = OutsideProgram.FromVariable("FSCK_FAT");
            string folder = Directory.CreateTempSubdirectory("retroio-fat").FullName;
            try
            {
                bool hard = layout.StartsWith("pc-hd", StringComparison.Ordinal);
                byte[] data = AmigaHardDiskTests.Content(9, 50000);
                using MemoryStream stream = Stream(layout);
                using (IFileSystemDriver driver = new PcFloppyDriverProvider().Mount(stream, false, layout))
                {
                    for (int i = 0; i < 20; i++)
                    {
                        driver.WriteFile("/F" + i, AmigaHardDiskTests.Content(i, i * 321));
                    }

                    driver.CreateDirectory("/SUB");
                    driver.WriteFile("/SUB/OURS.DAT", data);
                    driver.DeleteFile("/F3");
                    driver.RenameFile("/F4", "/SUB/MOVED");
                }

                // The driver writes its last blocks when it closes. fsck.fat takes a file system only, not a disk with a partition table.
                byte[] all = stream.ToArray();
                File.WriteAllBytes(Path.Combine(folder, "disk.img"), hard ? all.AsSpan(17 * 512).ToArray() : all);

                File.WriteAllBytes(Path.Combine(folder, "theirs.dat"), data);
                OutsideProgram.Result check = OutsideProgram.Run(fsck, folder, "-n", "disk.img");
                Assert.That(check.ExitCode, Is.Zero, check.Output + check.Error);
                Assert.That(check.Output, Does.Not.Contain("not valid").And.Not.Contain("different"), check.Output);
                Mtools(mtools, folder, "mcopy", "-i", "disk.img", "::/SUB/OURS.DAT", "back.dat");
                Assert.That(File.ReadAllBytes(Path.Combine(folder, "back.dat")), Is.EqualTo(data));
                Mtools(mtools, folder, "mcopy", "-i", "disk.img", "theirs.dat", "::/SUB");
                Assert.That(Mtools(mtools, folder, "mdir", "-i", "disk.img", "::"), Does.Contain(DateTime.Now.Year.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                using PcFloppyDriver after = Mount(new MemoryStream(File.ReadAllBytes(Path.Combine(folder, "disk.img"))));
                Assert.That(after.ReadFile("/SUB/THEIRS.DAT"), Is.EqualTo(data));
            }
            finally
            {
                Directory.Delete(folder, recursive: true);
            }
        }

        private static string Mtools(string program, string folder, params string[] arguments)
        {
            string[] all = new string[arguments.Length + 1];
            all[0] = "-c";
            arguments.CopyTo(all, 1);
            OutsideProgram.Result result = OutsideProgram.Run(program, folder, all);
            Assert.That(result.ExitCode, Is.Zero, string.Join(' ', arguments) + ": " + result.Output + result.Error);
            return result.Output;
        }

        private static byte[] Blank(string layout) => new PcFloppyDriverProvider().CreateBlank(layout, NoOptions);

        private static MemoryStream Stream(string layout) => ToStream(Blank(layout));

        private static MemoryStream ToStream(byte[] disk)
        {
            MemoryStream stream = new MemoryStream();
            stream.Write(disk, 0, disk.Length);
            stream.Position = 0;
            return stream;
        }

        private static PcFloppyDriver Mount(Stream stream)
        {
            PcFloppyDriver driver = new PcFloppyDriver();
            driver.Mount(stream, readOnly: false);
            return driver;
        }

        private static byte[] Read(PcFloppyDriver driver, uint sector)
        {
            byte[] data = new byte[512];
            driver.ReadBlock(BlockAddress.FromLBA(sector), data);
            return data;
        }

        private static void Set(byte[] sector, int entry, int time, int date)
        {
            BitConverter.TryWriteBytes(sector.AsSpan(entry * EntrySize + 22), (ushort)time);
            BitConverter.TryWriteBytes(sector.AsSpan(entry * EntrySize + 24), (ushort)date);
        }
    }
}
