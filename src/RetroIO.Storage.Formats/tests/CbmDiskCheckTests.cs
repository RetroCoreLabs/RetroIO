//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using NUnit.Framework;
using RetroIO.Storage.Core;
using RetroIO.Storage.Formats.Drivers;
using static RetroIO.Storage.Formats.Tests.CbmTestDisk;
using static RetroIO.Storage.Formats.Tests.PartitionPlans;

namespace RetroIO.Storage.Formats.Tests
{
    /// <summary>
    /// d64-fsck of the Python package "d64" looks over Commodore disks that were made and changed here: every chain of blocks, the
    /// map of free blocks, the directory and the side sectors of relative files.
    /// </summary>
    [TestFixture]
    [Category("Commodore")]
    public sealed class CbmDiskCheckTests
    {
        private string _fsck = string.Empty;
        private string _folder = string.Empty;

        [SetUp]
        public void Prepare()
        {
            _fsck = OutsideProgram.FromVariable("D64_FSCK");
            _folder = Directory.CreateTempSubdirectory("retroio-fsck").FullName;
        }

        [TearDown]
        public void Clean()
        {
            if (_folder.Length != 0)
            {
                Directory.Delete(_folder, recursive: true);
                _folder = string.Empty;
            }
        }

        // GEOS takes one block for the border of its desktop, and no file uses that block. d64-fsck does not know GEOS and names
        // it. Nothing else may be wrong.
        [TestCase("cbm-d64", "false", "")]
        [TestCase("cbm-d71", "false", "")]
        [TestCase("cbm-d81", "false", "")]
        [TestCase("cbm-d64", "true", "Track 19, sectors 8 marked allocated when unused")]
        [TestCase("cbm-d71", "true", "Track 19, sectors 6 marked allocated when unused")]
        [TestCase("cbm-d81", "true", "Track 40, sectors 19 marked allocated when unused")]
        public void DiskWithManyChanges_IsClean(string layout, string geos, string border)
        {
            byte[] blank = new CommodoreDiskDriverProvider().CreateBlank(layout, new Dictionary<string, string> { { "geos", geos } });
            Check(blank, "new", border);
            using MemoryStream stream = ToStream(blank);
            using CommodoreDiskDriver driver = Mount(stream);
            for (int i = 0; i < 60; i++)
            {
                driver.WriteFile(Name(i), Content(i, i * 90));
            }

            Check(stream.ToArray(), "60 files", border);
            for (int i = 0; i < 60; i += 3)
            {
                driver.DeleteFile(Name(i));
            }

            driver.WriteFile(Name(1), Content(100, 9000));
            driver.WriteFileWithProperties("/RELATIVE", Content(101, 200 * 100), CbmRelativeFileTests.Relative(100));
            Check(stream.ToArray(), "deleted, replaced and a relative file", border);
            driver.DeleteFile("/RELATIVE");
            driver.TryGetSpace(out long free, out _);
            driver.WriteFile("/LAST", Content(102, (int)(free / BlockSize) * DataPerBlock));
            Check(stream.ToArray(), "full", border);
        }

        [Test]
        public void DiskWithPartitions_IsClean()
        {
            using MemoryStream stream = Blank(CbmDiskType.D81);
            using CommodoreDiskDriver driver = Mount(stream);
            driver.WriteFile("/ROOT", Content(1, 30000));
            PartitionTableDescription table = driver.ReadPartitionTable()!;
            const long track = 40 * BlockSize;
            driver.WritePartitions(Plan(table, New(50 * track, 10 * track, "name", "WORK")));
            driver.FormatPartition(1, new Dictionary<string, string> { { "diskName", "WORK" }, { "diskId", "01" } });
            driver.WriteFile("/WORK/INSIDE", Content(2, 20000));
            Check(stream.ToArray(), "a partition with a file", string.Empty);
        }

        // Without this the tests above would also pass with a checker that finds nothing.
        [Test]
        public void DamagedDisk_IsNotClean()
        {
            using MemoryStream stream = Blank(CbmDiskType.D64);
            using CommodoreDiskDriver driver = Mount(stream);
            driver.WriteFile("/FILE", Content(1, 5000));
            byte[] disk = stream.ToArray();
            byte[] empty = Blank(CbmDiskType.D64).ToArray();
            Array.Copy(empty, 357 * BlockSize, disk, 357 * BlockSize, BlockSize); // the map of an empty disk
            OutsideProgram.Result result = Run(disk);
            Assert.That(result.ExitCode, Is.Not.Zero);
            Assert.That(result.Output, Does.Contain("ERROR"));
        }

        private static string Name(int number) => "/FILE" + number.ToString(CultureInfo.InvariantCulture);

        private void Check(byte[] disk, string when, string expected)
        {
            OutsideProgram.Result result = Run(disk);
            string text = when + ": " + result.Output + result.Error;
            Assert.That(result.ExitCode, Is.EqualTo(expected.Length == 0 ? 0 : 1), text);
            Assert.That(result.Output.Split("ERROR").Length - 1, Is.EqualTo(expected.Length == 0 ? 0 : 1), text);
            Assert.That(result.Output, Does.Contain(expected), text);
        }

        private OutsideProgram.Result Run(byte[] disk)
        {
            string extension = disk.Length switch { 174848 => ".d64", 349696 => ".d71", _ => ".d81" };
            File.WriteAllBytes(Path.Combine(_folder, "disk" + extension), disk);
            return OutsideProgram.Run(_fsck, _folder, "disk" + extension);
        }
    }
}
