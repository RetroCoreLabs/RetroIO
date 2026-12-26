//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using NUnit.Framework;
using RetroIO.Storage.Core;
using RetroIO.Storage.Local.Amiga.Partitions;
using RetroIO.Storage.Local.BlockDevices;
using RetroIO.Storage.Local.Drivers;
using RetroIO.Storage.Local.FileSystems;

namespace RetroIO.Storage.Local.Tests
{
    /// <summary>
    /// Amiga hard disk images: with a partition table made here by hand or by rdbtool (next to the program in the
    /// environment variable XDFTOOL), and of one partition.
    /// </summary>
    [TestFixture]
    [Category("Amiga")]
    public sealed class AmigaHardDiskTests
    {
        private const int CylinderBlocks = 32;

        // The block worked out in the Amiga Internals documents: rigid-disk-block.md, "A worked example".
        [Test]
        public void RigidDiskBlock_OfTheDocuments_IsRecognised()
        {
            byte[] block = RigidDisk(1024, 16, 63, 2, 1);
            SetLong(block, 12, 7);
            SetLong(block, 20, 0x17);
            block.AsSpan(40, 24).Fill(0xFF);
            SetLong(block, 76, 1);
            SetLong(block, 80, 1024);
            SetLong(block, 96, 1024);
            SetLong(block, 100, 1024);
            SetLong(block, 104, 3);
            SetLong(block, 8, 0xADBB8A3B);
            Assert.That(AmigaPartitionTable.IsRigidDiskBlock(block), Is.True);
            block[200] ^= 1;
            Assert.That(AmigaPartitionTable.IsRigidDiskBlock(block), Is.False);
        }

        [Test]
        public void Partitions_AreFolders_AndTheTableIsNotTouched()
        {
            byte[] disk = Disk();
            MemoryStream stream = ToStream(disk);
            AmigaHardDiskDriver driver = Mount(stream);
            DirectoryEntry[] entries = driver.ListDirectory("/");
            Assert.That(entries, Has.Length.EqualTo(4));
            Assert.That(entries[0].Name, Is.EqualTo("DH0"));
            Assert.That(entries[0].Metadata.IsDirectory, Is.True);
            Assert.That(entries[0].Metadata.FileType, Is.EqualTo("DOS\\3"));
            Assert.That(entries[1].Metadata.FileType, Is.EqualTo("DOS\\1"));
            Assert.That(entries[2].Metadata.IsDirectory, Is.False, "another file system");
            Assert.That(entries[2].Metadata.FileType, Is.EqualTo("PFS\\3"));
            Assert.That(entries[3].Name, Is.EqualTo("DH0 (4)"), "the same name again, and not formatted");
            Assert.That(entries[3].Metadata.IsDirectory, Is.False);

            driver.CreateDirectory("/DH0/S");
            driver.WriteFile("/DH0/S/Startup-Sequence", Content(1, 3000));
            driver.WriteFile("/work/big", Content(2, 700000));
            driver.RenameFile("/WORK/big", "/WORK/large");
            Assert.That(driver.ListDirectory("/DH0/S")[0].Metadata.Path, Is.EqualTo("/DH0/S/Startup-Sequence"));
            Assert.That(driver.GetMetadata("/WORK/large")!.Path, Is.EqualTo("/WORK/large"));
            Assert.Throws<IOException>(() => driver.RenameFile("/WORK/large", "/DH0/large"));
            Assert.Throws<IOException>(() => driver.ReadFile("/PFS/x"));
            Assert.Throws<IOException>(() => driver.DeleteFile("/WORK"));
            Assert.Throws<NotSupportedException>(() => driver.CreateDirectory("/NEW"));
            Assert.Throws<FileNotFoundException>(() => driver.WriteFile("/NONE/x", new byte[1]));
            Assert.That(driver.GetMetadata("/NONE/x"), Is.Null);
            Assert.That(driver.TryGetSpace(out _, out _), Is.False);
            driver.Dispose();

            byte[] after = stream.ToArray();
            Assert.That(after.AsSpan(0, 2 * CylinderBlocks * 512).SequenceEqual(disk.AsSpan(0, 2 * CylinderBlocks * 512)), Is.True, "the table");
            Assert.That(after.AsSpan(4600 * 512).SequenceEqual(disk.AsSpan(4600 * 512)), Is.True, "the partitions that were not used");
            using AmigaHardDiskDriver again = Mount(ToStream(after));
            Assert.That(again.ReadFile("/DH0/S/Startup-Sequence"), Is.EqualTo(Content(1, 3000)));
            Assert.That(again.ReadFile("/WORK/large"), Is.EqualTo(Content(2, 700000)));
        }

        [Test]
        public void DamagedTables_AreReported()
        {
            byte[] circle = Disk();
            SetLong(circle, 2 * 512 + 16, 1);
            FixSum(circle, 2);
            Assert.Throws<InvalidDataException>(() => Mount(ToStream(circle)));

            byte[] broken = Disk();
            broken[2 * 512 + 40] ^= 1;
            Assert.Throws<InvalidDataException>(() => Mount(ToStream(broken)));

            byte[] impossible = Disk();
            SetLong(impossible, 512 + 128 + 40, 0); // last cylinder before the first
            FixSum(impossible, 1);
            Assert.Throws<InvalidDataException>(() => Mount(ToStream(impossible)));

            byte[] shortFile = Disk().AsSpan(0, 3000 * 512).ToArray();
            using AmigaHardDiskDriver driver = Mount(ToStream(shortFile));
            Assert.That(driver.ListDirectory("/")[0].Metadata.IsDirectory, Is.True);
            Assert.That(driver.ListDirectory("/")[1].Metadata.IsDirectory, Is.False, "it goes on past the end of the file");
        }

        // An image of one partition has its files on the first level. The sizes that are not whole cylinders move the root
        // block, and must still be found.
        [Test]
        public void OnePartition_HasItsFilesOnTheFirstLevel()
        {
            int[] tail = { 0, 7 * 512, 100 };
            for (int i = 0; i < tail.Length; i++)
            {
                byte[] disk = new byte[8 * 1024 * 1024 + tail[i]];
                Format(disk, 0, 512, 16384, 1);
                MemoryStream stream = ToStream(disk);
                using AmigaHardDiskDriver driver = Mount(stream);
                Assert.That(driver.VolumeLabel, Is.EqualTo("Test"));
                Assert.That(driver.TryGetSpace(out long free, out _), Is.True);
                Assert.That(free, Is.EqualTo((16382 - 6) * 512), "all but the root block and 5 bitmap blocks");
                driver.WriteFile("/file", Content(1, 100000));
                Assert.That(driver.ListDirectory("/")[0].Metadata.Path, Is.EqualTo("/file"));
                Assert.That(driver.GetMetadata("/")!.IsDirectory, Is.True);
                Assert.That(driver.ReadFile("/file"), Is.EqualTo(Content(1, 100000)));
            }
        }

        // More than 25 bitmap blocks need a list of their own, and more than 152 a second one. The files go to both ends
        // of the disk, and the bitmap must stay what the files say.
        [Test]
        public void LargeDisk_WithALongBitmapList([Values(100, 500)] int megabytes)
        {
            byte[] disk = ToArray(new AmigaHardDiskDriverProvider(), "amiga-hd-" + megabytes + "m");
            using MemoryStream stream = new MemoryStream(disk);
            using AmigaHardDiskDriver driver = Mount(stream);
            driver.TryGetSpace(out long before, out long total);
            int pages = (int)((total / 512 + 4063) / 4064);
            int lists = (pages - 25 + 126) / 127;
            Assert.That(before, Is.EqualTo(total - (1 + pages + lists) * 512L));
            byte[] data = Content(1, 5000000);
            for (int i = 0; i < 3; i++)
            {
                driver.WriteFile("/f" + i, data);
            }

            driver.TryGetSpace(out long used, out _);
            int root = (disk.Length / 512 + 1) / 2;
            SetLong(disk, root * 512 + 312, 0); // from here the free blocks are counted from the files
            FixSum(disk, root, 128, 20);
            using AmigaHardDiskDriver counted = Mount(new MemoryStream(disk));
            counted.TryGetSpace(out long fromFiles, out _);
            Assert.That(used, Is.EqualTo(fromFiles));
            Assert.That(counted.ReadFile("/f2").AsSpan().SequenceEqual(data), Is.True);
            for (int i = 0; i < 3; i++)
            {
                counted.DeleteFile("/f" + i);
            }

            counted.TryGetSpace(out long after, out _);
            Assert.That(after, Is.EqualTo(before));
        }

        // Past 4 GB a byte offset no longer fits in 32 bits. The file is sparse: only what is written takes room.
        [Test]
        public void PartitionPastFourGigabytes_IsReadAndWritten()
        {
            string path = Path.Combine(Path.GetTempPath(), "retroio-hdf-" + Guid.NewGuid().ToString("N") + ".hdf");
            try
            {
                const int Cylinders = 5000;
                const int Blocks = 16 * 63;
                using (FileStream file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite))
                {
                    file.SetLength((long)Cylinders * Blocks * 512);
                    file.Write(RigidDisk(Cylinders, 16, 63, 2, 1));
                    file.Write(Partition("FAR", 0xFFFFFFFF, 16, 63, 4900, Cylinders - 1, 0x444F5301, 1));
                    using StreamBlockDevice device = new StreamBlockDevice(file, 4900L * Blocks * 512, 512, 100 * Blocks, false);
                    new AmigaDosFileSystem().Format(device, 1, "Far", new DateTime(1994, 6, 6));
                    file.Flush();
                }

                using (AmigaHardDiskDriver driver = Mount(new FileStream(path, FileMode.Open, FileAccess.ReadWrite)))
                {
                    driver.WriteFile("/FAR/x", Content(1, 100000));
                }

                using (AmigaHardDiskDriver driver = Mount(new FileStream(path, FileMode.Open, FileAccess.ReadWrite)))
                {
                    Assert.That(driver.ReadFile("/FAR/x"), Is.EqualTo(Content(1, 100000)));
                }
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Test]
        public void Detection_TellsHardDisksFromFloppies()
        {
            DriverFactory factory = new DriverFactory();
            factory.Register(new CommodoreDiskDriverProvider());
            factory.Register(new CmdHdDriverProvider());
            factory.Register(new PcFloppyDriverProvider());
            factory.Register(new AmigaFloppyDriverProvider());
            factory.Register(new AmigaHardDiskDriverProvider());
            Assert.That(factory.Detect(ToStream(Disk())), Is.InstanceOf<AmigaHardDiskDriver>());
            byte[] one = new byte[8 * 1024 * 1024];
            Format(one, 0, 512, 16384, 1);
            Assert.That(factory.Detect(ToStream(one)), Is.InstanceOf<AmigaHardDiskDriver>());
            byte[] floppy = new AmigaFloppyDriverProvider().CreateBlank("amiga-880k", new Dictionary<string, string>());
            Assert.That(factory.Detect(ToStream(floppy)), Is.InstanceOf<AmigaFloppyDriver>());
            Assert.Throws<InvalidDataException>(() => Mount(ToStream(new byte[8 * 1024 * 1024])));
        }

        // A disk with a table made by rdbtool, formatted and filled by xdftool, changed here, and read again by xdftool.
        // The third partition has file system blocks of 1,024 bytes.
        [Test]
        public void Rdbtool_AndXdftool_UseTheSameDisk()
        {
            string tool = Environment.GetEnvironmentVariable("XDFTOOL") ?? string.Empty;
            if (tool.Length == 0)
            {
                Assert.Ignore("XDFTOOL is not set");
            }

            string folder = Path.Combine(Path.GetTempPath(), "retroio-hdf-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                byte[] data = Content(1, 200000);
                File.WriteAllBytes(Path.Combine(folder, "data"), data);
                string rdbtool = Path.Combine(Path.GetDirectoryName(tool)!, "rdbtool");
                Run(rdbtool, folder, "disk.hdf", "create", "size=20Mi", "+", "init",
                    "+", "add", "name=DH0", "start=32", "end=399", "dostype=ffs+intl", "bootable=True", "pri=5",
                    "+", "add", "name=WORK", "start=400", "end=799", "dostype=ofs",
                    "+", "add", "name=BIG", "start=800", "end=1279", "dostype=ffs", "bs=1024");
                string[] parts = { "DH0", "WORK", "BIG" };
                string[] types = { "ffs+intl", "ofs", "ffs" };
                for (int i = 0; i < parts.Length; i++)
                {
                    Run(tool, folder, "disk.hdf", "open", "part=" + parts[i], "+", "format", "Vol" + i, types[i], "+", "write", "data", "theirs");
                }

                string image = Path.Combine(folder, "disk.hdf");
                using (FileStream file = new FileStream(image, FileMode.Open, FileAccess.Read))
                {
                    IReadOnlyList<AmigaPartition> table = AmigaPartitionTable.Read(file)!.Partitions;
                    Assert.That(table[0].IsBootable, Is.True);
                    Assert.That(table[0].BootPriority, Is.EqualTo(5));
                    Assert.That(table[2].BlockSize, Is.EqualTo(1024));
                }

                using (AmigaHardDiskDriver driver = Mount(new FileStream(image, FileMode.Open, FileAccess.ReadWrite)))
                {
                    for (int i = 0; i < parts.Length; i++)
                    {
                        string root = "/" + parts[i];
                        Assert.That(driver.ReadFile(root + "/theirs"), Is.EqualTo(data), parts[i]);
                        driver.CreateDirectory(root + "/sub");
                        driver.WriteFile(root + "/sub/ours", data);
                        driver.DeleteFile(root + "/theirs");
                    }
                }

                for (int i = 0; i < parts.Length; i++)
                {
                    string text = Run(tool, folder, "disk.hdf", "open", "part=" + parts[i], "+", "read", "sub/ours", "back" + i, "+", "list");
                    Assert.That(File.ReadAllBytes(Path.Combine(folder, "back" + i)), Is.EqualTo(data), text);
                    Assert.That(text, Does.Not.Contain("theirs"));
                }

                // One partition alone, made on each side.
                Run(tool, folder, "one.hdf", "create", "size=30Mi", "+", "format", "Single", "ffs", "+", "write", "data", "theirs");
                using (AmigaHardDiskDriver driver = Mount(new FileStream(Path.Combine(folder, "one.hdf"), FileMode.Open, FileAccess.ReadWrite)))
                {
                    Assert.That(driver.ReadFile("/theirs"), Is.EqualTo(data));
                }

                using (FileStream file = new FileStream(Path.Combine(folder, "blank.hdf"), FileMode.CreateNew))
                {
                    new AmigaHardDiskDriverProvider().CreateBlank("amiga-hd-100m", new Dictionary<string, string>(), file);
                }

                Run(tool, folder, "blank.hdf", "write", "data", "theirs");
                string scan = Run(Path.Combine(Path.GetDirectoryName(tool)!, "xdfscan"), folder, "-v", "one.hdf", "blank.hdf");
                TestContext.Out.WriteLine(scan);
                Assert.That(scan.ToUpperInvariant(), Does.Not.Contain("ERROR").And.Not.Contain("WARN").And.Not.Contain("NOK"));
                using (AmigaHardDiskDriver driver = Mount(new FileStream(Path.Combine(folder, "blank.hdf"), FileMode.Open, FileAccess.ReadWrite)))
                {
                    Assert.That(driver.ReadFile("/theirs"), Is.EqualTo(data));
                }
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        }

        // A new disk with a table and one partition; both are read, and the partition is written, by the other programs too.
        [Test]
        public void BlankDiskWithATable_IsBootable_AndUsedByRdbtoolAndXdftool()
        {
            AmigaHardDiskDriverProvider provider = new AmigaHardDiskDriverProvider();
            for (int i = 0; i < 2; i++)
            {
                bool bootable = i == 0; // the default
                Dictionary<string, string> options = new Dictionary<string, string> { { "diskName", "Work" }, { "fileSystem", "3" } };
                if (!bootable)
                {
                    options.Add("bootable", "false");
                }

                byte[] disk = provider.CreateBlank("amiga-hd-rdb-20m", options);
                AmigaPartition partition = AmigaPartitionTable.Read(new MemoryStream(disk))!.Partitions[0];
                Assert.That(partition.IsBootable, Is.EqualTo(bootable));
                Assert.That(partition.Name, Is.EqualTo("DH0"));
                Assert.That(partition.TypeName, Is.EqualTo("DOS\\3"));
                Assert.That(partition.Start + partition.Size, Is.EqualTo(disk.Length));
                byte[] before = disk.AsSpan(0, (int)partition.Start).ToArray();
                using MemoryStream stream = ToStream(disk);
                AmigaHardDiskDriver driver = Mount(stream);
                Assert.That(driver.CapabilitiesAt("/") & DriverCapabilities.AllChanges, Is.EqualTo(DriverCapabilities.ChangePartitions), "partitions can be changed, but no files are here");
                Assert.That(driver.CapabilitiesAt("/DH0"), Is.EqualTo(driver.Capabilities & ~DriverCapabilities.ChangePartitions));
                Assert.That(driver.CapabilitiesAt("/DH0/x") & (DriverCapabilities.Format | DriverCapabilities.ChangePartitions), Is.EqualTo(DriverCapabilities.None));
                driver.WriteFile("/DH0/ours", Content(1, 100000));
                driver.Dispose();
                Assert.That(stream.ToArray().AsSpan(0, before.Length).SequenceEqual(before), Is.True);
            }

            string tool = Environment.GetEnvironmentVariable("XDFTOOL") ?? string.Empty;
            if (tool.Length == 0)
            {
                Assert.Ignore("XDFTOOL is not set");
            }

            string folder = Path.Combine(Path.GetTempPath(), "retroio-hdf-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                string image = Path.Combine(folder, "disk.hdf");
                File.WriteAllBytes(Path.Combine(folder, "data"), Content(2, 200000));
                using (FileStream file = new FileStream(image, FileMode.CreateNew))
                {
                    provider.CreateBlank("amiga-hd-rdb-100m", new Dictionary<string, string>(), file);
                }

                string info = Run(Path.Combine(Path.GetDirectoryName(tool)!, "rdbtool"), folder, "disk.hdf", "info");
                TestContext.Out.WriteLine(info);
                Assert.That(info, Does.Contain("DH0").And.Contain("bootable=1").And.Contain("heads=16"));
                Run(tool, folder, "disk.hdf", "open", "part=DH0", "+", "write", "data", "theirs");
                using AmigaHardDiskDriver driver = Mount(new FileStream(image, FileMode.Open, FileAccess.ReadWrite));
                Assert.That(driver.ReadFile("/DH0/theirs"), Is.EqualTo(Content(2, 200000)));
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        }

        [TestCase("amiga-hd-custom", "2", 2L * 1024 * 1024)]
        [TestCase("amiga-hd-custom", "37", 37L * 1024 * 1024)]
        [TestCase("amiga-hd-rdb-custom", "2", 4L * 16 * 63 * 512)]
        [TestCase("amiga-hd-rdb-custom", "37", 75L * 16 * 63 * 512)]
        public void BlankDisk_OfATypedSize_TakesAFile(string layout, string megabytes, long size)
        {
            byte[] disk = new AmigaHardDiskDriverProvider().CreateBlank(layout, new Dictionary<string, string> { { "sizeMegabytes", megabytes } });
            Assert.That(disk, Has.Length.EqualTo(size));
            using AmigaHardDiskDriver driver = Mount(ToStream(disk));
            string file = layout.Contains("rdb", StringComparison.Ordinal) ? "/DH0/ours" : "/ours";
            driver.WriteFile(file, Content(1, 300000));
            Assert.That(driver.ReadFile(file), Is.EqualTo(Content(1, 300000)));
        }

        [Test]
        public void BlankDisk_OfASizeThatIsNotPossible_IsRefused()
        {
            AmigaHardDiskDriverProvider provider = new AmigaHardDiskDriverProvider();
            string[] wrong = { "1", "2049", "-5", "ten", string.Empty };
            for (int i = 0; i < wrong.Length; i++)
            {
                Dictionary<string, string> options = new Dictionary<string, string> { { "sizeMegabytes", wrong[i] } };
                Assert.Throws<ArgumentException>(() => provider.CreateBlank("amiga-hd-custom", options, Stream.Null), wrong[i]);
                Assert.Throws<ArgumentException>(() => provider.CreateBlank("amiga-hd-rdb-custom", options, Stream.Null), wrong[i]);
            }

            // 2 GB is a possible size, but one byte array cannot hold it.
            Assert.Throws<ArgumentException>(() => provider.CreateBlank("amiga-hd-custom", new Dictionary<string, string> { { "sizeMegabytes", "2048" } }));
        }

        // The largest disk, with a file of ours and one of xdftool, looked over by xdfscan.
        [TestCase("amiga-hd-custom", "")]
        [TestCase("amiga-hd-rdb-custom", "/DH0")]
        public void BlankDiskOf2Gigabytes_IsUsedByXdftool(string layout, string root)
        {
            string tool = Environment.GetEnvironmentVariable("XDFTOOL") ?? string.Empty;
            if (tool.Length == 0)
            {
                Assert.Ignore("XDFTOOL is not set");
            }

            string folder = Path.Combine(Path.GetTempPath(), "retroio-hdf-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                string image = Path.Combine(folder, "disk.hdf");
                byte[] data = Content(3, 200000);
                File.WriteAllBytes(Path.Combine(folder, "data"), data);
                using (FileStream file = new FileStream(image, FileMode.CreateNew))
                {
                    new AmigaHardDiskDriverProvider().CreateBlank(layout, new Dictionary<string, string> { { "sizeMegabytes", "2048" } }, file);
                    Assert.That(file.Length, Is.GreaterThan(2047L * 1024 * 1024).And.LessThanOrEqualTo(2048L * 1024 * 1024));
                }

                using (AmigaHardDiskDriver driver = Mount(new FileStream(image, FileMode.Open, FileAccess.ReadWrite)))
                {
                    driver.WriteFile(root + "/ours", data);
                }

                string[] part = root.Length == 0 ? Array.Empty<string>() : new[] { "open", "part=DH0", "+" };
                Run(tool, folder, Join("disk.hdf", part, "write", "data", "theirs"));
                Run(tool, folder, Join("disk.hdf", part, "read", "ours", "back"));
                Assert.That(File.ReadAllBytes(Path.Combine(folder, "back")), Is.EqualTo(data));
                using (AmigaHardDiskDriver driver = Mount(new FileStream(image, FileMode.Open, FileAccess.Read)))
                {
                    Assert.That(driver.ReadFile(root + "/theirs"), Is.EqualTo(data));
                }

                if (root.Length == 0)
                {
                    string scan = Run(Path.Combine(Path.GetDirectoryName(tool)!, "xdfscan"), folder, "-v", "disk.hdf");
                    Assert.That(scan.ToUpperInvariant(), Does.Not.Contain("ERROR").And.Not.Contain("WARN").And.Not.Contain("NOK"));
                }
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        }

        // ===================================================================
        // HELPERS
        // ===================================================================

        // 300 cylinders of 32 blocks: DH0 and WORK formatted, one of another kind, one not formatted.
        internal static byte[] Disk()
        {
            byte[] disk = new byte[300 * CylinderBlocks * 512];
            RigidDisk(300, 1, 32, 2, 1).CopyTo(disk, 0);
            Partition("DH0", 2, 1, 32, 2, 41, 0x444F5303, 1).CopyTo(disk, 1 * 512);
            Partition("WORK", 3, 1, 32, 42, 141, 0x444F5301, 1).CopyTo(disk, 2 * 512);
            Partition("PFS", 4, 1, 32, 142, 199, 0x50465303, 1).CopyTo(disk, 3 * 512);
            Partition("DH0", 0xFFFFFFFF, 1, 32, 200, 299, 0x444F5301, 1).CopyTo(disk, 4 * 512);
            Format(disk, 2 * CylinderBlocks * 512, 512, 40 * CylinderBlocks, 3);
            Format(disk, 42 * CylinderBlocks * 512, 512, 100 * CylinderBlocks, 1);
            return disk;
        }

        internal static string[] Join(string image, string[] middle, params string[] command)
        {
            string[] all = new string[1 + middle.Length + command.Length];
            all[0] = image;
            middle.CopyTo(all, 1);
            command.CopyTo(all, 1 + middle.Length);
            return all;
        }

        internal static byte[] RigidDisk(uint cylinders, uint heads, uint sectors, uint firstCylinder, uint firstPartition)
        {
            byte[] block = new byte[512];
            "RDSK"u8.CopyTo(block);
            SetLong(block, 4, 64);
            SetLong(block, 16, 512);
            SetLong(block, 24, uint.MaxValue);
            SetLong(block, 28, firstPartition);
            SetLong(block, 32, uint.MaxValue);
            SetLong(block, 36, uint.MaxValue);
            SetLong(block, 64, cylinders);
            SetLong(block, 68, sectors);
            SetLong(block, 72, heads);
            SetLong(block, 132, firstCylinder * heads * sectors - 1);
            SetLong(block, 136, firstCylinder);
            SetLong(block, 140, cylinders - 1);
            SetLong(block, 144, heads * sectors);
            SetLong(block, 152, 1);
            FixSum(block, 0);
            return block;
        }

        internal static byte[] Partition(string name, uint next, uint heads, uint sectors, uint low, uint high, uint type, uint perBlock)
        {
            byte[] block = new byte[512];
            "PART"u8.CopyTo(block);
            SetLong(block, 4, 64);
            SetLong(block, 16, next);
            block[36] = (byte)name.Length;
            System.Text.Encoding.Latin1.GetBytes(name).CopyTo(block, 37);
            uint[] environment = { 16, 128, 0, heads, perBlock, sectors, 2, 0, 0, low, high, 30, 0, 0x1FE00, 0x7FFFFFFE, 0, type };
            for (int i = 0; i < environment.Length; i++)
            {
                SetLong(block, 128 + 4 * i, environment[i]);
            }

            FixSum(block, 0);
            return block;
        }

        internal static void Format(byte[] disk, int at, int blockSize, uint blocks, byte variant)
        {
            using StreamBlockDevice device = new StreamBlockDevice(new MemoryStream(disk), at, blockSize, blocks, false);
            new AmigaDosFileSystem().Format(device, variant, "Test", new DateTime(1994, 6, 6));
        }

        internal static byte[] ToArray(IBlankImageProvider provider, string layout) => provider.CreateBlank(layout, new Dictionary<string, string>());

        internal static void SetLong(byte[] disk, int at, uint value) => BinaryPrimitives.WriteUInt32BigEndian(disk.AsSpan(at), value);

        internal static void FixSum(byte[] disk, int block, int longs = 64, int sumAt = 8)
        {
            int start = block * 512;
            SetLong(disk, start + sumAt, 0);
            uint sum = 0;
            for (int i = 0; i < longs; i++)
            {
                sum = unchecked(sum + BinaryPrimitives.ReadUInt32BigEndian(disk.AsSpan(start + 4 * i)));
            }

            SetLong(disk, start + sumAt, unchecked(0u - sum));
        }

        internal static AmigaHardDiskDriver Mount(Stream stream)
        {
            AmigaHardDiskDriver driver = new AmigaHardDiskDriver();
            driver.Mount(stream, false);
            return driver;
        }

        internal static MemoryStream ToStream(byte[] image)
        {
            MemoryStream stream = new MemoryStream();
            stream.Write(image);
            stream.Position = 0;
            return stream;
        }

        internal static byte[] Content(int seed, int length)
        {
            byte[] data = new byte[length];
            new Random(seed).NextBytes(data);
            return data;
        }

        internal static string Run(string program, string folder, params string[] arguments)
        {
            ProcessStartInfo start = new ProcessStartInfo(program) { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true };
            for (int i = 0; i < arguments.Length; i++)
            {
                start.ArgumentList.Add(arguments[i]);
            }

            using Process process = Process.Start(start)!;
            System.Threading.Tasks.Task<string> errors = process.StandardError.ReadToEndAsync();
            string text = process.StandardOutput.ReadToEnd() + errors.GetAwaiter().GetResult();
            process.WaitForExit();
            Assert.That(process.ExitCode, Is.Zero, string.Join(' ', arguments) + "\n" + text);
            return text;
        }
    }
}
