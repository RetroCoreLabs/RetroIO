//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;
using RetroIO.Storage.Formats.Drivers;

namespace RetroIO.Tests
{
    /// <summary>
    /// A disk image source gives its free and total space from the disk's own allocation table.
    /// </summary>
    [TestFixture]
    [Category("Unit")]
    public sealed class DiskSpaceTests
    {
        // The BLOCKS FREE a blank disk shows in each drive's User's Guide, 256 bytes a block.
        [TestCase("cbm-d64", 664)]
        [TestCase("cbm-d71", 1328)]
        [TestCase("cbm-d81", 3160)]
        public void ABlankCommodoreDisk_IsAllFree_AsTheDriveManualSays(string layout, int blocks)
        {
            using DriverFileSource source = Open(new CommodoreDiskDriverProvider(), layout);
            FileSourceDescription d = source.Describe();
            Assert.That(d.TotalBytes, Is.EqualTo(blocks * 256L));
            Assert.That(d.FreeBytes, Is.EqualTo(blocks * 256L));
        }

        [Test]
        public void AFileOnACommodoreDisk_TakesItsBlocksFromTheFreeSpace()
        {
            using DriverFileSource source = Open(new CommodoreDiskDriverProvider(), "cbm-d64");
            // 600 bytes are 3 blocks of 254 data bytes each.
            source.WriteAsync("/DATA", new MemoryStream(new byte[600])).GetAwaiter().GetResult();
            FileSourceDescription d = source.Describe();
            Assert.That(d.TotalBytes, Is.EqualTo(664 * 256L));
            Assert.That(d.FreeBytes, Is.EqualTo((664 - 3) * 256L));
        }

        // The bytes free MS-DOS CHKDSK shows on a freshly formatted disk.
        [TestCase("pc-720k", 730112L)]
        [TestCase("pc-1440k", 1457664L)]
        public void ABlankDosFloppy_IsAllFree_AsChkdskSays(string layout, long bytes)
        {
            using DriverFileSource source = Open(new PcFloppyDriverProvider(), layout);
            FileSourceDescription d = source.Describe();
            Assert.That(d.TotalBytes, Is.EqualTo(bytes));
            Assert.That(d.FreeBytes, Is.EqualTo(bytes));
            source.WriteAsync("/A.TXT", new MemoryStream(new byte[1])).GetAwaiter().GetResult();
            long cluster = layout == "pc-720k" ? 1024 : 512;
            Assert.That(source.Describe().FreeBytes, Is.EqualTo(bytes - cluster), "one byte takes one cluster");
        }

        [Test]
        public void AnNdfsFile_TakesItsPagesFromTheFreeSpace()
        {
            RetroIO.Storage.Ndfs.Drivers.NdfsDriverProvider provider = new RetroIO.Storage.Ndfs.Drivers.NdfsDriverProvider();
            using DriverFileSource source = Open(provider, provider.BlankLayouts[0].Id);
            FileSourceDescription before = source.Describe();
            Assert.That(before.TotalBytes, Is.GreaterThan(0));
            Assert.That(before.FreeBytes, Is.LessThan(before.TotalBytes), "a blank pack already holds its user's directory pages");
            string folder = "/" + source.ListAsync("/").GetAwaiter().GetResult()[0].Name + "/";
            // 5000 bytes are 3 pages of 2048; a file of more than one page also takes an index page.
            source.WriteAsync(folder + "A:DATA", new MemoryStream(new byte[5000])).GetAwaiter().GetResult();
            FileSourceDescription after = source.Describe();
            Assert.That(after.TotalBytes, Is.EqualTo(before.TotalBytes));
            Assert.That(before.FreeBytes - after.FreeBytes, Is.EqualTo(4 * 2048L), "3 data pages and the file's index block, as SINTRAN charges them (NdfsFileSystem, the index block comment)");
        }

        // A real Disk BASIC disk: the space is counted from its granule table, read here straight
        // from the image (track 17 sector 2, 68 entries, FFh free), and a 35-track disk has 68
        // granules of 9 sectors (Color Computer Disk BASIC manual).
        [Test]
        public void ARealDiskBasicDisk_GivesItsGranuleTable()
        {
            string path = TestData.FromVariable(TestData.TestImagesVariable, "dsk/syzygy.dsk");
            if (!File.Exists(path))
            {
                Assert.Ignore("Test image not found: " + path);
            }

            byte[] image = File.ReadAllBytes(path);
            int table = (17 * 18 + 1) * 256;
            int freeGranules = 0;
            for (int i = 0; i < 68; i++)
            {
                if (image[table + i] == 0xFF)
                {
                    freeGranules++;
                }
            }

            DragonDskDriver driver = new DragonDskDriver();
            using FileStream stream = File.OpenRead(path);
            driver.Mount(stream, true);
            using DriverFileSource source = new DriverFileSource(driver, "syzygy", path, true);
            FileSourceDescription d = source.Describe();
            Assert.That(d.TotalBytes, Is.EqualTo(68L * 9 * 256));
            Assert.That(d.FreeBytes, Is.EqualTo(freeGranules * 9L * 256));
            Assert.That(freeGranules, Is.LessThan(68), "the disk holds two files");
        }

        // A real NitrOS-9 disk: the total is DD.TOT (bytes 0 to 2 of sector 0), read here straight
        // from the image.
        [Test]
        public void ARealOs9Disk_GivesTheSectorsItsIdSectorNames()
        {
            string path = TestData.FromVariable(TestData.TestImagesVariable, "os9/NOS9_6809_L1_v030300_d64_40s_1.dsk");
            if (!File.Exists(path))
            {
                Assert.Ignore("Test image not found: " + path);
            }

            byte[] image = File.ReadAllBytes(path);
            long totalSectors = (image[0] << 16) | (image[1] << 8) | image[2];
            DragonDskDriver driver = new DragonDskDriver();
            using FileStream stream = File.OpenRead(path);
            driver.Mount(stream, true);
            using DriverFileSource source = new DriverFileSource(driver, "nos9", path, true);
            FileSourceDescription d = source.Describe();
            Assert.That(d.TotalBytes, Is.EqualTo(totalSectors * 256));
            Assert.That(d.FreeBytes, Is.GreaterThan(0).And.LessThan(d.TotalBytes));
        }

        // A blank Kaypro II disk: 191 KB, the space STAT shows (195 blocks of 1 KB, 4 for the directory).
        [Test]
        public void ABlankKayproDisk_Has191K_AndAFileTakesWholeBlocks()
        {
            using DriverFileSource source = Open(new CpmDriverProvider(), "kaypro2");
            FileSourceDescription d = source.Describe();
            Assert.That(d.TotalBytes, Is.EqualTo(191 * 1024L));
            Assert.That(d.FreeBytes, Is.EqualTo(191 * 1024L));
            source.WriteAsync("/A.TXT", new MemoryStream(new byte[1500])).GetAwaiter().GetResult();
            Assert.That(source.Describe().FreeBytes, Is.EqualTo(189 * 1024L), "1500 bytes take 2 blocks of 1 KB");
        }

        // A real 2.11BSD root file system (the RL02 boot pack from the 2.11BSD boot image set): the
        // total is s_fsize less s_isize from its superblock at byte 1024, read here straight from the
        // image (s_isize a 16-bit word, s_fsize a PDP-11 long: high word first, each word low byte
        // first).
        [Test]
        public void ARealBsdDisk_GivesItsSuperblockSpace()
        {
            string path = TestData.FromVariable(TestData.TestImagesVariable, "bsd/211bsd-rl02-boot.img");
            if (!File.Exists(path))
            {
                Assert.Ignore("Test image not found: " + path);
            }

            byte[] sb = new byte[16];
            using (FileStream raw = File.OpenRead(path))
            {
                raw.Position = 1024;
                raw.ReadExactly(sb);
            }

            int isize = sb[0] | (sb[1] << 8);
            int fsize = ((sb[2] | (sb[3] << 8)) << 16) | (sb[4] | (sb[5] << 8));
            RetroIO.Storage.Formats.DriverFactory factory = new RetroIO.Storage.Formats.DriverFactory();
            factory.Register(new V7DriverProvider());
            using IFileSource source = RetroIO.Storage.Formats.DiskImageFileSource.Open(factory, path, true);
            FileSourceDescription d = source.Describe();
            Assert.That(d.TotalBytes, Is.EqualTo((fsize - isize) * 1024L));
            Assert.That(d.FreeBytes, Is.GreaterThan(0).And.LessThan(d.TotalBytes));
        }

        // A real big-endian FFS (FFSv1) disk: the NetBSD 9.3 sparc miniroot. It was made by NetBSD,
        // not by SunOS. The numbers come from its superblock at byte 8192, read from the raw bytes
        // (magic 0x00011954 big-endian): fs_fsize 512, fs_frag 8, fs_dsize 18927 fragments,
        // fs_cstotal.cs_nbfree 315 and cs_nffree 7. NetBSD also keeps 64-bit copies of these and they
        // agree. The root folder names were read from the image too: inode 2 sits in the inode
        // table at fragment 56 (fs_iblkno) and its directory at fragment 673.
        [Test]
        public void ARealBigEndianFfsDisk_GivesItsSuperblockSpace()
        {
            string path = TestData.FromVariable(TestData.TestImagesVariable, "bsd/netbsd93-sparc-miniroot.fs");
            if (!File.Exists(path))
            {
                Assert.Ignore("Test image not found: " + path);
            }

            // Every local driver is registered, so the format is found the normal way.
            RetroIO.Storage.Formats.DriverFactory factory = new RetroIO.Storage.Formats.DriverFactory();
            factory.Register(new CommodoreDiskDriverProvider());
            factory.Register(new T64DriverProvider());
            factory.Register(new P00DriverProvider());
            factory.Register(new PrgDriverProvider());
            factory.Register(new CrtDriverProvider());
            factory.Register(new TapDriverProvider());
            factory.Register(new DragonDskDriverProvider());
            factory.Register(new DragonVdkDriverProvider());
            factory.Register(new DragonDmkDriverProvider());
            factory.Register(new PcFloppyDriverProvider());
            factory.Register(new V7DriverProvider());
            factory.Register(new FfsDriverProvider());
            using IFileSource source = RetroIO.Storage.Formats.DiskImageFileSource.Open(factory, path, true);
            FileSourceDescription d = source.Describe();
            Assert.That(d.TotalBytes, Is.EqualTo(18927L * 512), "fs_dsize x fs_fsize");
            Assert.That(d.FreeBytes, Is.EqualTo((315L * 8 + 7) * 512), "(cs_nbfree x fs_frag + cs_nffree) x fs_fsize");

            IReadOnlyList<FileMetadata> root = source.ListAsync("/").GetAwaiter().GetResult();
            string[] expected = { "bin", "etc", "netbsd", "sysinst", "install.md", ".profile" };
            for (int i = 0; i < expected.Length; i++)
            {
                bool found = false;
                for (int j = 0; j < root.Count; j++)
                {
                    if (root[j].Name == expected[i])
                    {
                        found = true;
                        break;
                    }
                }

                Assert.That(found, Is.True, expected[i] + " is in the root folder");
            }
        }

        // A real FFS disk made by SunOS: the Sun-2 SunOS 3.2 disk. It starts with a Sun disk label
        // (magic DABEh at byte 508; 7 heads, 17 sectors), and partition a starts at cylinder 0, so its
        // superblock is at byte 8192. The expected numbers are read here from those raw bytes, big
        // endian: magic 00011954h at 1372, fs_dsize at 40, fs_fsize at 52, fs_frag at 56, and
        // fs_cstotal (cs_ndir, cs_nbfree, cs_nifree, cs_nffree) at 192. On this disk that is
        // fs_dsize 7452, fs_fsize 1024, fs_frag 8, cs_nbfree 187 and cs_nffree 36; fs_ntrak 7,
        // fs_nsect 17 and fs_ncyl 134 at 164, 168 and 176 match the label, which places the fields.
        [Test]
        public void ARealSunOsFfsDisk_GivesItsSuperblockSpace()
        {
            string path = TestData.FromVariable(TestData.TestImagesVariable, "bsd/my-sun2-s3.2-disk.img");
            if (!File.Exists(path))
            {
                Assert.Ignore("Test image not found: " + path);
            }

            byte[] label = new byte[512];
            byte[] sb = new byte[1376];
            using (FileStream raw = File.OpenRead(path))
            {
                raw.ReadExactly(label);
                raw.Position = 8192;
                raw.ReadExactly(sb);
            }

            Assert.That((label[508] << 8) | label[509], Is.EqualTo(0xDABE), "Sun disk label");
            Assert.That(BigEndian(sb, 1372), Is.EqualTo(0x00011954L), "FFS magic");
            long dsize = BigEndian(sb, 40);
            long fsize = BigEndian(sb, 52);
            long frag = BigEndian(sb, 56);
            long nbfree = BigEndian(sb, 196);
            long nffree = BigEndian(sb, 204);

            RetroIO.Storage.Formats.DriverFactory factory = new RetroIO.Storage.Formats.DriverFactory();
            factory.Register(new FfsDriverProvider());
            using IFileSource source = RetroIO.Storage.Formats.DiskImageFileSource.Open(factory, path, true);
            FileSourceDescription d = source.Describe();
            Assert.That(d.TotalBytes, Is.EqualTo(dsize * fsize), "fs_dsize x fs_fsize");
            Assert.That(d.FreeBytes, Is.EqualTo(((nbfree * frag) + nffree) * fsize), "(cs_nbfree x fs_frag + cs_nffree) x fs_fsize");
        }

        // A 32-bit big-endian number from a byte array.
        private static long BigEndian(byte[] bytes, int at)
        {
            return ((long)bytes[at] << 24) | ((long)bytes[at + 1] << 16) | ((long)bytes[at + 2] << 8) | bytes[at + 3];
        }

        private static DriverFileSource Open(IBlankImageProvider provider, string layout)
        {
            byte[] image = provider.CreateBlank(layout, new Dictionary<string, string>());
            MemoryStream stream = new MemoryStream();
            stream.Write(image, 0, image.Length);
            stream.Position = 0;
            IFileSystemDriver driver = provider.Mount(stream, false, layout);
            return new DriverFileSource(driver, "blank", string.Empty, false);
        }
    }
}
