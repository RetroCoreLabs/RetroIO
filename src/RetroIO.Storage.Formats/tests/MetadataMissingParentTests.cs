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
using RetroIO.Storage.Formats.BlockDevices;
using RetroIO.Storage.Formats.Drivers;
using RetroIO.Storage.Formats.FileSystems;
using RetroIO.Tests;

namespace RetroIO.Storage.Formats.Tests
{
    /// <summary>
    /// <c>GetMetadata</c> gives null for a path that does not exist (<see cref="IBlockFileSystem"/> and
    /// <see cref="IFileSystemDriver"/>), also when it is a folder in the middle of the path that is missing or is
    /// a file.
    /// </summary>
    [TestFixture]
    public class MetadataMissingParentTests
    {
        private static PcFloppyDriver MountFat(int fatBits)
        {
            MemoryStream image = fatBits switch
            {
                12 => FatImageBuilder.BuildFat12(2880, 1, 1, 2, 224, 9),
                16 => FatImageBuilder.BuildFat16(4200, 1, 1, 2, 512, 17),
                // The driver takes a volume for FAT32 from 65525 clusters up.
                _ => FatImageBuilder.BuildFat32(66700, 1, 32, 2, 516, rootCluster: 2),
            };
            PcFloppyDriver driver = new PcFloppyDriver();
            driver.Mount(image, readOnly: false);
            Assert.That(driver.FileSystemType, Is.EqualTo("FAT" + fatBits));
            driver.WriteFile("/A.TXT", new byte[] { 1 });
            driver.CreateDirectory("/SUB");
            driver.WriteFile("/SUB/B.TXT", new byte[] { 2, 3 });
            return driver;
        }

        private static void AssertNothingBelowAMissingFolderOrAFile(Func<string, FileMetadata?> getMetadata, string file)
        {
            Assert.That(getMetadata("/NOSUCH/X"), Is.Null);
            Assert.That(getMetadata("/NOSUCH/DEEPER/X"), Is.Null);
            Assert.That(getMetadata(file + "/X"), Is.Null);
            Assert.That(getMetadata(file + "/DEEPER/X"), Is.Null);
        }

        /// <summary>
        /// FAT: null below a missing folder and below a file; what does exist is still found.
        /// </summary>
        /// <param name="fatBits">
        /// The FAT type.
        /// </param>
        [TestCase(12)]
        [TestCase(16)]
        [TestCase(32)]
        public void Fat_GivesNull(int fatBits)
        {
            using PcFloppyDriver driver = MountFat(fatBits);

            AssertNothingBelowAMissingFolderOrAFile(driver.GetMetadata, "/A.TXT");
            Assert.That(driver.GetMetadata("/SUB/NOSUCH/X"), Is.Null);
            Assert.That(driver.GetMetadata("/SUB/NOSUCH"), Is.Null);
            Assert.That(driver.GetMetadata("/SUB/B.TXT")!.Size, Is.EqualTo(2));
            Assert.That(driver.GetMetadata("/SUB")!.IsDirectory, Is.True);
        }

        /// <summary>
        /// FAT: the other calls that look a path up the same way say there is no such file, as their comments do.
        /// </summary>
        /// <param name="fatBits">
        /// The FAT type.
        /// </param>
        [TestCase(12)]
        [TestCase(16)]
        [TestCase(32)]
        public void Fat_ReadingAndProperties_SayThereIsNoSuchFile(int fatBits)
        {
            using PcFloppyDriver driver = MountFat(fatBits);
            Dictionary<string, object> changes = new Dictionary<string, object> { { PcFloppyDriver.HiddenKey, true } };

            Assert.Throws<FileNotFoundException>(() => driver.ReadFile("/NOSUCH/X"));
            Assert.That(driver.GetFileProperties("/NOSUCH/X"), Is.Null);
            Assert.Throws<FileNotFoundException>(() => driver.SetFileProperties("/NOSUCH/X", changes));
        }

        /// <summary>
        /// FAT: writing below a missing folder still says the folder is missing.
        /// </summary>
        /// <param name="fatBits">
        /// The FAT type.
        /// </param>
        [TestCase(12)]
        [TestCase(16)]
        [TestCase(32)]
        public void Fat_WritingStillSaysTheFolderIsMissing(int fatBits)
        {
            using PcFloppyDriver driver = MountFat(fatBits);

            Assert.Throws<DirectoryNotFoundException>(() => driver.WriteFile("/NOSUCH/X", new byte[] { 1 }));
        }

        private static CpmDriver MountCpm()
        {
            byte[] blank = new CpmDriverProvider().CreateBlank("c128-1581", new Dictionary<string, string>());
            CpmDriver driver = new CpmDriver();
            driver.Mount(new MemoryStream(blank), readOnly: false);
            driver.WriteFile("/A.TXT", new byte[] { 1 });
            return driver;
        }

        /// <summary>
        /// CP/M: the only folders are USER1 to USER15; a path in any other folder gives null.
        /// </summary>
        [Test]
        public void Cpm_GivesNull()
        {
            using CpmDriver driver = MountCpm();

            AssertNothingBelowAMissingFolderOrAFile(driver.GetMetadata, "/A.TXT");
            Assert.That(driver.GetMetadata("/USER16/A.TXT"), Is.Null);
            Assert.That(driver.GetMetadata("/A.TXT"), Is.Not.Null);
        }

        /// <summary>
        /// CP/M: reading and the file properties say there is no such file, as their comments do; writing still says the
        /// folder is missing.
        /// </summary>
        [Test]
        public void Cpm_ReadingAndProperties_SayThereIsNoSuchFile()
        {
            using CpmDriver driver = MountCpm();

            Assert.Throws<FileNotFoundException>(() => driver.ReadFile("/NOSUCH/X"));
            Assert.That(driver.GetFileProperties("/NOSUCH/X"), Is.Null);
            Assert.Throws<DirectoryNotFoundException>(() => driver.WriteFile("/NOSUCH/X", new byte[] { 1 }));
        }

        /// <summary>
        /// The Commodore disks, Disk BASIC and DragonDOS, which have no folders to look through.
        /// </summary>
        [Test]
        public void SystemsWithoutFolders_GiveNull()
        {
            using CommodoreDiskDriver cbm = new CommodoreDiskDriver();
            cbm.Mount(new MemoryStream(CbmImageFactory.CreateBlank(CbmDiskType.D64, "TEST", "01")), readOnly: false);
            cbm.WriteFile("/A", new byte[] { 1 });
            AssertNothingBelowAMissingFolderOrAFile(cbm.GetMetadata, "/A");

            DragonDosFileSystem dragon = DragonDosTestDisk.Mount(DragonDosTestDisk.Format(40, 1), 40, 1, out _);
            dragon.WriteFile("/A.DAT", new byte[] { 1 });
            AssertNothingBelowAMissingFolderOrAFile(dragon.GetMetadata, "/A.DAT");

            BlockDeviceDescriptor descriptor = BlockDeviceDescriptor.DragonVDK_SS40;
            using GenericBlockDevice device = new GenericBlockDevice(descriptor);
            device.Mount(new MemoryStream(new byte[descriptor.ExpectedImageSize]), false);
            DecbFileSystem decb = new DecbFileSystem();
            decb.Initialize(device);
            AssertNothingBelowAMissingFolderOrAFile(decb.GetMetadata, "/A.DAT");
        }

        /// <summary>
        /// Real disks of the file systems with no image builder here: V7, FFS, OS-9 and T64.
        /// </summary>
        /// <param name="image">
        /// The image, in the test-image folder.
        /// </param>
        [TestCase("bsd/211bsd-rl02-boot.img")]
        [TestCase("bsd/netbsd93-sparc-miniroot.fs")]
        [TestCase("os9/NOS9_6809_L1_v030300_coco1_40d_1.dsk")]
        [TestCase("t64/cauldron.t64")]
        public void RealDisks_GiveNull(string image)
        {
            string path = TestData.FromVariable(TestData.TestImagesVariable, image);
            if (!File.Exists(path))
            {
                Assert.Ignore("Test image not found: " + image);
            }

            DriverFactory factory = new DriverFactory();
            factory.Register(new V7DriverProvider());
            factory.Register(new FfsDriverProvider());
            factory.Register(new DragonDskDriverProvider());
            factory.Register(new T64DriverProvider());
            IFileSystemDriver? driver = factory.Detect(path);
            Assert.That(driver, Is.Not.Null, image);
            using FileStream stream = File.OpenRead(path);
            driver!.Mount(stream, readOnly: true);
            DirectoryEntry[] root = driver.ListDirectory("/");
            string? file = null;
            for (int i = 0; i < root.Length && file == null; i++)
            {
                if (!root[i].Metadata.IsDirectory)
                {
                    file = "/" + root[i].Name;
                }
            }

            Assert.That(file, Is.Not.Null, "the disk has no file in its top folder");
            Assert.That(driver.GetMetadata(file!), Is.Not.Null, file);
            AssertNothingBelowAMissingFolderOrAFile(driver.GetMetadata, file!);
            driver.Dispose();
        }
    }
}
