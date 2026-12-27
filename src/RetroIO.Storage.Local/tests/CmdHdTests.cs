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
using System.Text;
using NUnit.Framework;
using RetroIO.Storage.Core;
using RetroIO.Storage.Local.Drivers;
using static RetroIO.Storage.Local.Tests.CbmTestDisk;

namespace RetroIO.Storage.Local.Tests
{
    /// <summary>
    /// CMD hard disks: partitions as folders, and the native partition with its own BAM and real folders.
    /// </summary>
    /// <remarks>
    /// The disk is made here byte by byte from the CMD HD manual (figures C14 to C17) and the VICE manual (17.12),
    /// not with the code under test. It holds no CMD software, so a drive could not start from it.
    /// </remarks>
    [TestFixture]
    [Category("CBM")]
    public sealed class CmdHdTests
    {
        private const int System = 128; // the system area is not at the start of the disk
        private const int NativeStart = System + 0x90;
        private const int NativeTracks = 9; // more than 7, so two BAM sectors are used
        private const int EmptyNative = NativeTracks * 256 - 64;
        private const int D81Start = NativeStart + NativeTracks * 128;
        private const int D64Start = D81Start + 1600;
        private const int D71Start = D64Start + 342;
        private const int OtherStart = D71Start + 683;
        private const int DiskSectors = OtherStart + 256;

        [Test]
        public void Partitions_AreListedAsFolders_TheSystemPartitionIsNot()
        {
            using CmdHdDriver driver = Mount(Disk());
            Assert.That(Names(driver, "/"), Is.EqualTo("NATIVE EMU81 EMU41 EMU71 OTHER NATIVE (6)"));
            DirectoryEntry[] entries = driver.ListDirectory("/");
            Assert.That(entries[0].Metadata.IsDirectory, Is.True);
            Assert.That(entries[0].Metadata.FileType, Is.EqualTo("NATIVE"));
            Assert.That(entries[0].Metadata.Size, Is.EqualTo(NativeTracks * 65536));
            Assert.That(entries[4].Metadata.IsDirectory, Is.False, "a foreign partition");
            Assert.That(entries[5].Metadata.IsDirectory, Is.False, "a native partition never formatted");
            Assert.That(Assert.Throws<IOException>(() => driver.ListDirectory("/OTHER"))!.Message, Does.Contain("FOREIGN"));
            Assert.That(Assert.Throws<IOException>(() => driver.ListDirectory("/NATIVE (6)"))!.Message, Does.Contain("not formatted"));
            Assert.Throws<DirectoryNotFoundException>(() => driver.ListDirectory("/NONE"));
            Assert.That(driver.GetMetadata("/NONE/FILE"), Is.Null);
            Assert.Throws<IOException>(() => driver.WriteFile("/NATIVE", new byte[1]));
            Assert.Throws<FileNotFoundException>(() => driver.WriteFile("/NEW", new byte[1]));
            Assert.Throws<NotSupportedException>(() => driver.CreateDirectory("/NEW"));
        }

        // Only a native partition can hold folders, so the answer depends on the place.
        [Test]
        public void WhatCanBeDone_DependsOnThePartition()
        {
            const DriverCapabilities FolderChanges = DriverCapabilities.CreateDirectory | DriverCapabilities.DeleteDirectory | DriverCapabilities.RenameDirectory;
            const DriverCapabilities FileChanges = DriverCapabilities.Write | DriverCapabilities.Delete | DriverCapabilities.Rename;
            const DriverCapabilities TableChanges = DriverCapabilities.ChangePartitions | DriverCapabilities.Format;
            using CmdHdDriver driver = Mount(Disk());
            Assert.That(driver.Capabilities & DriverCapabilities.AllChanges, Is.EqualTo(FileChanges | FolderChanges | TableChanges));
            Assert.That(driver.CapabilitiesAt("/") & DriverCapabilities.AllChanges, Is.EqualTo(DriverCapabilities.ChangePartitions), "partitions");
            Assert.That(driver.CapabilitiesAt("/OTHER"), Is.EqualTo(DriverCapabilities.None), "cannot be opened");
            string[] floppies = { "/EMU81", "/EMU41", "/EMU71" };
            for (int i = 0; i < floppies.Length; i++)
            {
                Assert.That(driver.CapabilitiesAt(floppies[i]) & DriverCapabilities.AllChanges, Is.EqualTo(FileChanges | DriverCapabilities.Format), floppies[i]);
                Assert.Throws<NotSupportedException>(() => driver.CreateDirectory(floppies[i] + "/SUB"));
            }

            driver.CreateDirectory("/NATIVE/SUB");
            Assert.That(driver.CapabilitiesAt("/NATIVE/SUB"), Is.EqualTo(driver.Capabilities & ~TableChanges));
        }

        [Test]
        public void EveryPartition_KeepsItsOwnFiles_AndTheRestOfTheDiskIsUnchanged(
            [Values("NATIVE", "EMU81", "EMU41", "EMU71")] string partition)
        {
            MemoryStream stream = Disk();
            byte[] before = stream.ToArray();
            CmdHdDriver driver = Mount(stream);
            for (int i = 0; i < 20; i++)
            {
                driver.WriteFile("/" + partition + "/F" + i, Content(i, 700 * i));
            }

            driver.RenameFile("/" + partition + "/F3", "/" + partition + "/THIRD");
            driver.DeleteFile("/" + partition + "/F4");
            driver.Dispose();

            byte[] after = stream.ToArray();
            using CmdHdDriver again = Mount(ToStream(after));
            Assert.That(again.ListDirectory("/" + partition), Has.Length.EqualTo(19));
            Assert.That(again.ReadFile("/" + partition + "/F19"), Is.EqualTo(Content(19, 700 * 19)));
            Assert.That(again.ReadFile("/" + partition + "/THIRD"), Is.EqualTo(Content(3, 2100)));
            Assert.That(again.GetMetadata("/" + partition + "/F19")!.Path, Is.EqualTo("/" + partition + "/F19"));

            (int start, int count) = partition switch
            {
                "NATIVE" => (NativeStart, NativeTracks * 128),
                "EMU81" => (D81Start, 1600),
                "EMU41" => (D64Start, 342),
                _ => (D71Start, 683),
            };
            Assert.That(after.AsSpan(0, start * 512).SequenceEqual(before.AsSpan(0, start * 512)), Is.True, "before the partition");
            Assert.That(after.AsSpan((start + count) * 512).SequenceEqual(before.AsSpan((start + count) * 512)), Is.True, "after the partition");
        }

        // The bytes a real disk has, as dumped in D2M-DNP.TXT, and the bit order of figure C16.
        [Test]
        public void ANewFolder_HasTheBytesOfARealOne()
        {
            MemoryStream stream = Disk();
            using CmdHdDriver driver = Mount(stream);
            driver.CreateDirectory("/NATIVE/ECHO HAWK");
            byte[] disk = stream.ToArray();

            byte[] header = Native(disk, 1, 64);
            byte[] start = { 1, 0x41, 0x48, 0, 0x45, 0x43, 0x48, 0x4F, 0x20, 0x48, 0x41, 0x57, 0x4B, 0xA0, 0xA0, 0xA0, 0xA0, 0xA0, 0xA0, 0xA0, 0xA0, 0xA0, (byte)'H', (byte)'D', 0xA0, 0x31, 0x48, 0xA0, 0xA0, 0, 0, 0, 1, 0x40, 1, 1, 1, 0x22, 2 };
            Assert.That(header.AsSpan(0, start.Length).ToArray(), Is.EqualTo(start));
            Assert.That(header.AsSpan(start.Length).IndexOfAnyExcept((byte)0), Is.EqualTo(-1));
            Assert.That(Native(disk, 1, 65).AsSpan(0, 2).ToArray(), Is.EqualTo(new byte[] { 0, 0xFF }));

            byte[] entry = Native(disk, 1, 34);
            Assert.That(entry.AsSpan(2, 3).ToArray(), Is.EqualTo(new byte[] { 0x86, 1, 0x40 }));
            Assert.That(entry[30], Is.EqualTo(2));
            Assert.That(Native(disk, 1, 2)[40], Is.EqualTo(0x3F), "sectors 64 and 65 are the two highest bits");
        }

        [Test]
        public void Folders_InFolders_GrowAndAreDeletedWithoutLosingABlock()
        {
            MemoryStream stream = Disk();
            CmdHdDriver driver = Mount(stream);
            driver.CreateDirectory("/NATIVE/SUB");
            driver.CreateDirectory("/native/sub/deep/");
            for (int i = 0; i < 20; i++)
            {
                driver.WriteFile("/NATIVE/SUB/DEEP/F" + i, Content(i, 300));
            }

            driver.WriteFile("/NATIVE/SAME", Content(1, 10));
            driver.WriteFile("/NATIVE/SUB/SAME", Content(2, 10));
            Assert.Throws<DirectoryNotFoundException>(() => driver.WriteFile("/NATIVE/NONE/FILE", new byte[1]));
            Assert.Throws<IOException>(() => driver.WriteFile("/NATIVE/SUB", new byte[1]));
            Assert.Throws<IOException>(() => driver.CreateDirectory("/NATIVE/SAME"));
            Assert.Throws<IOException>(() => driver.RenameFile("/NATIVE/SAME", "/NATIVE/SUB/OTHER"));
            Assert.Throws<IOException>(() => driver.RenameFile("/NATIVE/SAME", "/EMU81/SAME"));
            Assert.Throws<IOException>(() => driver.DeleteFile("/NATIVE/SUB"));
            Assert.Throws<IOException>(() => driver.DeleteDirectory("/NATIVE/SUB"));
            driver.Dispose();

            using CmdHdDriver again = Mount(stream = ToStream(stream.ToArray()));
            Assert.That(Names(again, "/NATIVE"), Is.EqualTo("SUB SAME"));
            Assert.That(Names(again, "/NATIVE/SUB"), Is.EqualTo("DEEP SAME"));
            Assert.That(again.ListDirectory("/NATIVE/SUB/DEEP"), Has.Length.EqualTo(20));
            Assert.That(again.ReadFile("/NATIVE/SUB/DEEP/F19"), Is.EqualTo(Content(19, 300)));
            Assert.That(again.ReadFile("/NATIVE/SUB/SAME"), Is.EqualTo(Content(2, 10)));
            FileMetadata deep = again.GetMetadata("/NATIVE/SUB/DEEP")!;
            Assert.That(deep.IsDirectory, Is.True);
            Assert.That(deep.Path, Is.EqualTo("/NATIVE/SUB/DEEP"));
            Assert.That(deep.GetProperty<ushort>("Blocks"), Is.EqualTo(4), "header and three directory blocks");

            again.RenameFile("/NATIVE/SUB", "/NATIVE/NEWNAME");
            Assert.That(again.ReadFile("/NATIVE/NEWNAME/DEEP/F19"), Is.EqualTo(Content(19, 300)));
            for (int i = 0; i < 20; i++)
            {
                again.DeleteFile("/NATIVE/NEWNAME/DEEP/F" + i);
            }

            again.DeleteDirectory("/NATIVE/NEWNAME/DEEP");
            again.DeleteFile("/NATIVE/NEWNAME/SAME");
            again.DeleteDirectory("/NATIVE/NEWNAME");
            again.DeleteFile("/NATIVE/SAME");
            Assert.That(again.ListDirectory("/NATIVE"), Is.Empty);
            Assert.That(FreeBits(stream.ToArray()), Is.EqualTo(EmptyNative));
        }

        [Test]
        public void AFullPartition_RefusesTheNextFile_AndKeepsWhatItHas()
        {
            MemoryStream stream = Disk();
            using CmdHdDriver driver = Mount(stream);
            byte[] all = Content(5, EmptyNative * DataPerBlock);
            driver.WriteFile("/NATIVE/ALL", all);
            Assert.That(FreeBits(stream.ToArray()), Is.Zero);
            Assert.Throws<IOException>(() => driver.WriteFile("/NATIVE/MORE", new byte[1]));
            Assert.Throws<IOException>(() => driver.CreateDirectory("/NATIVE/SUB"));
            Assert.Throws<IOException>(() => driver.WriteFile("/NATIVE/ALL", new byte[all.Length + 1]));
            Assert.That(driver.ReadFile("/NATIVE/ALL"), Is.EqualTo(all));
            Assert.That(Names(driver, "/NATIVE"), Is.EqualTo("ALL"));
            driver.DeleteFile("/NATIVE/ALL");
            Assert.That(FreeBits(stream.ToArray()), Is.EqualTo(EmptyNative));
        }

        // 255 tracks, the most there can be: all 32 BAM sectors, and a chain to the very last block.
        [Test]
        public void TheLargestPartition_IsUsedToItsLastBlock()
        {
            const int Tracks = 255;
            byte[] disk = new byte[(NativeStart + Tracks * 128) * 512];
            Disk().ToArray().AsSpan(0, NativeStart * 512).CopyTo(disk);
            int table = System * 512 + 0x10000;
            disk.AsSpan(table + 32, 7 * 32).Clear();
            Entry(disk, table, 1, 1, "NATIVE", NativeStart, Tracks * 128);
            FormatNative(disk, NativeStart * 512, Tracks);
            byte[] all = Content(9, (Tracks * 256 - 64) * DataPerBlock);
            MemoryStream stream = ToStream(disk);
            CmdHdDriver driver = Mount(stream);
            driver.WriteFile("/NATIVE/ALL", all);
            Assert.Throws<IOException>(() => driver.WriteFile("/NATIVE/MORE", new byte[1]));
            driver.Dispose();

            using CmdHdDriver again = Mount(ToStream(stream.ToArray()));
            Assert.That(again.ReadFile("/NATIVE/ALL").AsSpan().SequenceEqual(all), Is.True);
            Assert.That(Native(stream.ToArray(), 255, 255)[0], Is.Zero, "the last block of the file");
            Assert.That(Native(stream.ToArray(), 255, 255)[1], Is.EqualTo(0xFF));
        }

        [Test]
        public void TypeRecordLengthAndDate_AreKept()
        {
            using CmdHdDriver driver = Mount(Disk());
            DateTime before = DateTime.Now.AddMinutes(-1);
            byte[] data = Content(3, 40000); // two side sectors
            driver.WriteFileWithProperties("/NATIVE/DATA", data, new Dictionary<string, object>
            {
                { CommodoreDiskDriver.FileTypeKey, "REL" }, { CommodoreDiskDriver.RecordLengthKey, 100 }, { CommodoreDiskDriver.LockedKey, true },
            });
            IDictionary<string, object> read = driver.GetFileProperties("/NATIVE/DATA")!;
            Assert.That(read[CommodoreDiskDriver.FileTypeKey], Is.EqualTo("REL"));
            Assert.That(read[CommodoreDiskDriver.RecordLengthKey], Is.EqualTo(100));
            Assert.That(read[CommodoreDiskDriver.LockedKey], Is.True);
            Assert.That(driver.ReadFile("/NATIVE/DATA"), Is.EqualTo(data));
            FileMetadata metadata = driver.GetMetadata("/NATIVE/DATA")!;
            Assert.That(metadata.ModifiedTime, Is.InRange(before, DateTime.Now));
            Assert.That(metadata.GetProperty<ushort>("Blocks"), Is.EqualTo(158 + 2 + 1), "data, side sectors, super side sector");

            driver.WriteFile("/EMU41/DATED", new byte[1]);
            Assert.That(driver.GetMetadata("/EMU41/DATED")!.ModifiedTime, Is.InRange(before, DateTime.Now));
            driver.SetFileProperties("/EMU41/DATED", new Dictionary<string, object> { { CommodoreDiskDriver.FileTypeKey, "SEQ" } });
            Assert.That(driver.GetMetadata("/EMU41/DATED")!.FileType, Is.EqualTo("SEQ"));
        }

        [Test]
        public void AReadOnlyDisk_IsNotChanged()
        {
            MemoryStream stream = Disk();
            byte[] before = stream.ToArray();
            using CmdHdDriver driver = new CmdHdDriver();
            driver.Mount(stream, readOnly: true);
            Assert.That(driver.CanWrite, Is.False);
            Assert.Throws<IOException>(() => driver.WriteFile("/NATIVE/A", new byte[1]));
            Assert.Throws<IOException>(() => driver.CreateDirectory("/NATIVE/A"));
            Assert.That(stream.ToArray().AsSpan().SequenceEqual(before), Is.True);
        }

        [Test]
        public void Detection_GoesByTheSignature()
        {
            DriverFactory factory = new DriverFactory();
            factory.Register(new CommodoreDiskDriverProvider());
            factory.Register(new CmdHdDriverProvider());
            Assert.That(factory.Detect(Disk()), Is.InstanceOf<CmdHdDriver>());
            byte[] other = Disk().ToArray();
            other[System * 512 + 0x5F0]++;
            Assert.That(factory.Detect(ToStream(other)), Is.Null);
            Assert.Throws<InvalidDataException>(() => new CmdHdDriver().Mount(ToStream(other), true));
        }

        [Test]
        public void ADamagedTable_IsAnError()
        {
            byte[] disk = Disk().ToArray();
            disk[(System + 0x80) * 512 + 1] = 200; // the link to the second block
            Assert.Throws<InvalidDataException>(() => new CmdHdDriver().Mount(ToStream(disk), true));
        }

        /// <summary>
        /// Both ways against a second program: c1541 formats the native partition, makes folders and files, and reads
        /// what RetroIO wrote.
        /// </summary>
        [Test]
        public void C1541_ReadsAndWritesTheSameDisk()
        {
            string? c1541 = Environment.GetEnvironmentVariable("C1541");
            if (string.IsNullOrEmpty(c1541) || !File.Exists(c1541))
            {
                Assert.Ignore("Set C1541 to the VICE c1541 program to run this test");
                return;
            }

            string folder = Directory.CreateTempSubdirectory("retroio_dhd_").FullName;
            try
            {
                string image = Path.Combine(folder, "disk.dhd");
                byte[] one = Content(1, 70000); // over the end of track 1
                File.WriteAllBytes(Path.Combine(folder, "one"), one);
                File.WriteAllBytes(Path.Combine(folder, "two"), Content(2, 600));
                byte[] disk = Disk().ToArray();
                disk.AsSpan(NativeStart * 512, NativeTracks * 65536).Clear();
                File.WriteAllBytes(image, disk);
                string made = Run(c1541, folder, "attach disk.dhd", "@ \"cp1\"", "@ \"n:fresh,hd\"", "write one one", "@ \"md:sub\"", "@ \"cd:sub\"", "write two two");
                Assert.That(made, Does.Not.Contain("ERR = 7"), "c1541 made the disk without an error");

                using (CmdHdDriver driver = new CmdHdDriver())
                {
                    driver.Mount(new FileStream(image, FileMode.Open, FileAccess.ReadWrite), readOnly: false);
                    Assert.That(Names(driver, "/NATIVE"), Is.EqualTo("ONE SUB"));
                    Assert.That(driver.ReadFile("/NATIVE/ONE"), Is.EqualTo(one));
                    Assert.That(driver.ReadFile("/NATIVE/SUB/TWO"), Is.EqualTo(Content(2, 600)));
                    for (int i = 0; i < 12; i++)
                    {
                        driver.WriteFile("/NATIVE/SUB/F" + i, Content(i, 1000));
                    }

                    driver.CreateDirectory("/NATIVE/MINE");
                    driver.WriteFile("/NATIVE/MINE/LAST", one);
                    driver.WriteFile("/EMU41/FORTYONE", Content(7, 5000));
                }

                int free = FreeBits(File.ReadAllBytes(image));
                string text = Run(c1541, folder, "attach disk.dhd", "@ \"cp1\"", "list", "@ \"cd:mine\"", "read last last.out",
                    "@ \"cd//\"", "@ \"cd:sub\"", "list", "read f11 f11.out", "@ \"cp3\"", "read fortyone 41.out");
                Assert.That(text, Does.Contain(free + " blocks free"));
                Assert.That(text, Does.Contain("\"mine\"").And.Contain("\"f11\""));
                Assert.That(File.ReadAllBytes(Path.Combine(folder, "last.out")), Is.EqualTo(one));
                Assert.That(File.ReadAllBytes(Path.Combine(folder, "f11.out")), Is.EqualTo(Content(11, 1000)));
                Assert.That(File.ReadAllBytes(Path.Combine(folder, "41.out")), Is.EqualTo(Content(7, 5000)));
            }
            finally
            {
                Directory.Delete(folder, recursive: true);
            }
        }

        /// <summary>
        /// Disks written by HD-TOOLS and HD DOS 1.92 themselves. They hold CMD software, so they are not in the
        /// repository; the variable names the folder. They are only read.
        /// </summary>
        [Test]
        public void DisksMadeByHdDos_AreRead()
        {
            string? folder = Environment.GetEnvironmentVariable("CMDHD_IMAGES");
            string path = Path.Combine(folder ?? string.Empty, "saved-hd20.dhd");
            if (!File.Exists(path))
            {
                Assert.Ignore("Set CMDHD_IMAGES to the folder with saved-hd20.dhd to run this test");
            }

            using CmdHdDriver driver = new CmdHdDriver();
            driver.Mount(new FileStream(path, FileMode.Open, FileAccess.Read), readOnly: true);
            Assert.That(Names(driver, "/"), Is.EqualTo("NATIVE1 EMU1581"));
            Assert.That(Names(driver, "/NATIVE1"), Is.EqualTo("HELLO"));
            Assert.That(Names(driver, "/EMU1581"), Is.EqualTo("HELLO81"));
            Assert.That(driver.ReadFile("/NATIVE1/HELLO"), Is.EqualTo(driver.ReadFile("/EMU1581/HELLO81")).And.Length.EqualTo(47));
            Assert.That(driver.GetMetadata("/NATIVE1/HELLO")!.ModifiedTime, Is.EqualTo(new DateTime(1993, 3, 1, 8, 16, 0)));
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

        internal static CmdHdDriver Mount(MemoryStream stream)
        {
            CmdHdDriver driver = new CmdHdDriver();
            driver.Mount(stream, readOnly: false);
            return driver;
        }

        internal static string Names(CmdHdDriver driver, string path)
        {
            DirectoryEntry[] entries = driver.ListDirectory(path);
            string[] names = new string[entries.Length];
            for (int i = 0; i < entries.Length; i++)
            {
                names[i] = entries[i].Name;
            }

            return string.Join(" ", names);
        }

        // One block of the first native partition.
        private static byte[] Native(byte[] disk, int track, int sector)
        {
            return disk.AsSpan(NativeStart * 512 + ((track - 1) * 256 + sector) * BlockSize, BlockSize).ToArray();
        }

        // Free sectors of the first native partition, without the 64 kept for its BAM and root folder.
        private static int FreeBits(byte[] disk)
        {
            int free = 0;
            for (int i = 8; i < NativeTracks * 32; i++)
            {
                free += global::System.Numerics.BitOperations.PopCount((uint)disk[NativeStart * 512 + 0x220 + i]);
            }

            return free;
        }

        internal static MemoryStream Disk()
        {
            byte[] disk = new byte[DiskSectors * 512];
            int system = System * 512;
            byte[] signature = { 0x43, 0x4D, 0x44, 0x20, 0x48, 0x44, 0x20, 0x20, 0x8D, 0x03, 0x88, 0x8E, 0x02, 0x88, 0xEA, 0x60 };
            signature.CopyTo(disk, system + 0x5F0);
            byte[] settings = { 12, 1, 1, 12, 0x80 }; // device 12, partition 1 selected at power-on
            settings.CopyTo(disk, system + 0x5E1);
            disk[system + 0x5E6] = 1; // the table is 256 blocks of 256 bytes into the system area

            int table = system + 0x10000;
            for (int i = 0; i < 32; i++)
            {
                disk[table + i * 256] = (byte)(i < 31 ? 1 : 0);
                disk[table + i * 256 + 1] = (byte)(i < 31 ? i + 1 : 0xFF);
            }

            Entry(disk, table, 0, 0xFF, "SYSTEM", System, 0x90);
            Entry(disk, table, 1, 1, "NATIVE", NativeStart, NativeTracks * 128);
            Entry(disk, table, 2, 4, "EMU81", D81Start, 1600);
            Entry(disk, table, 3, 2, "EMU41", D64Start, 342);
            Entry(disk, table, 4, 3, "EMU71", D71Start, 683);
            Entry(disk, table, 5, 7, "OTHER", OtherStart, 128);
            Entry(disk, table, 6, 1, "NATIVE", OtherStart + 128, 128);

            FormatNative(disk, NativeStart * 512, NativeTracks);
            CbmImageFactory.CreateBlank(CbmDiskType.D81, "EMU81", "HD").CopyTo(disk, D81Start * 512);
            CbmImageFactory.CreateBlank(CbmDiskType.D64, "EMU41", "HD").CopyTo(disk, D64Start * 512);
            CbmImageFactory.CreateBlank(CbmDiskType.D71, "EMU71", "HD").CopyTo(disk, D71Start * 512);
            return ToStream(disk);
        }

        private static void Entry(byte[] disk, int table, int number, byte type, string name, int start, int size)
        {
            int at = table + number * 32;
            disk[at + 2] = type;
            Name(disk, at + 5, name);
            disk[at + 22] = (byte)(start >> 8);
            disk[at + 23] = (byte)start;
            disk[at + 30] = (byte)(size >> 8);
            disk[at + 31] = (byte)size;
        }

        // As HD-TOOLS left NATIVE1 on a real disk, with more tracks.
        private static void FormatNative(byte[] disk, int at, int tracks)
        {
            byte[] header = { 1, 0x22, 0x48, 0 };
            header.CopyTo(disk, at + 256);
            Name(disk, at + 256 + 4, "NATIVE");
            byte[] tail = { 0xA0, 0xA0, (byte)'H', (byte)'D', 0xA0, (byte)'1', 0x48, 0xA0, 0xA0, 0, 0, 0, 1, 1 };
            tail.CopyTo(disk, at + 256 + 20);
            byte[] bam = { 0, 0, 0x48, 0xB7, (byte)'H', (byte)'D', 0xC0, 0, (byte)tracks };
            bam.CopyTo(disk, at + 512);
            disk.AsSpan(at + 512 + 32, tracks * 32).Fill(0xFF);
            disk.AsSpan(at + 512 + 32, 4).Clear();
            disk[at + 512 + 36] = 0x1F; // sectors 32, 33 and 34
            disk[at + 34 * 256 + 1] = 0xFF;
        }

        private static void Name(byte[] disk, int at, string name)
        {
            disk.AsSpan(at, 16).Fill(0xA0);
            Encoding.ASCII.GetBytes(name).CopyTo(disk, at);
        }
    }
}
