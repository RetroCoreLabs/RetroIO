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
using static RetroIO.Storage.Formats.Tests.CbmPartitionTests;
using static RetroIO.Storage.Formats.Tests.CbmTestDisk;
using static RetroIO.Storage.Formats.Tests.PartitionPlans;

namespace RetroIO.Storage.Formats.Tests
{
    /// <summary>
    /// Changing the partitions of a 1581 disk.
    /// </summary>
    [TestFixture]
    public sealed class CbmPartitionEditorTests
    {
        private const long Track = 40 * 256;
        private static readonly Dictionary<string, string> NoOptions = new Dictionary<string, string>();

        [Test]
        public void PartitionsAreMadeBesideTheFiles_AndTakeFilesOfTheirOwn()
        {
            using MemoryStream stream = Blank();
            using CommodoreDiskDriver driver = Mount(stream);
            driver.WriteFile("/ROOT", Content(1, 30000)); // 119 blocks, tracks 1 to 3
            int free = Free(driver);
            PartitionTableDescription table = driver.ReadPartitionTable()!;
            Assert.That(table.WhyNotChangeable, Is.Empty);
            Assert.That(Show(table), Is.EqualTo("taken 1-3, free 4-39, taken 40-40, free 41-80"));

            PartitionPlan plan = Plan(table, New(41 * Track - Track, 40 * Track, "name", "big"), New(9 * Track, 3 * Track, "name", "SMALL ONE"));
            PartitionCheck check = driver.CheckPartitions(plan);
            Assert.That(check.Problems, Is.Empty);
            Assert.That(check.MustBeFormatted, Is.EqualTo(new[] { 0, 1 }));
            Assert.That(check.LosesFiles, Is.Empty);
            driver.WritePartitions(plan);
            Assert.That(Free(driver), Is.EqualTo(free - 43 * 40));
            Assert.That(Show(driver.ReadPartitionTable()!), Is.EqualTo("taken 1-3, free 4-9, 2 SMALL ONE 10-12, free 13-39, taken 40-40, 1 BIG 41-80"));
            Assert.That(driver.CapabilitiesAt("/BIG"), Is.EqualTo(DriverCapabilities.Format), "not formatted");
            Assert.Throws<IOException>(() => driver.ListDirectory("/BIG"));

            driver.FormatPartition(1, new Dictionary<string, string> { { "diskName", "FIRST" }, { "diskId", "AB" } });
            driver.FormatPartition(2, NoOptions);
            Assert.That(driver.CapabilitiesAt("/BIG").HasFlag(DriverCapabilities.Format | DriverCapabilities.Write), Is.True);
            driver.WriteFile("/BIG/A", Content(2, 200000));
            driver.WriteFile("/SMALL ONE/A", Content(3, 20000));
            using CommodoreDiskDriver again = Mount(ToStream(stream.ToArray()));
            Assert.That(again.ReadFile("/ROOT"), Is.EqualTo(Content(1, 30000)));
            Assert.That(again.ReadFile("/BIG/A"), Is.EqualTo(Content(2, 200000)));
            Assert.That(again.ReadFile("/SMALL ONE/A"), Is.EqualTo(Content(3, 20000)));
        }

        // The first free room of an empty disk. Its directory is on track 1, as in a native partition of a CMD hard disk.
        [TestCase(3)]
        [TestCase(39)]
        public void PartitionFromTrack1_IsA1581Partition(int tracks)
        {
            using MemoryStream stream = Blank();
            using CommodoreDiskDriver driver = Mount(stream);
            PartitionTableDescription table = driver.ReadPartitionTable()!;
            driver.WritePartitions(Plan(table, New(0, tracks * Track, "name", "WORK")));
            Assert.That(driver.CapabilitiesAt("/WORK"), Is.EqualTo(DriverCapabilities.Format));
            driver.FormatPartition(1, NoOptions);
            Assert.That(driver.CapabilitiesAt("/WORK").HasFlag(DriverCapabilities.CreateDirectory), Is.EqualTo(driver.CapabilitiesAt("/").HasFlag(DriverCapabilities.CreateDirectory)));
            driver.WriteFile("/WORK/A", Content(1, 10000));
            driver.WriteFile("/WORK/B", Content(2, 3000));
            driver.DeleteFile("/WORK/A");
            driver.WriteFile("/ROOT", Content(3, 20000));
            using CommodoreDiskDriver again = Mount(ToStream(stream.ToArray()));
            Assert.That(again.ReadFile("/WORK/B"), Is.EqualTo(Content(2, 3000)));
            Assert.That(again.ReadFile("/ROOT"), Is.EqualTo(Content(3, 20000)));
        }

        [Test]
        public void DeletingEveryPartition_GivesTheDiskBackAsItWas()
        {
            using MemoryStream stream = Blank();
            using CommodoreDiskDriver driver = Mount(stream);
            driver.WriteFile("/ROOT", Content(1, 3000));
            byte[] before = stream.ToArray();
            PartitionTableDescription table = driver.ReadPartitionTable()!;
            driver.WritePartitions(Plan(table, New(4 * Track, 5 * Track, "name", "ONE"), New(50 * Track, 5 * Track, "name", "TWO")));
            table = driver.ReadPartitionTable()!;
            Assert.That(driver.CheckPartitions(Plan(table)).LosesFiles, Is.EqualTo(new[] { 1, 2 }));
            driver.WritePartitions(Plan(table));
            byte[] after = stream.ToArray();
            Assert.That(after.AsSpan(Offset(40, 0), 3 * 256).SequenceEqual(before.AsSpan(Offset(40, 0), 3 * 256)), Is.True, "header and BAM");
            Assert.That(Names(driver, "/"), Is.EqualTo("ROOT"));
            Assert.That(driver.ReadFile("/ROOT"), Is.EqualTo(Content(1, 3000)));
        }

        [Test]
        public void RenamedPartition_KeepsItsFiles_ItsLock_AndThePartitionInside()
        {
            using MemoryStream stream = DiskWithPartition(10, 20);
            byte[] image = stream.GetBuffer();
            image[Offset(40, 3) + 2] |= 0x40; // locked
            AddPartition(image, 10, "INNER", 15, 5);
            using CommodoreDiskDriver driver = Mount(stream);
            driver.WriteFile("/SUB/INNER/F", Content(4, 5000));
            PartitionTableDescription table = driver.ReadPartitionTable()!;
            PartitionPlan plan = Plan(table, Same(table, 1, "name", "NEW NAME"));
            Assert.That(driver.CheckPartitions(plan).LosesFiles, Is.Empty);
            driver.WritePartitions(plan);
            Assert.That(driver.ReadFile("/NEW NAME/INNER/F"), Is.EqualTo(Content(4, 5000)));
            Assert.That(stream.ToArray()[Offset(40, 3) + 2], Is.EqualTo(0xC5));
        }

        // A smaller partition gets its place back to the disk, and the old files must not show in it.
        [Test]
        public void ResizedPartition_MustBeFormatted_AndGivesRoomBack()
        {
            using CommodoreDiskDriver driver = Mount(DiskWithPartition(10, 20));
            driver.WriteFile("/SUB/F", Content(4, 5000));
            int free = Free(driver);
            PartitionTableDescription table = driver.ReadPartitionTable()!;
            PartitionPlan plan = Plan(table, new PlannedPartition { Number = 1, Start = 9 * Track, Size = 10 * Track });
            Assert.That(driver.CheckPartitions(plan).LosesFiles, Is.EqualTo(new[] { 1 }));
            driver.WritePartitions(plan);
            Assert.That(driver.ReadPartitionTable()!.Pieces[1].HasFileSystem, Is.False);
            Assert.That(Free(driver), Is.EqualTo(free + 400));
            driver.FormatPartition(1, NoOptions);
            Assert.That(driver.ListDirectory("/SUB"), Is.Empty);
        }

        [Test]
        public void WrongPlans_AreRefused_AndNothingIsWritten()
        {
            using MemoryStream stream = DiskWithPartition(10, 20);
            using CommodoreDiskDriver driver = Mount(stream);
            driver.WriteFile("/ROOT", Content(1, 3000));
            byte[] before = stream.ToArray();
            PartitionTableDescription table = driver.ReadPartitionTable()!;
            PlannedPartition[] kept = { Same(table, 1) };
            Refuse(driver, table, kept, New(0, 4 * Track, "name", "A"), PartitionProblem.StartSetting); // the file
            Refuse(driver, table, kept, New(37 * Track, 5 * Track, "name", "A"), PartitionProblem.StartSetting); // the directory
            Refuse(driver, table, kept, New(28 * Track, 5 * Track, "name", "A"), PartitionProblem.StartSetting); // the other partition
            Refuse(driver, table, kept, New(50 * Track + 256, 5 * Track, "name", "A"), PartitionProblem.StartSetting);
            Refuse(driver, table, kept, New(50 * Track, 2 * Track, "name", "A"), PartitionProblem.SizeSetting);
            Refuse(driver, table, kept, New(78 * Track, 3 * Track, "name", "A"), PartitionProblem.SizeSetting);
            Refuse(driver, table, kept, New(50 * Track, 5 * Track, "name", "root"), "name");
            Refuse(driver, table, kept, New(50 * Track, 5 * Track, "name", "sub"), "name");
            Refuse(driver, table, kept, New(50 * Track, 5 * Track, "name", "A/B"), "name");
            Refuse(driver, table, kept, New(50 * Track, 5 * Track, "name", " A"), "name");
            Refuse(driver, table, kept, New(50 * Track, 5 * Track, "name", "SEVENTEEN LETTERS"), "name");
            Assert.Throws<ArgumentException>(() => driver.FormatPartition(2, NoOptions));
            Assert.Throws<ArgumentException>(() => driver.FormatPartition(1, new Dictionary<string, string> { { "diskId", "ABC" } }));
            Assert.That(stream.ToArray().AsSpan().SequenceEqual(before), Is.True);

            driver.WriteFile("/LATER", new byte[1]);
            Assert.Throws<IOException>(() => driver.WritePartitions(Plan(table, kept)), "the disk was changed since");
        }

        // The numbers follow the plan, and the directory grows when the files fill it.
        [Test]
        public void TheMostPartitions_InAnyOrder_BesideManyFiles()
        {
            using CommodoreDiskDriver driver = Mount(Blank());
            for (int i = 0; i < 15; i++)
            {
                driver.WriteFile("/F" + i, new byte[] { (byte)i });
            }

            driver.DeleteFile("/F3");
            PartitionTableDescription table = driver.ReadPartitionTable()!;
            Assert.That(table.MaximumPartitions, Is.EqualTo(26));
            List<PlannedPartition> wanted = new List<PlannedPartition>();
            for (int i = 0; i < 25; i++)
            {
                wanted.Add(New((i < 12 ? 1 + 3 * i : 40 + 3 * (i - 12)) * Track, 3 * Track, "name", "P" + i));
            }

            driver.WritePartitions(Plan(table, wanted.ToArray()));
            for (int i = 0; i < 25; i++)
            {
                driver.FormatPartition(i + 1, NoOptions);
                driver.WriteFile("/P" + i + "/X", Content(i, 1000));
            }

            // Turned round, one less, and one renamed.
            table = driver.ReadPartitionTable()!;
            wanted.Clear();
            for (int i = 25; i > 1; i--)
            {
                wanted.Add(i == 7 ? Same(table, i, "name", "SEVEN") : Same(table, i));
            }

            driver.WritePartitions(Plan(table, wanted.ToArray()));
            table = driver.ReadPartitionTable()!;
            Assert.That(table.WhyNotChangeable, Is.Empty);
            for (int i = 25; i > 1; i--)
            {
                string name = i == 7 ? "SEVEN" : "P" + (i - 1);
                Assert.That(PartitionPlanChecker.Find(table, 26 - i)!.Settings["name"], Is.EqualTo(name));
                Assert.That(driver.ReadFile("/" + name + "/X"), Is.EqualTo(Content(i - 1, 1000)));
            }

            for (int i = 0; i < 15; i++)
            {
                Assert.That(driver.GetMetadata("/F" + i), i == 3 ? Is.Null : Is.Not.Null);
            }
        }

        // Partitions the drive makes but does not open, and one that goes over the directory.
        [Test]
        public void OddPartition_IsKept_AndAnImpossibleOneStopsEveryChange()
        {
            byte[] image = Blank().ToArray();
            int entry = Offset(40, 3) + 2;
            byte[] odd = { 0x85, 20, 7, (byte)'O', (byte)'D', (byte)'D' };
            odd.CopyTo(image, entry);
            image.AsSpan(entry + 6, 13).Fill(0xA0);
            image[entry + 28] = 50;
            using MemoryStream stream = ToStream(image);
            using CommodoreDiskDriver driver = Mount(stream);
            PartitionTableDescription table = driver.ReadPartitionTable()!;
            PartitionPiece piece = PartitionPlanChecker.Find(table, 1)!;
            Assert.That(piece.Start, Is.EqualTo(19 * Track + 7 * 256));
            Assert.That(piece.Size, Is.EqualTo(50 * 256));
            Assert.That(piece.CanFormat, Is.False);
            Assert.Throws<IOException>(() => driver.FormatPartition(1, NoOptions));
            driver.WritePartitions(Plan(table, Same(table, 1), New(50 * Track, 3 * Track, "name", "NEW")));
            Assert.That(stream.ToArray().AsSpan(entry, 30).SequenceEqual(image.AsSpan(entry, 30)), Is.True);

            image[entry + 1] = 39;
            byte[] before = (byte[])image.Clone();
            using MemoryStream wrong = ToStream(image);
            using CommodoreDiskDriver damaged = Mount(wrong);
            table = damaged.ReadPartitionTable()!;
            Assert.That(table.WhyNotChangeable, Does.Contain("ODD"));
            Assert.That(damaged.Capabilities.HasFlag(DriverCapabilities.ChangePartitions), Is.False);
            Assert.Throws<IOException>(() => damaged.WritePartitions(Plan(table)));
            Assert.That(wrong.ToArray().AsSpan().SequenceEqual(before), Is.True);
        }

        [Test]
        public void WhatIsOffered_FollowsTheDisk()
        {
            using CommodoreDiskDriver driver = Mount(DiskWithPartition(10, 20));
            Assert.That(driver.CapabilitiesAt("/").HasFlag(DriverCapabilities.ChangePartitions), Is.True);
            Assert.That(driver.CapabilitiesAt("/").HasFlag(DriverCapabilities.Format), Is.False);
            Assert.That(driver.CapabilitiesAt("/SUB").HasFlag(DriverCapabilities.Format), Is.True);
            Assert.That(driver.CapabilitiesAt("/SUB").HasFlag(DriverCapabilities.ChangePartitions), Is.False);

            using CommodoreDiskDriver locked = new CommodoreDiskDriver();
            locked.Mount(DiskWithPartition(10, 20), true);
            PartitionTableDescription table = locked.ReadPartitionTable()!;
            Assert.That(locked.CapabilitiesAt("/SUB") & DriverCapabilities.AllChanges, Is.EqualTo(DriverCapabilities.None));
            Assert.Throws<IOException>(() => locked.WritePartitions(Plan(table)));
            Assert.Throws<IOException>(() => locked.FormatPartition(1, NoOptions));

            using CommodoreDiskDriver d64 = Mount(ToStream(CbmImageFactory.CreateBlank(CbmDiskType.D64, "TESTDISK", "01")));
            Assert.That(d64.ReadPartitionTable(), Is.Null);
            Assert.That(d64.Capabilities & (DriverCapabilities.ChangePartitions | DriverCapabilities.Format), Is.EqualTo(DriverCapabilities.None));
            Assert.Throws<IOException>(() => d64.FormatPartition(1, NoOptions));
        }

        // The power goes at every write in turn. What the plan keeps is still there, and no block it uses is free.
        [Test]
        public void WritingThatStopsHalfway_KeepsTheOtherPartitionsAndTheFiles()
        {
            int written = 0;
            bool done = false;
            while (!done)
            {
                byte[] disk = DiskWithPartition(10, 5).ToArray();
                using (CommodoreDiskDriver prepare = Mount(new MemoryStream(disk)))
                {
                    PartitionTableDescription first = prepare.ReadPartitionTable()!;
                    prepare.WritePartitions(Plan(first, Same(first, 1), New(50 * Track, 5 * Track, "name", "KEPT")));
                    prepare.FormatPartition(2, NoOptions);
                    prepare.WriteFile("/KEPT/F", new byte[] { 5, 6, 7 });
                    for (int i = 0; i < 6; i++)
                    {
                        prepare.WriteFile("/F" + i, new byte[] { (byte)i });
                    }
                }

                try
                {
                    using CommodoreDiskDriver driver = Mount(new StoppingStream(disk, written));
                    PartitionTableDescription table = driver.ReadPartitionTable()!;

                    // The new ones come before the kept one, which then has to move to the second sector.
                    driver.WritePartitions(Plan(table, New(20 * Track, 5 * Track, "name", "NEW"), New(30 * Track, 5 * Track, "name", "NEW2"), Same(table, 2)));
                    done = true;
                }
                catch (EndOfStreamException)
                {
                    // Closing the disk tries again to write what is left, and fails too.
                }

                using CommodoreDiskDriver after = Mount(new MemoryStream(disk));
                Assert.That(after.ReadFile("/KEPT/F"), Is.EqualTo(new byte[] { 5, 6, 7 }), "after " + written + " writes");
                Assert.That(after.ReadPartitionTable()!.WhyNotChangeable, Is.Empty);
                IReadOnlyList<PartitionPiece> pieces = after.ReadPartitionTable()!.Pieces;
                for (int i = 0; i < pieces.Count; i++)
                {
                    for (int track = (int)(pieces[i].Start / Track) + 1; pieces[i].Number != 0 && track <= (pieces[i].Start + pieces[i].Size) / Track; track++)
                    {
                        Assert.That(disk[Offset(40, track <= 40 ? 1 : 2) + 0x10 + (track - 1) % 40 * 6], Is.Zero, "blocks of track " + track + " after " + written + " writes");
                    }
                }

                for (int i = 0; i < 6; i++)
                {
                    Assert.That(after.ReadFile("/F" + i), Is.EqualTo(new byte[] { (byte)i }));
                }

                written++;
            }

            Assert.That(written, Is.EqualTo(7), "six writes: the two BAM sectors together, two directory sectors, the BAM again, and two old headers");
        }

        /// <summary>
        /// c1541 opens a partition that is made here, formats it to the same bytes, writes into it, and counts the same used
        /// blocks when it validates the disk.
        /// </summary>
        [TestCase(9, 6)]
        [TestCase(0, 3)]
        public void C1541_UsesThePartitions(int before, int tracks)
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
                string path = Path.Combine(folder, "part.d81");
                using MemoryStream stream = Blank();
                using (CommodoreDiskDriver driver = Mount(stream))
                {
                    if (before > 0)
                    {
                        driver.WriteFile("/ROOT", Content(1, 30000));
                    }

                    PartitionTableDescription table = driver.ReadPartitionTable()!;
                    driver.WritePartitions(Plan(table, New(before * Track, tracks * Track, "name", "LOW"), New(40 * Track, 40 * Track, "name", "HIGH")));
                    driver.FormatPartition(1, new Dictionary<string, string> { { "diskName", "LOW" }, { "diskId", "01" } });
                    driver.FormatPartition(2, new Dictionary<string, string> { { "diskName", "HIGH" }, { "diskId", "01" } });
                    File.WriteAllBytes(path, stream.ToArray());
                }

                byte[] made = stream.ToArray();
                OutsideProgram.RunC1541(c1541, folder, "attach part.d81", "validate");
                Assert.That(File.ReadAllBytes(path).AsSpan().SequenceEqual(made), Is.True, "validate finds nothing to correct");
                OutsideProgram.RunC1541(c1541, folder, "attach part.d81", "@ \"/0:low\"", "@ \"n0:low,01\"");
                OutsideProgram.RunC1541(c1541, folder, "attach part.d81", "@ \"/0:high\"", "@ \"n0:high,01\"");
                byte[] formatted = File.ReadAllBytes(path);
                for (int track = before + 1; track <= 41; track += 40 - before)
                {
                    Assert.That(formatted.AsSpan(Offset(track, 0), 4 * 256).SequenceEqual(made.AsSpan(Offset(track, 0), 4 * 256)), Is.True, "format of track " + track);
                }

                File.WriteAllBytes(Path.Combine(folder, "theirs.bin"), Content(7, 90000));
                string text = OutsideProgram.RunC1541(c1541, folder, "attach part.d81", "@ \"/0:high\"", "write theirs.bin theirs", "dir");
                File.WriteAllBytes(Path.Combine(folder, "small.bin"), Content(8, 9000));
                text += OutsideProgram.RunC1541(c1541, folder, "attach part.d81", "@ \"/0:low\"", "write small.bin small", "dir");
                using CommodoreDiskDriver after = Mount(ToStream(File.ReadAllBytes(path)));
                Assert.That(after.ReadFile("/HIGH/THEIRS"), Is.EqualTo(Content(7, 90000)), text);
                Assert.That(after.ReadFile("/LOW/SMALL"), Is.EqualTo(Content(8, 9000)), text);
                if (before > 0)
                {
                    Assert.That(after.ReadFile("/ROOT"), Is.EqualTo(Content(1, 30000)));
                }
            }
            finally
            {
                Directory.Delete(folder, recursive: true);
            }
        }

        private static MemoryStream Blank() => ToStream(CbmImageFactory.CreateBlank(CbmDiskType.D81, "TESTDISK", "01"));

        private static int Free(CommodoreDiskDriver driver)
        {
            driver.TryGetSpace(out long free, out _);
            return (int)(free / 256);
        }

        // The pieces with their tracks.
        private static string Show(PartitionTableDescription table)
        {
            string[] texts = new string[table.Pieces.Count];
            for (int i = 0; i < texts.Length; i++)
            {
                PartitionPiece piece = table.Pieces[i];
                string what = piece.Number != 0 ? piece.Number + " " + piece.Settings["name"] : piece.IsTaken ? "taken" : "free";
                texts[i] = what + " " + (piece.Start / Track + 1) + "-" + (piece.Start + piece.Size) / Track;
            }

            return string.Join(", ", texts);
        }
    }
}
