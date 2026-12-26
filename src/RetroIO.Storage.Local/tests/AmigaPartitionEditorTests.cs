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
using RetroIO.Storage.Local.Drivers;

namespace RetroIO.Storage.Local.Tests
{
    /// <summary>
    /// Changing the partitions of an Amiga hard disk.
    /// </summary>
    [TestFixture]
    [Category("Amiga")]
    public sealed class AmigaPartitionEditorTests
    {
        private const int HandStep = 32 * 512; // a cylinder of the disk that AmigaHardDiskTests.Disk makes
        private static readonly Dictionary<string, string> NoOptions = new Dictionary<string, string>();

        [Test]
        public void OnePartition_BecomesThree_AndEachTakesFiles()
        {
            using MemoryStream stream = AmigaHardDiskTests.ToStream(NewDisk("40"));
            using AmigaHardDiskDriver driver = AmigaHardDiskTests.Mount(stream);
            driver.WriteFile("/DH0/old", new byte[] { 1 });
            PartitionTableDescription table = driver.ReadPartitionTable()!;
            Assert.That(table.WhyNotChangeable, Is.Empty);
            Assert.That(table.Pieces, Has.Count.EqualTo(1));
            Assert.That(table.Pieces[0].HasFileSystem && table.Pieces[0].CanFormat, Is.True);
            Assert.That(table.Pieces[0].Start, Is.EqualTo(table.FirstByte));
            Assert.That(table.Pieces[0].Start + table.Pieces[0].Size, Is.EqualTo(table.EndByte).And.EqualTo(stream.Length));

            long third = (table.EndByte - table.FirstByte) / table.Step / 3 * table.Step;
            PartitionPlan plan = Plan(
                table,
                new PlannedPartition { Number = 1, Start = table.FirstByte, Size = third },
                New(table.FirstByte + third, third, "Work", "DOS\\3"),
                New(table.FirstByte + 2 * third, third, "TEST", "DOS\\0"));
            PartitionCheck check = driver.CheckPartitions(plan);
            Assert.That(check.Problems, Is.Empty);
            Assert.That(check.LosesFiles, Is.EqualTo(new[] { 1 }));
            Assert.That(check.MustBeFormatted, Is.EqualTo(new[] { 0, 1, 2 }));
            Assert.That(driver.ReadFile("/DH0/old"), Is.EqualTo(new byte[] { 1 }), "a check writes nothing");

            driver.WritePartitions(plan);
            string[] names = { "DH0", "Work", "TEST" };
            for (int i = 0; i < names.Length; i++)
            {
                string root = "/" + names[i];
                Assert.That(driver.CapabilitiesAt(root), Is.EqualTo(DriverCapabilities.Format), "not formatted");
                Assert.Throws<IOException>(() => driver.ListDirectory(root));
                driver.FormatPartition(i + 1, new Dictionary<string, string> { { "diskName", "Disk" + i } });
                Assert.That(driver.ListDirectory(root), Is.Empty);
                driver.WriteFile(root + "/new", AmigaHardDiskTests.Content(i, 50000));
            }

            using AmigaHardDiskDriver again = AmigaHardDiskTests.Mount(AmigaHardDiskTests.ToStream(stream.ToArray()));
            for (int i = 0; i < names.Length; i++)
            {
                Assert.That(again.ReadFile("/" + names[i] + "/new"), Is.EqualTo(AmigaHardDiskTests.Content(i, 50000)));
            }

            PartitionTableDescription after = again.ReadPartitionTable()!;
            Assert.That(after.Pieces[0].Settings["bootable"], Is.EqualTo("true"), "what the plan does not name stays");
            Assert.That(after.Pieces[1].Settings["fileSystem"], Is.EqualTo("DOS\\3"));
            Assert.That(after.Pieces[1].Settings["bootable"], Is.EqualTo("false"));
        }

        [Test]
        public void RenameAndDelete_KeepTheOtherPartitions_AndWhatIsNotKnown()
        {
            byte[] disk = HandMadeDisk();
            byte[] fileSystem = disk.AsSpan(10 * 512, 3 * 512).ToArray();
            using MemoryStream stream = AmigaHardDiskTests.ToStream(disk);
            using AmigaHardDiskDriver driver = AmigaHardDiskTests.Mount(stream);
            driver.WriteFile("/WORK/kept", AmigaHardDiskTests.Content(7, 40000));
            PartitionTableDescription table = driver.ReadPartitionTable()!;
            Assert.That(table.Settings[1].Choices, Does.Contain("PFS\\3").And.Contain("ABC\\9"), "the types this disk brings");
            byte[] files = stream.ToArray().AsSpan(2 * HandStep).ToArray();

            // DH0 is deleted, WORK gets a name and a boot priority, and the two others stay. Two have the name DH0 on the disk.
            PartitionPlan plan = Plan(
                table,
                Same(table, 2, "deviceName", "GAMES", "bootPriority", "-5"),
                Same(table, 3),
                Same(table, 4));
            PartitionCheck check = driver.CheckPartitions(plan);
            Assert.That(check.Problems, Is.Empty);
            Assert.That(check.LosesFiles, Is.EqualTo(new[] { 1 }));
            Assert.That(check.MustBeFormatted, Is.Empty);
            driver.WritePartitions(plan);

            byte[] after = stream.ToArray();
            Assert.That(after.AsSpan(2 * HandStep).SequenceEqual(files), Is.True, "nothing in the partitions is touched");
            Assert.That(after.AsSpan(10 * 512, 3 * 512).SequenceEqual(fileSystem), Is.True, "the file system program");
            Assert.That(driver.ReadFile("/GAMES/kept"), Is.EqualTo(AmigaHardDiskTests.Content(7, 40000)));
            PartitionTableDescription now = driver.ReadPartitionTable()!;
            Assert.That(now.Pieces, Has.Count.EqualTo(4));
            Assert.That(now.Pieces[0].Number, Is.Zero, "the room DH0 had");
            Assert.That(now.Pieces[0].Size, Is.EqualTo(40 * HandStep));
            Assert.That(now.Pieces[1].Settings["bootPriority"], Is.EqualTo("-5"));

            // The first partition block is now that of WORK. The field that is not known here had a value.
            int first = after[31] + 256 * after[30];
            Assert.That(after[first * 512 + 60 + 40], Is.EqualTo(0xA5));
        }

        [Test]
        public void EveryPartition_CanBeDeleted_AndNewOnesMade()
        {
            using AmigaHardDiskDriver driver = AmigaHardDiskTests.Mount(AmigaHardDiskTests.ToStream(NewDisk("5")));
            driver.WriteFile("/DH0/old", new byte[] { 1 });
            PartitionTableDescription table = driver.ReadPartitionTable()!;
            PartitionPiece whole = table.Pieces[0];
            driver.WritePartitions(Plan(table));
            Assert.That(driver.ListDirectory("/"), Is.Empty);
            Assert.That(driver.CapabilitiesAt("/") & DriverCapabilities.AllChanges, Is.EqualTo(DriverCapabilities.ChangePartitions));

            table = driver.ReadPartitionTable()!;
            Assert.That(table.Pieces, Has.Count.EqualTo(1));
            Assert.That(table.Pieces[0].Number, Is.Zero);
            Assert.That(table.Pieces[0].Size, Is.EqualTo(whole.Size));
            driver.WritePartitions(Plan(table, New(whole.Start, whole.Size, "DH0", "DOS\\1")));
            Assert.That(driver.ReadPartitionTable()!.Pieces[0].HasFileSystem, Is.False, "the files of the old partition do not come back in a new one");
            driver.FormatPartition(1, NoOptions);
            Assert.That(driver.ListDirectory("/DH0"), Is.Empty);
        }

        [Test]
        public void WrongPlans_AreRefused_AndNothingIsWritten()
        {
            byte[] disk = HandMadeDisk();
            using MemoryStream stream = AmigaHardDiskTests.ToStream(disk);
            using AmigaHardDiskDriver driver = AmigaHardDiskTests.Mount(stream);
            PartitionTableDescription table = driver.ReadPartitionTable()!;
            PlannedPartition[] kept = { Same(table, 1), Same(table, 2), Same(table, 3) }; // the last partition gives its room
            long free = 200L * HandStep;
            Refuse(driver, table, kept, New(free + 512, HandStep, "NEW", "DOS\\1"), PartitionProblem.StartSetting);
            Refuse(driver, table, kept, New(0, HandStep, "NEW", "DOS\\1"), PartitionProblem.StartSetting);
            Refuse(driver, table, kept, New(300L * HandStep, HandStep, "NEW", "DOS\\1"), PartitionProblem.StartSetting);
            Refuse(driver, table, kept, New(199L * HandStep, 2 * HandStep, "NEW", "DOS\\1"), PartitionProblem.StartSetting);
            Refuse(driver, table, kept, New(free, 101L * HandStep, "NEW", "DOS\\1"), PartitionProblem.SizeSetting);
            Refuse(driver, table, kept, New(free, long.MaxValue / HandStep * HandStep, "NEW", "DOS\\1"), PartitionProblem.SizeSetting);
            Refuse(driver, table, kept, New(free, HandStep + 1, "NEW", "DOS\\1"), PartitionProblem.SizeSetting);
            Refuse(driver, table, kept, New(free, 0, "NEW", "DOS\\1"), PartitionProblem.SizeSetting);
            Refuse(driver, table, kept, New(free, -HandStep, "NEW", "DOS\\1"), PartitionProblem.SizeSetting);
            Refuse(driver, table, kept, New(free, HandStep, "work", "DOS\\1"), "deviceName");
            Refuse(driver, table, kept, New(free, HandStep, "A:B", "DOS\\1"), "deviceName");
            Refuse(driver, table, kept, New(free, HandStep, string.Empty, "DOS\\1"), "deviceName");
            Refuse(driver, table, kept, New(free, HandStep, "NEW", "NTFS"), "fileSystem");
            Refuse(driver, table, kept, new PlannedPartition { Start = free, Size = HandStep, Settings = new Dictionary<string, string> { { "bootPriority", "128" } } }, "bootPriority");
            Refuse(driver, table, kept, new PlannedPartition { Start = free, Size = HandStep, Settings = new Dictionary<string, string> { { "colour", "red" } } }, "colour");
            Refuse(driver, table, kept, Same(table, 1), string.Empty);
            Refuse(driver, table, kept, new PlannedPartition { Number = 9, Start = free, Size = HandStep }, string.Empty);

            PartitionPlan old = new PartitionPlan { Version = "another", Partitions = kept };
            Assert.That(driver.CheckPartitions(old).Problems[0].Index, Is.EqualTo(-1));
            Assert.Throws<IOException>(() => driver.WritePartitions(old));

            PlannedPartition[] many = new PlannedPartition[table.MaximumPartitions + 1];
            for (int i = 0; i < many.Length; i++)
            {
                many[i] = New((2L + i) * HandStep, HandStep, "P" + i, "DOS\\1");
            }

            Assert.Throws<ArgumentException>(() => driver.WritePartitions(Plan(table, many)));
            Assert.Throws<ArgumentException>(() => driver.FormatPartition(9, NoOptions));
            Assert.Throws<IOException>(() => driver.FormatPartition(3, NoOptions), "PFS is not made here");
            Assert.Throws<ArgumentException>(() => driver.FormatPartition(1, new Dictionary<string, string> { { "diskName", "a:b" } }));
            Assert.That(stream.ToArray().AsSpan().SequenceEqual(disk), Is.True);
        }

        [Test]
        public void ManyChangesOneAfterTheOther_DoNotUseUpTheTable()
        {
            using AmigaHardDiskDriver driver = AmigaHardDiskTests.Mount(AmigaHardDiskTests.ToStream(HandMadeDisk()));
            int room = driver.ReadPartitionTable()!.MaximumPartitions;
            for (int i = 0; i < 100; i++)
            {
                PartitionTableDescription table = driver.ReadPartitionTable()!;
                driver.WritePartitions(Plan(table, Same(table, 1), Same(table, 2, "deviceName", "W" + i), Same(table, 3), Same(table, 4)));
            }

            Assert.That(driver.ReadPartitionTable()!.MaximumPartitions, Is.EqualTo(room));
            Assert.That(driver.ListDirectory("/W99"), Is.Empty);
        }

        [Test]
        public void TableThatIsDamaged_IsNotChanged()
        {
            byte[] disk = HandMadeDisk();
            disk[11 * 512 + 100] ^= 1; // in the program of the file system: its checksum is now wrong
            byte[] before = (byte[])disk.Clone();
            using MemoryStream stream = AmigaHardDiskTests.ToStream(disk);
            using AmigaHardDiskDriver driver = AmigaHardDiskTests.Mount(stream);
            PartitionTableDescription table = driver.ReadPartitionTable()!;
            Assert.That(table.WhyNotChangeable, Is.Not.Empty);
            Assert.That(table.Pieces, Has.Count.EqualTo(4), "the partitions can still be seen");
            Assert.That(driver.CapabilitiesAt("/").HasFlag(DriverCapabilities.ChangePartitions), Is.False);
            Assert.Throws<IOException>(() => driver.WritePartitions(Plan(table, Same(table, 1))));
            Assert.That(stream.ToArray().AsSpan().SequenceEqual(before), Is.True);
        }

        [Test]
        public void ReadOnlyDisk_AndDiskWithoutATable_OfferNothing()
        {
            using AmigaHardDiskDriver locked = new AmigaHardDiskDriver();
            locked.Mount(new MemoryStream(HandMadeDisk()), true);
            PartitionTableDescription table = locked.ReadPartitionTable()!;
            Assert.That(locked.Capabilities & DriverCapabilities.AllChanges, Is.EqualTo(DriverCapabilities.None));
            Assert.That(locked.CapabilitiesAt("/DH0") & DriverCapabilities.AllChanges, Is.EqualTo(DriverCapabilities.None));
            Assert.Throws<IOException>(() => locked.WritePartitions(Plan(table)));
            Assert.Throws<IOException>(() => locked.FormatPartition(1, NoOptions));

            byte[] one = new AmigaHardDiskDriverProvider().CreateBlank("amiga-hd-custom", new Dictionary<string, string> { { "sizeMegabytes", "2" } });
            using AmigaHardDiskDriver single = AmigaHardDiskTests.Mount(AmigaHardDiskTests.ToStream(one));
            Assert.That(single.ReadPartitionTable(), Is.Null);
            Assert.That(single.Capabilities & (DriverCapabilities.ChangePartitions | DriverCapabilities.Format), Is.EqualTo(DriverCapabilities.None));
            Assert.Throws<IOException>(() => single.FormatPartition(1, NoOptions));
        }

        // The power goes at every write in turn: the disk then has the old table or the new one, and the files of WORK.
        [Test]
        public void WritingThatStopsHalfway_LeavesTheOldTableOrTheNew()
        {
            int written = 0;
            bool done = false;
            int olds = 0;
            int news = 0;
            while (!done)
            {
                byte[] disk = HandMadeDisk();
                using (AmigaHardDiskDriver prepare = AmigaHardDiskTests.Mount(new MemoryStream(disk)))
                {
                    prepare.WriteFile("/WORK/kept", new byte[] { 5, 6, 7 });
                }

                using (AmigaHardDiskDriver driver = AmigaHardDiskTests.Mount(new StoppingStream(disk, written)))
                {
                    PartitionTableDescription table = driver.ReadPartitionTable()!;
                    try
                    {
                        driver.WritePartitions(Plan(table, Same(table, 2), Same(table, 3), New(2L * HandStep, 10 * HandStep, "NEW", "DOS\\1")));
                        done = true;
                    }
                    catch (EndOfStreamException)
                    {
                    }
                }

                using AmigaHardDiskDriver after = AmigaHardDiskTests.Mount(new MemoryStream(disk));
                int count = after.ListDirectory("/").Length;
                bool isNew = after.GetMetadata("/NEW") != null;
                Assert.That(count, Is.EqualTo(isNew ? 3 : 4), "after " + written + " writes");
                Assert.That(after.ReadFile("/WORK/kept"), Is.EqualTo(new byte[] { 5, 6, 7 }));
                Assert.That(after.ReadPartitionTable()!.WhyNotChangeable, Is.Empty);
                olds += isNew ? 0 : 1;
                news += isNew ? 1 : 0;
                written++;
            }

            Assert.That(olds, Is.EqualTo(4), "three partition blocks and the main block");
            Assert.That(news, Is.EqualTo(2));
        }

        // Partitions made here are used by rdbtool and xdftool, and a disk of rdbtool with a file system in its table is changed here.
        [Test]
        public void Rdbtool_AndXdftool_UseWhatIsWritten()
        {
            string tool = Environment.GetEnvironmentVariable("XDFTOOL") ?? string.Empty;
            if (tool.Length == 0)
            {
                Assert.Ignore("XDFTOOL is not set");
            }

            string rdbtool = Path.Combine(Path.GetDirectoryName(tool)!, "rdbtool");
            string folder = Path.Combine(Path.GetTempPath(), "retroio-part-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                string image = Path.Combine(folder, "disk.hdf");
                byte[] data = AmigaHardDiskTests.Content(3, 100000);
                File.WriteAllBytes(Path.Combine(folder, "data"), data);
                File.WriteAllBytes(Path.Combine(folder, "handler"), AmigaHardDiskTests.Content(4, 20000));
                AmigaHardDiskTests.Run(rdbtool, folder, "disk.hdf", "create", "size=30Mi", "+", "init", "rdb_cyls=5", "+", "add", "start=5", "end=644", "name=ONE", "dostype=ffs", "+", "add", "start=645", "end=1284", "name=TWO", "dostype=ffs+intl", "+", "fsadd", "handler", "dostype=PFS3", "version=1.2");
                using (AmigaHardDiskDriver driver = AmigaHardDiskTests.Mount(new FileStream(image, FileMode.Open, FileAccess.ReadWrite)))
                {
                    PartitionTableDescription table = driver.ReadPartitionTable()!;
                    Assert.That(table.WhyNotChangeable, Is.Empty);
                    PartitionPiece last = table.Pieces[table.Pieces.Count - 1];
                    Assert.That(last.Number, Is.Zero, "rdbtool left room");
                    driver.WritePartitions(Plan(table, Same(table, 1), Same(table, 2, "deviceName", "SECOND", "bootable", "true", "bootPriority", "3"), New(last.Start, last.Size, "THIRD", "DOS\\3")));
                    for (int i = 1; i <= 3; i++)
                    {
                        driver.FormatPartition(i, NoOptions);
                    }

                    driver.WriteFile("/THIRD/ours", data);
                }

                string info = AmigaHardDiskTests.Run(rdbtool, folder, "disk.hdf", "info");
                TestContext.Out.WriteLine(info);
                Assert.That(info, Does.Contain("ONE").And.Contain("SECOND").And.Contain("THIRD").And.Contain("pri=3").And.Contain("version=1.2").And.Not.Contain("TWO"));
                AmigaHardDiskTests.Run(rdbtool, folder, "disk.hdf", "fsget", "0", "back");
                Assert.That(File.ReadAllBytes(Path.Combine(folder, "back")), Is.EqualTo(AmigaHardDiskTests.Content(4, 20000)), "the file system in the table");
                AmigaHardDiskTests.Run(tool, folder, "disk.hdf", "open", "part=SECOND", "+", "write", "data", "theirs");
                AmigaHardDiskTests.Run(tool, folder, "disk.hdf", "open", "part=THIRD", "+", "read", "ours", "ours");
                Assert.That(File.ReadAllBytes(Path.Combine(folder, "ours")), Is.EqualTo(data));
                using (AmigaHardDiskDriver driver = AmigaHardDiskTests.Mount(new FileStream(image, FileMode.Open, FileAccess.Read)))
                {
                    Assert.That(driver.ReadFile("/SECOND/theirs"), Is.EqualTo(data));
                }

                // And rdbtool can go on with it.
                AmigaHardDiskTests.Run(rdbtool, folder, "disk.hdf", "delete", "0", "+", "add", "start=5", "end=324", "name=AGAIN", "dostype=ffs");
                using (AmigaHardDiskDriver driver = AmigaHardDiskTests.Mount(new FileStream(image, FileMode.Open, FileAccess.Read)))
                {
                    Assert.That(driver.GetMetadata("/AGAIN"), Is.Not.Null);
                    Assert.That(driver.ReadFile("/THIRD/ours"), Is.EqualTo(data));
                }
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        }

        private static byte[] NewDisk(string megabytes) => new AmigaHardDiskDriverProvider().CreateBlank("amiga-hd-rdb-custom", new Dictionary<string, string> { { "sizeMegabytes", megabytes } });

        // The disk of the other tests with a file system program of two blocks in its table, and a value in a reserved field of WORK.
        private static byte[] HandMadeDisk()
        {
            byte[] disk = AmigaHardDiskTests.Disk();
            disk[2 * 512 + 60 + 40] = 0xA5;
            AmigaHardDiskTests.FixSum(disk, 2);
            AmigaHardDiskTests.SetLong(disk, 32, 10);
            AmigaHardDiskTests.FixSum(disk, 0);
            Block(disk, 10, "FSHD"u8, uint.MaxValue);
            AmigaHardDiskTests.SetLong(disk, 10 * 512 + 32, 0x41424309);
            AmigaHardDiskTests.SetLong(disk, 10 * 512 + 72, 11);
            AmigaHardDiskTests.FixSum(disk, 10);
            Block(disk, 11, "LSEG"u8, 12);
            Block(disk, 12, "LSEG"u8, uint.MaxValue);
            return disk;
        }

        private static void Block(byte[] disk, int number, ReadOnlySpan<byte> id, uint next)
        {
            id.CopyTo(disk.AsSpan(number * 512));
            AmigaHardDiskTests.SetLong(disk, number * 512 + 4, 64);
            AmigaHardDiskTests.SetLong(disk, number * 512 + 16, next);
            AmigaHardDiskTests.FixSum(disk, number);
        }

        private static PartitionPlan Plan(PartitionTableDescription table, params PlannedPartition[] partitions) => new PartitionPlan { Version = table.Version, Partitions = partitions };

        private static PlannedPartition New(long start, long size, string name, string type)
        {
            return new PlannedPartition { Start = start, Size = size, Settings = new Dictionary<string, string> { { "deviceName", name }, { "fileSystem", type } } };
        }

        // The partition as it is, with some settings changed: an id and a value in turn.
        private static PlannedPartition Same(PartitionTableDescription table, int number, params string[] changes)
        {
            PartitionPiece piece = PartitionPlanChecker.Find(table, number)!;
            Dictionary<string, string> settings = new Dictionary<string, string>();
            for (int i = 0; i < changes.Length; i += 2)
            {
                settings.Add(changes[i], changes[i + 1]);
            }

            return new PlannedPartition { Number = number, Start = piece.Start, Size = piece.Size, Settings = settings };
        }

        private static void Refuse(AmigaHardDiskDriver driver, PartitionTableDescription table, PlannedPartition[] kept, PlannedPartition wrong, string setting)
        {
            PlannedPartition[] all = new PlannedPartition[kept.Length + 1];
            kept.CopyTo(all, 0);
            all[kept.Length] = wrong;
            PartitionPlan plan = Plan(table, all);
            IReadOnlyList<PartitionProblem> problems = driver.CheckPartitions(plan).Problems;
            Assert.That(problems, Is.Not.Empty, setting);
            Assert.That(problems[0].Index, Is.EqualTo(kept.Length), problems[0].Message);
            Assert.That(problems[0].Setting, Is.EqualTo(setting), problems[0].Message);
            Assert.Throws<ArgumentException>(() => driver.WritePartitions(plan));
        }

        /// <summary>
        /// A disk that takes a number of writes and then no more.
        /// </summary>
        private sealed class StoppingStream : MemoryStream
        {
            private int _left;

            public StoppingStream(byte[] disk, int writes)
                : base(disk)
            {
                _left = writes;
            }

            public override void Write(byte[] buffer, int offset, int count)
            {
                if (_left-- <= 0)
                {
                    throw new EndOfStreamException("no power");
                }

                base.Write(buffer, offset, count);
            }
        }
    }
}
