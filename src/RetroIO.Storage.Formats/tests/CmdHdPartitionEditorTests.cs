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
using static RetroIO.Storage.Formats.Tests.CbmTestDisk;
using static RetroIO.Storage.Formats.Tests.CmdHdTests;
using static RetroIO.Storage.Formats.Tests.PartitionPlans;

namespace RetroIO.Storage.Formats.Tests
{
    /// <summary>
    /// Changing the partitions of a CMD hard disk, and making a new one.
    /// </summary>
    /// <remarks>
    /// The disk of <see cref="CmdHdTests"/> has 1 NATIVE, 2 EMU81, 3 EMU41, 4 EMU71, 5 OTHER, a foreign one, and 6, a second NATIVE
    /// that is not formatted. They fill the disk.
    /// </remarks>
    [TestFixture]
    [Category("CBM")]
    public sealed class CmdHdPartitionEditorTests
    {
        private const long Sector = 512;
        private const long Track = 128 * Sector;
        private static readonly Dictionary<string, string> NoOptions = new Dictionary<string, string>();

        [Test]
        public void DeletedPartition_GivesItsRoom_AndTheOthersMoveWithTheirFiles()
        {
            using MemoryStream stream = Disk();
            using CmdHdDriver driver = Mount(stream);
            Fill(driver);
            PartitionTableDescription table = driver.ReadPartitionTable()!;
            Assert.That(table.WhyNotChangeable, Is.Empty);
            PartitionPlan plan = Plan(table, Same(table, 1), Same(table, 3, "name", "RENAMED"), Same(table, 4), Same(table, 5), Same(table, 6));
            PartitionCheck check = driver.CheckPartitions(plan);
            Assert.That(check.Problems, Is.Empty);
            Assert.That(check.LosesFiles, Is.EqualTo(new[] { 2 }));
            Assert.That(check.MovesFiles, Is.EqualTo(new[] { 3, 4, 5, 6 }));
            Assert.That(check.Numbers, Is.EqualTo(new[] { 1, 3, 4, 5, 6 }));
            Assert.That(check.MustBeFormatted, Is.Empty);

            Reports reports = new Reports();
            driver.WritePartitions(plan, reports);
            Assert.That(reports.Values, Is.Ordered.And.Not.Empty);
            Assert.That(reports.Values[reports.Values.Count - 1], Is.EqualTo(1.0));
            Assert.That(Names(driver, "/"), Is.EqualTo("NATIVE RENAMED EMU71 OTHER NATIVE (6)"));
            using CmdHdDriver again = Mount(ToStream(stream.ToArray()));
            Assert.That(again.ReadFile("/NATIVE/FOLDER/F"), Is.EqualTo(Content(1, 90000)));
            Assert.That(again.ReadFile("/RENAMED/F"), Is.EqualTo(Content(3, 9000)));
            Assert.That(again.ReadFile("/EMU71/F"), Is.EqualTo(Content(4, 9000)));
            table = again.ReadPartitionTable()!;
            PartitionPiece free = table.Pieces[table.Pieces.Count - 1];
            Assert.That(free.Number, Is.Zero);
            Assert.That(free.Size, Is.EqualTo(1600 * Sector));
            for (int i = 1; i < table.Pieces.Count; i++)
            {
                Assert.That(table.Pieces[i].Start, Is.EqualTo(table.Pieces[i - 1].Start + table.Pieces[i - 1].Size), "no gaps");
            }
        }

        [Test]
        public void EveryKind_CanBeMade_FormattedAndUsed()
        {
            using MemoryStream stream = NewDisk("20");
            using CmdHdDriver driver = Mount(stream);
            driver.WriteFile("/NATIVE1/OLD", Content(1, 100));
            PartitionTableDescription table = driver.ReadPartitionTable()!;
            PartitionPiece free = table.Pieces[1];
            long at = free.Start;
            List<PlannedPartition> wanted = new List<PlannedPartition> { Same(table, 1) };
            string[] types = { "1541", "NATIVE", "1571", "1581" };
            for (int i = 0; i < types.Length; i++)
            {
                PartitionSizeRule rule = RuleOf(table, types[i]);
                wanted.Add(New(at, rule.Minimum, "name", "P" + types[i], "type", types[i]));
                at += rule.Minimum;
            }

            PartitionPlan plan = Plan(table, wanted.ToArray());
            PartitionCheck check = driver.CheckPartitions(plan);
            Assert.That(check.Problems, Is.Empty);
            Assert.That(check.MustBeFormatted, Is.EqualTo(new[] { 1, 2, 3, 4 }));
            Reports reports = new Reports();
            driver.WritePartitions(plan, reports);
            Assert.That(reports.Values, Is.Empty, "nothing moves");
            for (int i = 0; i < types.Length; i++)
            {
                string root = "/P" + types[i];
                Assert.That(driver.CapabilitiesAt(root), Is.EqualTo(DriverCapabilities.Format));
                driver.FormatPartition(check.Numbers[i + 1], NoOptions);
                Assert.That(driver.CapabilitiesAt(root).HasFlag(DriverCapabilities.CreateDirectory), Is.EqualTo(types[i] == "NATIVE"));
                driver.WriteFile(root + "/F", Content(i, 30000));
            }

            using CmdHdDriver again = Mount(ToStream(stream.ToArray()));
            for (int i = 0; i < types.Length; i++)
            {
                Assert.That(again.ReadFile("/P" + types[i] + "/F"), Is.EqualTo(Content(i, 30000)));
            }

            Assert.That(again.ReadFile("/NATIVE1/OLD"), Is.EqualTo(Content(1, 100)));
        }

        [Test]
        public void WrongPlans_AreRefused_AndNothingIsWritten()
        {
            using MemoryStream stream = NewDisk("20");
            using CmdHdDriver driver = Mount(stream);
            byte[] before = stream.ToArray();
            PartitionTableDescription table = driver.ReadPartitionTable()!;
            PlannedPartition[] kept = { Same(table, 1) };
            long free = table.Pieces[1].Start;
            Refuse(driver, table, kept, New(free, 1601 * Sector, "name", "A", "type", "1581"), PartitionProblem.SizeSetting);
            Refuse(driver, table, kept, New(free, Track + Sector, "name", "A"), PartitionProblem.SizeSetting);
            Refuse(driver, table, kept, New(free, 0, "name", "A"), PartitionProblem.SizeSetting);
            Refuse(driver, table, kept, New(0, Track, "name", "A"), PartitionProblem.StartSetting); // the system partition
            Refuse(driver, table, kept, New(free - Track, Track, "name", "A"), PartitionProblem.StartSetting);
            Refuse(driver, table, kept, New(free, Track, "name", "native1"), "name");
            Refuse(driver, table, kept, New(free, Track, "name", "A", "type", "FOREIGN"), "type");
            Assert.Throws<ArgumentException>(() => driver.FormatPartition(0, NoOptions), "the system partition");
            Assert.Throws<ArgumentException>(() => driver.FormatPartition(2, NoOptions));
            Assert.That(stream.ToArray().AsSpan().SequenceEqual(before), Is.True);

            using CmdHdDriver full = Mount(Disk());
            Assert.Throws<IOException>(() => full.FormatPartition(5, NoOptions), "a foreign partition");
            using CmdHdDriver locked = new CmdHdDriver();
            locked.Mount(Disk(), readOnly: true);
            Assert.That(locked.Capabilities & DriverCapabilities.AllChanges, Is.EqualTo(DriverCapabilities.None));
            Assert.Throws<IOException>(() => locked.WritePartitions(Plan(locked.ReadPartitionTable()!)));
        }

        // A partition that goes over the next one: nothing may be moved then.
        [Test]
        public void TableThatIsDamaged_IsNotChanged()
        {
            byte[] disk = Disk().ToArray();
            int second = SystemArea(disk) + 0x10000 + 2 * 32;
            disk[second + 30]++;
            byte[] before = (byte[])disk.Clone();
            using MemoryStream stream = ToStream(disk);
            using CmdHdDriver driver = Mount(stream);
            PartitionTableDescription table = driver.ReadPartitionTable()!;
            Assert.That(table.WhyNotChangeable, Does.Contain("Partition 2"));
            Assert.That(driver.CapabilitiesAt("/").HasFlag(DriverCapabilities.ChangePartitions), Is.False);
            Assert.Throws<IOException>(() => driver.WritePartitions(Plan(table, Same(table, 1))));
            Assert.That(stream.ToArray().AsSpan().SequenceEqual(before), Is.True);
        }

        // The drive selects a partition at power-on, and does not work when that one is not there.
        [Test]
        public void PartitionSelectedAtPowerOn_IsAlwaysOneThatExists()
        {
            using MemoryStream stream = Disk();
            using CmdHdDriver driver = Mount(stream);
            PartitionTableDescription table = driver.ReadPartitionTable()!;
            driver.WritePartitions(Plan(table, Same(table, 4), Same(table, 3)));
            int at = SystemArea(stream.ToArray()) + 0x5E2;
            Assert.That(stream.ToArray().AsSpan(at, 2).ToArray(), Is.EqualTo(new byte[] { 3, 3 }));
            table = driver.ReadPartitionTable()!;
            driver.WritePartitions(Plan(table));
            table = driver.ReadPartitionTable()!;
            PlannedPartition[] two = { New(table.FirstByte, Track, "name", "A"), New(table.FirstByte + Track, Track, "name", "B") };
            Assert.That(driver.CheckPartitions(Plan(table, two)).Numbers, Is.EqualTo(new[] { 1, 2 }));
            driver.WritePartitions(Plan(table, two));
            Assert.That(stream.ToArray().AsSpan(at, 2).ToArray(), Is.EqualTo(new byte[] { 1, 1 }));
        }

        // The power goes at every write in turn. EMU81 overlaps itself when it moves, so only that one may be damaged.
        [Test]
        public void WritingThatStopsHalfway_KeepsThePartitionsThatDoNotOverlapThemselves()
        {
            byte[] filled;
            using (MemoryStream stream = Disk())
            {
                using CmdHdDriver driver = Mount(stream);
                Fill(driver);
                filled = stream.ToArray();
            }

            int written = 0;
            bool done = false;
            while (!done)
            {
                byte[] disk = (byte[])filled.Clone();
                try
                {
                    using CmdHdDriver driver = new CmdHdDriver();
                    driver.Mount(new StoppingStream(disk, written), readOnly: false);
                    PartitionTableDescription table = driver.ReadPartitionTable()!;
                    driver.WritePartitions(Plan(table, Same(table, 2), Same(table, 3), Same(table, 4), New(Same(table, 1).Start, Track, "name", "NEW")));
                    done = true;
                }
                catch (EndOfStreamException)
                {
                }

                using CmdHdDriver after = Mount(ToStream(disk));
                Assert.That(after.ReadPartitionTable()!.WhyNotChangeable, Is.Empty, "after " + written + " writes");
                Assert.That(after.ReadFile("/EMU41/F"), Is.EqualTo(Content(3, 9000)), "after " + written + " writes");
                Assert.That(after.ReadFile("/EMU71/F"), Is.EqualTo(Content(4, 9000)), "after " + written + " writes");
                if (done)
                {
                    Assert.That(after.ReadFile("/EMU81/F"), Is.EqualTo(Content(2, 9000)));
                    Assert.That(after.CapabilitiesAt("/NEW"), Is.EqualTo(DriverCapabilities.Format));
                }

                written++;
            }

            Assert.That(written, Is.GreaterThan(32 * 5), "the table of 32 blocks, five times, and what is between");
        }

        // The bytes CREATE SYS of CMD's utilities disk gives a disk of this size, as read in its BASIC program.
        [Test]
        public void NewDisk_HasTheTablesOfCreateSys()
        {
            byte[] disk = NewDisk("20").ToArray();
            Assert.That(disk, Has.Length.EqualTo(20 * 1024 * 1024));
            int system = SystemArea(disk);
            Assert.That(system, Is.EqualTo(384 * 512));
            Assert.That(disk.AsSpan(system + 0x5E0, 16).ToArray(), Is.EqualTo(new byte[] { 0, 12, 1, 1, 12, 0x80, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0 }));
            Assert.That(new[] { disk[system + 0x500], disk[system + 0x501], disk[system + 0x539], disk[system + 0x571], disk[system + 0x5A9], disk[system + 0x5DF] }, Is.EqualTo(new byte[] { 0, 0xFF, 0, 0xA0, 0, 0xFF }), "40960 sectors");
            byte[] first = { 1, 1, 0xFF, 0, 0, (byte)'S', (byte)'Y', (byte)'S', (byte)'T', (byte)'E', (byte)'M' };
            Assert.That(disk.AsSpan(system + 0x10000, first.Length).ToArray(), Is.EqualTo(first));
            Assert.That(disk.AsSpan(system + 0x10000 + 21, 11).ToArray(), Is.EqualTo(new byte[] { 0, 1, 0x80, 0, 0, 0, 0, 0, 0, 0, 0x90 }));
            Assert.That(disk.AsSpan(system + 0x10000 + 31 * 256, 2).ToArray(), Is.EqualTo(new byte[] { 0, 0xFF }));
            using CmdHdDriver driver = Mount(ToStream(disk));
            Assert.That(driver.ReadPartitionTable()!.Pieces[0].Size, Is.EqualTo(255 * Track), "the largest there is");
        }

        /// <summary>
        /// c1541 selects the partitions by number, formats them to the same bytes, and reads and writes files in them.
        /// </summary>
        [Test]
        public void C1541_UsesThePartitions()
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
                using MemoryStream stream = NewDisk("4");
                using CmdHdDriver driver = Mount(stream);
                PartitionTableDescription table = driver.ReadPartitionTable()!;
                driver.WritePartitions(Plan(table, New(table.FirstByte, 9 * Track, "name", "BIG"), New(table.FirstByte + 9 * Track, 342 * Sector, "name", "OLD", "type", "1541"), New(table.FirstByte + 20 * Track, 1600 * Sector, "name", "EMU", "type", "1581")));
                Dictionary<string, string> options = new Dictionary<string, string> { { "diskName", "FRESH" }, { "diskId", "HD" } };
                driver.FormatPartition(1, options);
                driver.FormatPartition(3, options);
                byte[] made = stream.ToArray();
                string path = Path.Combine(folder, "disk.dhd");
                File.WriteAllBytes(path, made);
                OutsideProgram.RunC1541(c1541, folder, "attach disk.dhd", "@ \"cp1\"", "@ \"n:fresh,hd\"", "@ \"cp3\"", "@ \"n:fresh,hd\"");
                Assert.That(File.ReadAllBytes(path).AsSpan().SequenceEqual(made), Is.True, "c1541 formats to the same bytes");

                driver.FormatPartition(2, options);
                driver.WriteFile("/EMU/OURS", Content(5, 50000));
                table = driver.ReadPartitionTable()!;
                driver.WritePartitions(Plan(table, Same(table, 1), Same(table, 3)));
                File.WriteAllBytes(path, stream.ToArray());
                File.WriteAllBytes(Path.Combine(folder, "theirs"), Content(6, 90000));
                string text = OutsideProgram.RunC1541(c1541, folder, "attach disk.dhd", "@ \"cp3\"", "read ours ours", "@ \"cp1\"", "write theirs theirs", "dir");
                Assert.That(File.ReadAllBytes(Path.Combine(folder, "ours")), Is.EqualTo(Content(5, 50000)), text);
                using CmdHdDriver after = Mount(ToStream(File.ReadAllBytes(path)));
                Assert.That(after.ReadFile("/BIG/THEIRS"), Is.EqualTo(Content(6, 90000)), text);
            }
            finally
            {
                Directory.Delete(folder, recursive: true);
            }
        }

        /// <summary>
        /// A copy in memory of a disk that HD-TOOLS and HD DOS 1.92 wrote. The disk holds CMD software and is not in the repository.
        /// </summary>
        [Test]
        public void DiskMadeByHdDos_IsChanged_AndItsSystemStays()
        {
            string path = Path.Combine(Environment.GetEnvironmentVariable("CMDHD_IMAGES") ?? string.Empty, "saved-hd20.dhd");
            if (!File.Exists(path))
            {
                Assert.Ignore("Set CMDHD_IMAGES to the folder with saved-hd20.dhd to run this test");
            }

            using MemoryStream stream = ToStream(File.ReadAllBytes(path));
            byte[] before = stream.ToArray();
            using CmdHdDriver driver = Mount(stream);
            byte[] hello = driver.ReadFile("/EMU1581/HELLO81");
            PartitionTableDescription table = driver.ReadPartitionTable()!;
            Assert.That(table.WhyNotChangeable, Is.Empty);
            Assert.That(table.Pieces[2].Size, Is.EqualTo((77070 - 256 - 3200) * 256L), "HD-TOOLS showed 77070 blocks before both were made");
            driver.WritePartitions(Plan(table, Same(table, 2)));
            Assert.That(driver.ReadFile("/EMU1581/HELLO81"), Is.EqualTo(hello));
            byte[] after = stream.ToArray();
            int system = SystemArea(before);
            Assert.That(after.AsSpan(0, system + 0x10000 + 32).SequenceEqual(before.AsSpan(0, system + 0x10000 + 32)), Is.True, "HD DOS, the settings and the system partition");
        }

        private static MemoryStream NewDisk(string megabytes)
        {
            MemoryStream stream = new MemoryStream();
            new CmdHdDriverProvider().CreateBlank("cmd-hd", new Dictionary<string, string> { { "sizeMegabytes", megabytes } }, stream);
            return stream;
        }

        private static void Fill(CmdHdDriver driver)
        {
            driver.CreateDirectory("/NATIVE/FOLDER");
            driver.WriteFile("/NATIVE/FOLDER/F", Content(1, 90000));
            driver.WriteFile("/EMU81/F", Content(2, 9000));
            driver.WriteFile("/EMU41/F", Content(3, 9000));
            driver.WriteFile("/EMU71/F", Content(4, 9000));
        }

        private static PartitionSizeRule RuleOf(PartitionTableDescription table, string type)
        {
            for (int i = 0; i < table.SizeRules.Count; i++)
            {
                if (table.SizeRules[i].Value == type)
                {
                    return table.SizeRules[i];
                }
            }

            throw new ArgumentException("no rule for " + type);
        }

        private static int SystemArea(byte[] disk)
        {
            for (int at = 0; at < disk.Length; at += 65536)
            {
                if (disk.AsSpan(at + 0x5F0, 6).SequenceEqual("CMD HD"u8))
                {
                    return at;
                }
            }

            throw new InvalidDataException("no system area");
        }

        // Keeps what is reported at once; Progress of .NET would do it later, on another thread.
        private sealed class Reports : IProgress<double>
        {
            public List<double> Values { get; } = new List<double>();

            public void Report(double value) => Values.Add(value);
        }
    }
}
