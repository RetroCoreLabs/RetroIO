//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using NUnit.Framework;
using RetroIO.Storage.Core;
using RetroIO.Storage.Formats.Drivers;
using RetroIO.Storage.Core.FileSources;

namespace RetroIO.Storage.Formats.Tests
{
    /// <summary>
    /// Reading disks with the s5 file system of Unix System V.
    /// </summary>
    [TestFixture]
    [Category("Unix")]
    public sealed class S5Tests
    {
        private const int Block = 1024;
        private const int Blocks = 880;
        private const int FirstData = 18;

        [Test]
        public void Disk_IsRecognised_BeforeEveryOtherFormat()
        {
            DriverFactory factory = new DriverFactory();
            factory.Register(new AmigaFloppyDriverProvider());
            factory.Register(new V7DriverProvider());
            factory.Register(new FfsDriverProvider());
            factory.Register(new PcFloppyDriverProvider());
            factory.Register(new S5DriverProvider());
            string path = Path.GetTempFileName();
            try
            {
                File.WriteAllBytes(path, Disk());
                using IFileSource source = DiskImageFileSource.Open(factory, path, true);
                Assert.That(source.ListAsync("/").GetAwaiter().GetResult(), Has.Count.EqualTo(6));
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Test]
        public void Files_FoldersAndLinks_AreRead()
        {
            using S5Driver driver = Mount(Disk());
            Assert.That(Names(driver, "/"), Is.EqualTo("etc big hole fourteen.chars null old"));
            Assert.That(Names(driver, "/etc"), Is.EqualTo("profile link"));
            Assert.That(Encoding.ASCII.GetString(driver.ReadFile("/etc/profile")), Is.EqualTo("echo hello\n"));
            Assert.That(driver.ReadFile("/big"), Is.EqualTo(CbmTestDisk.Content(1, 300 * Block + 5)), "through one and two blocks of numbers");
            Assert.That(driver.ReadFile("/fourteen.chars"), Is.EqualTo(driver.ReadFile("/etc/profile")), "a second name of the same file");
            byte[] hole = driver.ReadFile("/hole");
            Assert.That(hole, Has.Length.EqualTo(2 * Block + 1));
            Assert.That(hole.AsSpan(0, 2 * Block).ContainsAnyExcept((byte)0), Is.False);
            Assert.That(hole[2 * Block], Is.EqualTo((byte)'e'));
            Assert.That(driver.TryGetSpace(out long free, out long total), Is.True);
            Assert.That(free, Is.EqualTo(72 * Block));
            Assert.That(total, Is.EqualTo((Blocks - FirstData) * Block));
            Assert.That(driver.VolumeLabel, Is.EqualTo("root"));
        }

        [Test]
        public void Properties_AreThoseOfTheInode()
        {
            using S5Driver driver = Mount(Disk());
            FileMetadata file = driver.GetMetadata("/etc/profile")!;
            Assert.That(file.ModifiedTime, Is.EqualTo(new DateTime(1992, 3, 23, 5, 33, 39)));
            Assert.That(file.Properties[UnixFileProperties.ModeKey], Is.EqualTo(0x1ED));
            Assert.That(file.Properties[UnixFileProperties.LinksKey], Is.EqualTo(2));
            Assert.That(file.Properties[UnixFileProperties.UidKey], Is.EqualTo(3));
            Assert.That(file.Properties[UnixFileProperties.GidKey], Is.EqualTo(4));
            Assert.That(driver.GetMetadata("/etc/link")!.Properties[UnixFileProperties.TargetKey], Is.EqualTo("/bin/sh"));
            Assert.That(driver.GetMetadata("/null")!.Properties[UnixFileProperties.DeviceKey], Is.EqualTo(3 << 8 | 2));
            Assert.That(driver.GetMetadata("/old")!.Properties[UnixFileProperties.DeviceKey], Is.EqualTo(16 << 8 | 255), "the form of Amiga Unix 1.1");
            Assert.That(driver.GetMetadata("/etc")!.IsDirectory, Is.True);
            Assert.That(driver.GetMetadata("/ETC"), Is.Null, "capitals count");
        }

        [Test]
        public void NothingIsWritten()
        {
            using S5Driver driver = Mount(Disk());
            Assert.That(driver.Capabilities & DriverCapabilities.AllChanges, Is.EqualTo(DriverCapabilities.None));
            Assert.Throws<UnauthorizedAccessException>(() => driver.WriteFile("/new", new byte[1]));
            Assert.Throws<UnauthorizedAccessException>(() => driver.DeleteFile("/big"));
        }

        // Only what is damaged says so; the rest of the disk is still read.
        [Test]
        public void Damage_StopsOnlyWhatItTouches()
        {
            byte[] disk = Disk();
            Number(disk, Inode(5) + 12, Blocks); // the first block of /big is past the end
            Entry(disk, FirstData, 4, 5000, "hole"); // an inode that does not exist
            Number(disk, Inode(7) + 12, 5000); // the block of /etc/link
            Entry(disk, FirstData + 1, 4, 2, "loop"); // the root folder inside /etc
            using S5Driver driver = Mount(disk);
            Assert.That(Assert.Throws<InvalidDataException>(() => driver.ReadFile("/big"))!.Message, Does.Contain("/big").And.Contain("880"));
            Assert.Throws<InvalidDataException>(() => driver.ReadFile("/hole"));
            Assert.Throws<InvalidDataException>(() => driver.ListDirectory("/etc/loop"));
            Assert.That(Names(driver, "/etc"), Is.EqualTo("profile link loop"));
            Assert.That(driver.GetMetadata("/etc/link")!.Properties.ContainsKey(UnixFileProperties.TargetKey), Is.False);
            Assert.That(driver.ReadFile("/etc/profile"), Has.Length.EqualTo(11));
            Assert.Throws<InvalidDataException>(() => new S5Driver().Mount(new MemoryStream(new byte[Blocks * Block]), true));
            Assert.Throws<InvalidDataException>(() => new S5Driver().Mount(new MemoryStream(Disk(), 0, 500 * Block), true), "half a disk");
        }

        /// <summary>
        /// The root floppies of Amiga Unix. They are licensed and not in the repository.
        /// </summary>
        /// <param name="version">
        /// The version.
        /// </param>
        /// <param name="files">
        /// How many files and folders a separate reader counted.
        /// </param>
        [TestCase("1.1", 179)]
        [TestCase("2.01", 184)]
        [TestCase("2.03", 191)]
        [TestCase("2.1", 201)]
        public void AmigaUnixRootFloppy_IsReadWhole(string version, int files)
        {
            string path = Path.Combine(Environment.GetEnvironmentVariable("AMIGA_UNIX") ?? string.Empty, version, "amix-" + version + "-root.adf");
            if (!File.Exists(path))
            {
                Assert.Ignore("Set AMIGA_UNIX to the folder with the Amiga Unix disks to run this test");
            }

            using S5Driver driver = Mount(File.ReadAllBytes(path));
            int count = 1;
            Queue<string> folders = new Queue<string>(new[] { "/" });
            while (folders.Count > 0)
            {
                DirectoryEntry[] entries = driver.ListDirectory(folders.Dequeue());
                count += entries.Length;
                for (int i = 0; i < entries.Length; i++)
                {
                    if (entries[i].Metadata!.IsDirectory)
                    {
                        folders.Enqueue(entries[i].Metadata!.Path);
                    }
                    else
                    {
                        Assert.That(driver.ReadFile(entries[i].Metadata!.Path), Has.Length.EqualTo(entries[i].Metadata!.Size));
                    }
                }
            }

            Assert.That(count, Is.EqualTo(files));
            Assert.That(Encoding.Latin1.GetString(driver.ReadFile("/etc/profile")), Does.Contain("cpio"), "the install script");
        }

        // ------------------------------------------------------------------ a disk made by hand

        // Inodes: 2 root, 3 etc, 4 etc/profile (and fourteen.chars), 5 big, 6 hole, 7 etc/link, 8 null, 9 old.
        internal static byte[] Disk()
        {
            byte[] disk = new byte[Blocks * Block];
            BinaryPrimitives.WriteUInt16BigEndian(disk.AsSpan(512), FirstData);
            Long(disk, 512 + 4, Blocks);
            Long(disk, 512 + 432, 72);
            Text(disk, 512 + 440, "root");
            Long(disk, 512 + 504, 0xFD187E20);
            Long(disk, 512 + 508, 2);

            MakeInode(disk, 2, 0x41ED, 8 * 16, FirstData);
            Entry(disk, FirstData, 0, 2, ".");
            Entry(disk, FirstData, 1, 2, "..");
            Entry(disk, FirstData, 2, 3, "etc");
            Entry(disk, FirstData, 3, 5, "big");
            Entry(disk, FirstData, 4, 6, "hole");
            Entry(disk, FirstData, 5, 4, "fourteen.chars");
            Entry(disk, FirstData, 6, 8, "null");
            Entry(disk, FirstData, 7, 9, "old");

            MakeInode(disk, 3, 0x41ED, 5 * 16, FirstData + 1);
            Entry(disk, FirstData + 1, 0, 3, ".");
            Entry(disk, FirstData + 1, 1, 4, "profile");
            Entry(disk, FirstData + 1, 2, 0, "deleted");
            Entry(disk, FirstData + 1, 3, 7, "link");

            MakeInode(disk, 4, 0x81ED, 11, FirstData + 2);
            Text(disk, (FirstData + 2) * Block, "echo hello\n");
            MakeInode(disk, 6, 0x81A4, 2 * Block + 1, 0, 0, FirstData + 2);
            MakeInode(disk, 7, 0xA1FF, 7, FirstData + 3);
            Text(disk, (FirstData + 3) * Block, "/bin/sh");
            MakeInode(disk, 8, 0x21B6, 0, 2, 1, 3, 2);
            MakeInode(disk, 9, 0x61B6, 0, 0x10FF);

            // 301 blocks: 10 in the inode, 256 through block 30, 35 through block 31 and then 32. The data starts at block 40.
            byte[] big = CbmTestDisk.Content(1, 300 * Block + 5);
            big.CopyTo(disk, 40 * Block);
            uint[] numbers = new uint[13];
            for (int i = 0; i < 301; i++)
            {
                uint number = (uint)(40 + i);
                if (i < 10)
                {
                    numbers[i] = number;
                }
                else
                {
                    Long(disk, i < 266 ? 30 * Block + (i - 10) * 4 : 32 * Block + (i - 266) * 4, number);
                }
            }

            Long(disk, 31 * Block, 32);
            numbers[10] = 30;
            numbers[11] = 31;
            MakeInode(disk, 5, 0x81A4, big.Length, numbers);
            return disk;
        }

        private static int Inode(int number) => 2 * Block + (number - 1) * 64;

        private static void MakeInode(byte[] disk, int number, ushort mode, int size, params uint[] blocks)
        {
            int at = Inode(number);
            ushort[] words = { mode, 2, 3, 4 };
            for (int i = 0; i < words.Length; i++)
            {
                BinaryPrimitives.WriteUInt16BigEndian(disk.AsSpan(at + 2 * i), words[i]);
            }

            Long(disk, at + 8, (uint)size);
            for (int i = 0; i < blocks.Length; i++)
            {
                Number(disk, at + 12 + 3 * i, blocks[i]);
            }

            Long(disk, at + 56, 701328819); // 23 March 1992, 05:33:39
        }

        private static void Number(byte[] disk, int at, uint value)
        {
            disk[at] = (byte)(value >> 16);
            disk[at + 1] = (byte)(value >> 8);
            disk[at + 2] = (byte)value;
        }

        private static void Entry(byte[] disk, int block, int index, ushort inode, string name)
        {
            BinaryPrimitives.WriteUInt16BigEndian(disk.AsSpan(block * Block + index * 16), inode);
            Text(disk, block * Block + index * 16 + 2, name);
        }

        private static void Text(byte[] disk, int at, string text) => Encoding.ASCII.GetBytes(text).CopyTo(disk, at);

        private static void Long(byte[] disk, int at, uint value) => BinaryPrimitives.WriteUInt32BigEndian(disk.AsSpan(at), value);

        private static S5Driver Mount(byte[] disk)
        {
            S5Driver driver = new S5Driver();
            driver.Mount(new MemoryStream(disk), readOnly: true);
            return driver;
        }

        private static string Names(S5Driver driver, string path)
        {
            DirectoryEntry[] entries = driver.ListDirectory(path);
            string[] names = new string[entries.Length];
            for (int i = 0; i < names.Length; i++)
            {
                names[i] = entries[i].Name;
            }

            return string.Join(' ', names);
        }
    }
}
