//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.IO;
using NUnit.Framework;
using RetroIO.Storage.Formats.Drivers;
using static RetroIO.Storage.Formats.Tests.CbmTestDisk;

namespace RetroIO.Storage.Formats.Tests
{
    /// <summary>
    /// A write that is refused must leave the disk as it was: no blocks lost and no file lost. Run on
    /// all three disk types, because each has its own block allocation map (BAM) code.
    /// </summary>
    [TestFixture]
    [Category("CBM")]
    public class CbmFailedWriteTests
    {
        /// <summary>
        /// The directory cannot leave its own track: 18 sectors on a 1541 or 1571 and 37 on a 1581
        /// (sectors 3-39), with 8 entries each.
        /// </summary>
        [TestCase(CbmDiskType.D64, 144)]
        [TestCase(CbmDiskType.D71, 144)]
        [TestCase(CbmDiskType.D81, 296)]
        public void DirectoryFull_IsRefused_AndLosesNoBlocks(CbmDiskType type, int maxFiles)
        {
            using MemoryStream stream = Blank(type);
            using CommodoreDiskDriver driver = Mount(stream);
            for (int i = 0; i < maxFiles; i++)
            {
                driver.WriteFile("/FILE" + i, Content(i, 10));
            }

            int free = FreeBlocks(driver);

            Assert.Throws<IOException>(() => driver.WriteFile("/ONEMORE", Content(1, 5 * DataPerBlock)));

            Assert.That(FreeBlocks(driver), Is.EqualTo(free), "a refused file keeps no blocks");
            Assert.That(driver.ListDirectory("/"), Has.Length.EqualTo(maxFiles));

            // Replacing a file needs no new entry, so it still works.
            byte[] replaced = Content(99, 3 * DataPerBlock);
            driver.WriteFile("/FILE7", replaced);
            Assert.That(driver.ReadFile("/FILE7"), Is.EqualTo(replaced));
            Assert.That(FreeBlocks(driver), Is.EqualTo(free - 2));
        }

        [TestCase(CbmDiskType.D64)]
        [TestCase(CbmDiskType.D71)]
        [TestCase(CbmDiskType.D81)]
        public void Replace_WithoutRoom_KeepsTheOldFile(CbmDiskType type)
        {
            const int OldBlocks = 10;
            const int LeftFree = 5;
            using MemoryStream stream = Blank(type);
            using CommodoreDiskDriver driver = Mount(stream);
            byte[] old = Content(1, OldBlocks * DataPerBlock);
            driver.WriteFile("/OLD", old);
            byte[] filler = Content(2, (FreeBlocks(driver) - LeftFree) * DataPerBlock);
            driver.WriteFile("/FILLER", filler);

            byte[] tooBig = Content(3, (OldBlocks + LeftFree + 1) * DataPerBlock);
            Assert.Throws<IOException>(() => driver.WriteFile("/OLD", tooBig));

            Assert.That(driver.ListDirectory("/"), Has.Length.EqualTo(2));
            Assert.That(driver.ReadFile("/OLD"), Is.EqualTo(old));
            Assert.That(FreeBlocks(driver), Is.EqualTo(LeftFree));

            // The old file's own blocks count as room, so one block less just fits.
            byte[] fits = Content(4, (OldBlocks + LeftFree) * DataPerBlock);
            driver.WriteFile("/OLD", fits);
            Assert.That(driver.ReadFile("/OLD"), Is.EqualTo(fits));
            Assert.That(driver.ReadFile("/FILLER"), Is.EqualTo(filler));
            Assert.That(FreeBlocks(driver), Is.Zero);
        }
    }
}
