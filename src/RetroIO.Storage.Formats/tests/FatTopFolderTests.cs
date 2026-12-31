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
    /// The top folder of a FAT image has no directory entry of its own, so every read of "/" must answer
    /// without one: its details are those of a folder, and it is not a file.
    /// </summary>
    [TestFixture]
    public class FatTopFolderTests
    {
        private static PcFloppyDriver Mount(int fatBits)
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
            return driver;
        }

        /// <summary>
        /// Every way to write the top folder gives the details of a folder.
        /// </summary>
        /// <param name="fatBits">
        /// The FAT type.
        /// </param>
        [TestCase(12)]
        [TestCase(16)]
        [TestCase(32)]
        public void Metadata_IsThatOfAFolder(int fatBits)
        {
            using PcFloppyDriver driver = Mount(fatBits);
            string[] paths = { "/", string.Empty, "//" };

            for (int i = 0; i < paths.Length; i++)
            {
                FileMetadata? top = driver.GetMetadata(paths[i]);

                Assert.That(top, Is.Not.Null);
                Assert.That(top!.IsDirectory, Is.True);
                Assert.That(top.Path, Is.EqualTo("/"));
                Assert.That(top.Name, Is.EqualTo("/"));
            }
        }

        /// <summary>
        /// The file properties are those of files: the top folder has none, as a folder below it has none.
        /// </summary>
        /// <param name="fatBits">
        /// The FAT type.
        /// </param>
        [TestCase(12)]
        [TestCase(16)]
        [TestCase(32)]
        public void FileProperties_AreNull_AsForAnyFolder(int fatBits)
        {
            using PcFloppyDriver driver = Mount(fatBits);
            driver.CreateDirectory("/SUB");

            Assert.That(driver.GetFileProperties("/SUB"), Is.Null);
            Assert.That(driver.GetFileProperties("/"), Is.Null);
        }

        /// <summary>
        /// Reading the top folder as a file, or setting file attributes on it, says there is no such file.
        /// </summary>
        /// <param name="fatBits">
        /// The FAT type.
        /// </param>
        [TestCase(12)]
        [TestCase(16)]
        [TestCase(32)]
        public void AsAFile_IsNotFound(int fatBits)
        {
            using PcFloppyDriver driver = Mount(fatBits);
            Dictionary<string, object> changes = new Dictionary<string, object> { { PcFloppyDriver.HiddenKey, true } };

            Assert.Throws<FileNotFoundException>(() => driver.ReadFile("/"));
            Assert.Throws<FileNotFoundException>(() => driver.SetFileProperties("/", changes));
        }

        /// <summary>
        /// Writing to the top folder is still refused as a bad argument: it names no file.
        /// </summary>
        /// <param name="fatBits">
        /// The FAT type.
        /// </param>
        [TestCase(12)]
        [TestCase(16)]
        [TestCase(32)]
        public void WritingToIt_IsStillABadArgument(int fatBits)
        {
            using PcFloppyDriver driver = Mount(fatBits);

            Assert.Throws<ArgumentException>(() => driver.WriteFile("/", new byte[] { 1 }));
        }
    }
}
