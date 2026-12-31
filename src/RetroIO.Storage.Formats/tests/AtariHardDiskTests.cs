//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using NUnit.Framework;
using RetroIO.Storage.Core;
using RetroIO.Storage.Formats.Drivers;

namespace RetroIO.Storage.Formats.Tests
{
    /// <summary>
    /// Hard disks of the Atari ST with their partition table. The emulator Hatari starts from them with EmuTOS, parted reads the table,
    /// and fsck.fat looks at a partition.
    /// </summary>
    [TestFixture]
    [Category("Atari")]
    public sealed class AtariHardDiskTests
    {
        private const int Entry = 0x1C6;
        private const long Megabyte = 1024 * 1024;
        private static readonly Dictionary<string, string> NoOptions = new Dictionary<string, string>();
        private string _folder = string.Empty;

        /// <summary>
        /// Makes a folder for the disks.
        /// </summary>
        [SetUp]
        public void SetUp() => _folder = Directory.CreateTempSubdirectory("retroio-atari").FullName;

        /// <summary>
        /// Removes it.
        /// </summary>
        [TearDown]
        public void TearDown() => Directory.Delete(_folder, recursive: true);

        [TestCase(6, "GEM", 1, 512)]
        [TestCase(20, "BGM", 1, 1024)]
        [TestCase(100, "BGM", 1, 4096)]
        [TestCase(256, "BGM", 1, 8192)]
        [TestCase(1024, "BGM", 3, 8192)]
        public void NewDisk_HasATableAndFiles(int megabytes, string kind, int partitions, int sectorSize)
        {
            string path = NewDisk(megabytes);
            byte[] root = Part(path, 0, 512);
            Assert.That(Long(root, 0x1C2), Is.EqualTo(megabytes * 2048));
            for (int i = 0; i < 4; i++)
            {
                Assert.That(root[Entry + i * 12], Is.EqualTo(i < partitions ? 1 : 0));
            }

            Assert.That(Encoding.ASCII.GetString(root, Entry + 1, 3), Is.EqualTo(kind));
            byte[] boot = Part(path, Long(root, Entry + 4) * 512, 512);
            int sectors = boot[19] | boot[20] << 8;
            Assert.That(boot[11] | boot[12] << 8, Is.EqualTo(sectorSize));
            Assert.That(boot[13], Is.EqualTo(2), "sectors in a cluster");
            Assert.That(sectors, Is.LessThan(65536));
            Assert.That((sectors - 1L) / 2, Is.InRange(4085, 32766), "clusters");
            Assert.That((long)sectors * sectorSize, Is.LessThanOrEqualTo(Long(root, Entry + 8) * 512));

            byte[] data = AmigaHardDiskTests.Content(megabytes, 300000);
            using (IFileSystemDriver driver = Open(path, readOnly: false))
            {
                Assert.That(driver.ListDirectory("/"), Has.Length.EqualTo(partitions));
                for (int i = 0; i < partitions; i++)
                {
                    string letter = "/" + (char)('C' + i);
                    driver.CreateDirectory(letter + "/SUB");
                    driver.WriteFile(letter + "/SUB/A.DAT", data);
                    Assert.That(driver.GetMetadata(letter + "/SUB/A.DAT")!.Path, Is.EqualTo(letter + "/SUB/A.DAT"));
                    Assert.That(driver.ListDirectory(letter + "/SUB")[0].Metadata.Path, Is.EqualTo(letter + "/SUB/A.DAT"));
                }
            }

            using IFileSystemDriver again = Open(path, readOnly: true);
            for (int i = 0; i < partitions; i++)
            {
                Assert.That(again.ReadFile("/" + (char)('C' + i) + "/SUB/A.DAT"), Is.EqualTo(data));
            }
        }

        [Test]
        public void HardDisk_IsRecognisedByItsTable()
        {
            string path = NewDisk(20);
            Assert.That(Confidence(path), Is.EqualTo(0.96f));

            // Another program may write another disk size. Then a partition with files decides.
            Change(path, 0x1C2 + 3, 1);
            Assert.That(Confidence(path), Is.EqualTo(0.96f));
            Change(path, 65536 + 512 + 13, 3);
            Assert.That(Confidence(path), Is.Zero, "sectors per cluster that are not possible");
            Change(path, 65536 + 512 + 13, 2);
            Change(path, 0x1FE, 0x55, 0xAA);
            Assert.That(Confidence(path), Is.Zero, "the mark of a PC");

            string empty = Path.Combine(_folder, "empty.img");
            File.WriteAllBytes(empty, new byte[Megabyte]);
            Assert.That(Confidence(empty), Is.Zero);
            string pc = Path.Combine(_folder, "pc.img");
            File.WriteAllBytes(pc, new PcFloppyDriverProvider().CreateBlank("pc-hd-at-20m", NoOptions));
            Assert.That(Confidence(pc), Is.Zero);
        }

        // Seven partitions in place of one; the chain is then read here in the way Linux and EmuTOS do it.
        [Test]
        public void ManyPartitions_MakeAChain_AndKeepTheirFiles()
        {
            string path = NewDisk(100);
            MakeSeven(path);
            List<(string Kind, long Start, long Size)> table = ReadAsLinuxDoes(File.ReadAllBytes(path));
            Assert.That(table, Has.Count.EqualTo(7));
            for (int i = 0; i < 7; i++)
            {
                Assert.That(table[i], Is.EqualTo((i == 6 ? "BGM" : "GEM", (1 + i * 160) * 128 + 1L, (i == 6 ? 20 * Megabyte : 10 * Megabyte) / 512 - 1)));
            }

            using AtariHardDiskDriver driver = Open(path, readOnly: false);
            PartitionTableDescription before = driver.ReadPartitionTable()!;
            Assert.That(before.MaximumPartitions, Is.EqualTo(24));

            // Without the second one every later partition has another letter and the same files.
            PartitionPlan plan = PlanOf(before, 2);
            PartitionCheck check = driver.CheckPartitions(plan);
            Assert.That(check.Problems, Is.Empty);
            Assert.That(check.LosesFiles, Is.EqualTo(new[] { 2 }));
            Assert.That(check.MustBeFormatted, Is.Empty);
            driver.WritePartitions(plan);
            string[] expected = { "C", "E", "F", "G", "H", "I" };
            for (int i = 0; i < expected.Length; i++)
            {
                Assert.That(driver.ReadFile("/" + (char)('C' + i) + "/NAME.TXT"), Is.EqualTo(Encoding.ASCII.GetBytes("was " + expected[i])));
            }

            // Down to four there is no chain, and with none the disk is still a disk.
            plan = PlanOf(driver.ReadPartitionTable()!, 1, 6);
            driver.WritePartitions(plan);
            // The disk is still open, and Windows refuses File.ReadAllBytes then: it does not let others write.
            Assert.That(ReadAsLinuxDoes(Part(path, 0, (int)(100 * Megabyte))), Has.Count.EqualTo(4));
            Assert.That(driver.ReadFile("/F/NAME.TXT"), Is.EqualTo(Encoding.ASCII.GetBytes("was H")));
            driver.WritePartitions(PlanOf(driver.ReadPartitionTable()!, 1, 2, 3, 4));
            Assert.That(driver.ListDirectory("/"), Is.Empty);
            driver.Dispose();
            Assert.That(Confidence(path), Is.EqualTo(0.96f));
            using AtariHardDiskDriver again = Open(path, readOnly: false);
            Assert.That(again.CapabilitiesAt("/").HasFlag(DriverCapabilities.ChangePartitions), Is.True);
        }

        // The order in the plan does not matter: TOS gives the letters by the table, and the table is by place here.
        [Test]
        public void Numbers_GoByThePlaceOnTheDisk()
        {
            string path = NewDisk(20);
            using AtariHardDiskDriver driver = Open(path, readOnly: false);
            PartitionTableDescription table = driver.ReadPartitionTable()!;
            PartitionPlan plan = new PartitionPlan { Version = table.Version, Partitions = new[] { New(11, 5), New(1, 5) } };
            PartitionCheck check = driver.CheckPartitions(plan);
            Assert.That(check.Problems, Is.Empty);
            Assert.That(check.Numbers, Is.EqualTo(new[] { 2, 1 }));
            driver.WritePartitions(plan);
            Assert.That(driver.GetMetadata("/C")!.IsDirectory, Is.False, "not formatted: the old files are not shown");
            Assert.That(() => driver.ListDirectory("/C"), Throws.TypeOf<IOException>().With.Message.Contains("not formatted"));
            Assert.That(() => driver.WritePartitions(plan), Throws.TypeOf<IOException>().With.Message.Contains("has changed"));
            driver.FormatPartition(2, new Dictionary<string, string> { { "volumeLabel", "Second" } });
            driver.WriteFile("/D/A.TXT", new byte[] { 1 });
            Assert.That(driver.GetMetadata("/C")!.IsDirectory, Is.False);
            PartitionPiece second = PartitionPlanChecker.Find(driver.ReadPartitionTable()!, 2)!;
            Assert.That((second.Number, second.Start, second.Size), Is.EqualTo((2, 11 * Megabyte, 5 * Megabyte)), "as it was asked for");
        }

        [Test]
        public void WrongPlans_AreRefused()
        {
            using AtariHardDiskDriver driver = Open(NewDisk(1024), readOnly: false);
            PartitionTableDescription table = driver.ReadPartitionTable()!;
            Assert.That(Problem(New(1, 4)), Does.Contain("at least"));
            Assert.That(Problem(New(1, 513)), Does.Contain("at most"));
            Assert.That(Problem(New(0, 10)), Does.Contain("must start from byte 65536"));
            Assert.That(Problem(New(1020, 10)), Does.Contain("end of the disk"));
            Assert.That(Problem(New(1, 10), New(5, 10)), Does.Contain("overlaps another one"));
            PlannedPartition linux = new PlannedPartition { Start = Megabyte, Size = 10 * Megabyte, Settings = new Dictionary<string, string> { { "kind", "LNX" } } };
            Assert.That(Problem(linux), Is.Not.Empty, "only a kind the disk has already");
            Assert.That(Problem(New(1, 511), New(512, 10)), Is.Empty);

            string Problem(params PlannedPartition[] partitions)
            {
                PartitionCheck check = driver.CheckPartitions(new PartitionPlan { Version = table.Version, Partitions = partitions });
                return check.Problems.Count == 0 ? string.Empty : check.Problems[0].Message;
            }
        }

        // A disk of another program: the first partition starts at sector 2, the next right behind it, and there is boot code.
        [Test]
        public void DiskOfAnotherProgram_KeepsWhatIsNotChanged()
        {
            string path = NewDisk(20);
            byte[] disk = File.ReadAllBytes(path);
            byte[] first = Partition(5);
            disk.AsSpan().Clear();
            new Random(3).NextBytes(disk.AsSpan(0, 0x150));
            SetLong(disk, 0x1C2, disk.Length / 512);
            SetEntry(disk, 0, 0x81, "GEM", 2, 10240);
            SetEntry(disk, 1, 0x01, "GEM", 10242, 10240);
            SetEntry(disk, 2, 0x01, "LNX", 20482, 100);
            SetLong(disk, 0x1F6, 20600);
            SetLong(disk, 0x1FA, 3);
            first.CopyTo(disk, 1024);
            first.CopyTo(disk, 10242 * 512);
            int sum = SumOf(disk);
            disk[0x1FE] = (byte)((0x1234 - sum) >> 8);
            disk[0x1FF] = (byte)(0x1234 - sum);
            File.WriteAllBytes(path, disk);

            using (AtariHardDiskDriver driver = Open(path, readOnly: false))
            {
                Assert.That(driver.GetMetadata("/E")!.FileType, Is.EqualTo("LNX"));
                Assert.That(driver.GetMetadata("/E")!.IsDirectory, Is.False);
                driver.WriteFile("/D/A.TXT", new byte[] { 7 });
                PartitionTableDescription table = driver.ReadPartitionTable()!;
                Assert.That(table.WhyNotChangeable, Is.Empty);
                Assert.That(table.MaximumPartitions, Is.EqualTo(4), "the second one has no room before it");
                Assert.That(table.Pieces, Has.Some.Matches<PartitionPiece>(p => p.IsTaken && p.Start == 20600 * 512 && p.Size == 3 * 512), "the bad sectors");
                List<PlannedPartition> partitions = new List<PlannedPartition>(PlanOf(table).Partitions) { New(12, 6) };
                PartitionPlan plan = new PartitionPlan { Version = table.Version, Partitions = partitions };
                Assert.That(driver.CheckPartitions(plan).Problems, Is.Empty);
                driver.WritePartitions(plan);
                driver.FormatPartition(4, NoOptions);
                Assert.That(driver.ReadFile("/D/A.TXT"), Is.EqualTo(new byte[] { 7 }));
            }

            byte[] after = File.ReadAllBytes(path);
            Assert.That(after.AsSpan(0, Entry + 36).SequenceEqual(disk.AsSpan(0, Entry + 36)), Is.True, "boot code and the first three entries");
            Assert.That(after.AsSpan(0x1F6, 8).SequenceEqual(disk.AsSpan(0x1F6, 8)), Is.True, "bad sectors");
            Assert.That(SumOf(after), Is.EqualTo(0x1234), "it could be run before");
            Assert.That(after.AsSpan(512, 512).SequenceEqual(disk.AsSpan(512, 512)), Is.True, "the sector behind the table");
        }

        [Test]
        public void TablesThatAreNotUnderstood_AreReadAndNotChanged()
        {
            string path = NewDisk(100);
            MakeSeven(path);
            byte[] good = File.ReadAllBytes(path);
            int chain = (int)Long(good, Entry + 3 * 12 + 4) * 512;

            byte[] loop = (byte[])good.Clone();
            SetLong(loop, chain + Entry + 12 + 4, 0); // the next one is the first one
            Assert.That(WhyNot(loop, out int partitions), Does.Contain("damaged"));
            Assert.That(partitions, Is.EqualTo(4));

            byte[] cut = (byte[])good.Clone();
            cut.AsSpan(chain, 512).Clear();
            Assert.That(WhyNot(cut, out partitions), Does.Contain("damaged"));
            Assert.That(partitions, Is.EqualTo(3));

            byte[] twice = (byte[])good.Clone();
            twice.AsSpan(Entry + 36, 12).CopyTo(twice.AsSpan(Entry + 24));
            Assert.That(WhyNot(twice, out _), Does.Contain("more than one chain"));

            byte[] icd = File.ReadAllBytes(NewDisk(20));
            byte[] fifth = Partition(5);
            SetEntry(icd, 0, 1, "GEM", 129, 10240);
            icd.AsSpan(Entry, 12).CopyTo(icd.AsSpan(0x156));
            SetLong(icd, 0x156 + 4, 20480);
            fifth.CopyTo(icd, 129 * 512);
            fifth.CopyTo(icd, 20480 * 512);
            Assert.That(WhyNot(icd, out partitions), Does.Contain("ICD"));
            Assert.That(partitions, Is.EqualTo(2));

            string WhyNot(byte[] disk, out int count)
            {
                using AtariHardDiskDriver driver = new AtariHardDiskDriver();
                driver.Mount(new MemoryStream(disk), false);
                count = driver.ListDirectory("/").Length;
                Assert.That(driver.CapabilitiesAt("/").HasFlag(DriverCapabilities.ChangePartitions), Is.False);
                PartitionTableDescription table = driver.ReadPartitionTable()!;
                Assert.That(() => driver.WritePartitions(PlanOf(table)), Throws.TypeOf<IOException>());
                driver.WriteFile("/C/A.TXT", new byte[] { 1 });
                return table.WhyNotChangeable;
            }
        }

        [Test]
        public void Parted_ReadsTheSamePartitions()
        {
            string parted = OutsideProgram.FromVariable("PARTED");
            string path = NewDisk(100);
            MakeSeven(path);
            string text = AmigaHardDiskTests.Run(parted, _folder, "-s", "-m", path, "unit", "s", "print");
            Assert.That(text, Does.Contain(":atari:"), text);
            List<(string Kind, long Start, long Size)> table = ReadAsLinuxDoes(File.ReadAllBytes(path));
            for (int i = 0; i < table.Count; i++)
            {
                Assert.That(text, Does.Contain(":" + table[i].Start + "s:" + (table[i].Start + table[i].Size - 1) + "s:" + table[i].Size + "s:"), text);
            }
        }

        [TestCase(6)]
        [TestCase(20)]
        [TestCase(100)]
        [TestCase(300)]
        public void FsckFat_FindsNothingWrong(int megabytes)
        {
            string fsck = OutsideProgram.FromVariable("FSCK_FAT");
            string path = NewDisk(megabytes);
            using (IFileSystemDriver driver = Open(path, readOnly: false))
            {
                driver.CreateDirectory("/C/SUB");
                for (int i = 0; i < 30; i++)
                {
                    driver.WriteFile("/C/SUB/F" + i, AmigaHardDiskTests.Content(i, i * 3000));
                }

                driver.DeleteFile("/C/SUB/F7");
            }

            byte[] root = Part(path, 0, 512);
            byte[] partition = Part(path, Long(root, Entry + 4) * 512, (int)Long(root, Entry + 8) * 512);

            // fsck.fat wants a name in the boot sector, for which TOS has no place; see the floppies.
            partition[38] = 0x29;
            Encoding.ASCII.GetBytes("NO NAME    ").CopyTo(partition, 43);
            string alone = Path.Combine(_folder, "partition.img");
            File.WriteAllBytes(alone, partition);
            OutsideProgram.Result result = OutsideProgram.Run(fsck, _folder, "-n", "-v", alone);
            Assert.That(result.ExitCode, Is.Zero, result.Output);
            Assert.That(result.Output, Does.Contain("30 files"), result.Output); // 29 files and the folder
        }

        // The Atari starts from C, and the program in its AUTO folder copies a file from the first partition to the last one.
        [TestCase(6, 1)]
        [TestCase(20, 1)]
        [TestCase(100, 1)]
        [TestCase(500, 1)]
        [TestCase(1024, 3)]
        [TestCase(100, 7)]
        public void Atari_StartsFromTheDisk_AndCopiesBetweenPartitions(int megabytes, int partitions)
        {
            AtariEmulator.Require();
            string path = NewDisk(megabytes);
            if (partitions == 7)
            {
                MakeSeven(path);
            }

            char last = (char)('C' + partitions - 1);
            byte[] data = AmigaHardDiskTests.Content(9, 30000);
            using (IFileSystemDriver driver = Open(path, readOnly: false))
            {
                driver.CreateDirectory("/C/AUTO");
                driver.WriteFile("/C/AUTO/COPY.PRG", AtariEmulator.CopyProgram(data.Length, "\\IN.DAT", last + ":" + "\\OUT.DAT"));
                driver.WriteFile("/C/IN.DAT", data);
            }

            string output = AtariEmulator.Run(_folder, "--acsi", "0=" + path);
            using IFileSystemDriver after = Open(path, readOnly: true);
            Assert.That(after.GetMetadata("/" + last + "/OUT.DAT"), Is.Not.Null, "written by the Atari; " + output);
            Assert.That(after.ReadFile("/" + last + "/OUT.DAT"), Is.EqualTo(data));
            Assert.That(after.ReadFile("/C/IN.DAT"), Is.EqualTo(data));
        }

        // Six partitions of 10 MB and one of 20, each with a file that says which it was.
        private static void MakeSeven(string path)
        {
            using AtariHardDiskDriver driver = Open(path, readOnly: false);
            PartitionTableDescription table = driver.ReadPartitionTable()!;
            PlannedPartition[] partitions = new PlannedPartition[7];
            for (int i = 0; i < partitions.Length; i++)
            {
                partitions[i] = new PlannedPartition { Start = 65536 + i * 10 * Megabyte, Size = (i == 6 ? 20 : 10) * Megabyte };
            }

            driver.WritePartitions(new PartitionPlan { Version = table.Version, Partitions = partitions });
            for (int i = 0; i < partitions.Length; i++)
            {
                driver.FormatPartition(i + 1, NoOptions);
                driver.WriteFile("/" + (char)('C' + i) + "/NAME.TXT", Encoding.ASCII.GetBytes("was " + (char)('C' + i)));
            }
        }

        // block/partitions/atari.c of Linux, without the entries of ICD.
        private static List<(string Kind, long Start, long Size)> ReadAsLinuxDoes(byte[] disk)
        {
            List<(string, long, long)> found = new List<(string, long, long)>();
            for (int i = 0; i < 4; i++)
            {
                int entry = Entry + i * 12;
                if ((disk[entry] & 1) == 0)
                {
                    continue;
                }

                if (KindAt(disk, entry) != "XGM")
                {
                    found.Add((KindAt(disk, entry), Long(disk, entry + 4), Long(disk, entry + 8)));
                    continue;
                }

                long first = Long(disk, entry + 4);
                long at = first;
                while (true)
                {
                    int one = (int)at * 512 + Entry;
                    Assert.That(disk[one] & 1, Is.EqualTo(1));
                    found.Add((KindAt(disk, one), at + Long(disk, one + 4), Long(disk, one + 8)));
                    if ((disk[one + 12] & 1) == 0)
                    {
                        break;
                    }

                    Assert.That(KindAt(disk, one + 12), Is.EqualTo("XGM"));
                    at = first + Long(disk, one + 12 + 4);
                }
            }

            return found;
        }

        // The table as it is, without the partitions with these numbers.
        private static PartitionPlan PlanOf(PartitionTableDescription table, params int[] without)
        {
            List<PlannedPartition> partitions = new List<PlannedPartition>();
            for (int i = 0; i < table.Pieces.Count; i++)
            {
                PartitionPiece piece = table.Pieces[i];
                if (piece.Number != 0 && Array.IndexOf(without, piece.Number) < 0)
                {
                    partitions.Add(new PlannedPartition { Number = piece.Number, Start = piece.Start, Size = piece.Size });
                }
            }

            return new PartitionPlan { Version = table.Version, Partitions = partitions };
        }

        private static PlannedPartition New(int startMegabyte, int megabytes) => new PlannedPartition { Start = startMegabyte * Megabyte, Size = megabytes * Megabyte };

        // The files of a new disk with one small partition, without its table: 10,112 sectors.
        private static byte[] Partition(int megabytes)
        {
            Dictionary<string, string> options = new Dictionary<string, string> { { "sizeMegabytes", (megabytes + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) } };
            byte[] disk = new AtariHardDiskDriverProvider().CreateBlank("atari-hd-custom", options);
            byte[] partition = disk.AsSpan(65536 + 512, (int)(megabytes * Megabyte)).ToArray();
            partition[19] = 10112 & 0xFF; // it was larger
            partition[20] = 10112 >> 8;
            return partition;
        }

        private string NewDisk(int megabytes)
        {
            string path = Path.Combine(_folder, megabytes + ".img");
            using FileStream file = new FileStream(path, FileMode.Create);
            new AtariHardDiskDriverProvider().CreateBlank("atari-hd-custom", new Dictionary<string, string> { { "sizeMegabytes", megabytes.ToString(System.Globalization.CultureInfo.InvariantCulture) } }, file);
            Assert.That(file.Length, Is.EqualTo(megabytes * Megabyte));
            return path;
        }

        private static AtariHardDiskDriver Open(string path, bool readOnly)
        {
            AtariHardDiskDriver driver = new AtariHardDiskDriver();
            driver.Mount(new FileStream(path, FileMode.Open, readOnly ? FileAccess.Read : FileAccess.ReadWrite, FileShare.ReadWrite), readOnly);
            return driver;
        }

        private static float Confidence(string path)
        {
            DriverFactory factory = new DriverFactory();
            factory.Register(new PcFloppyDriverProvider());
            factory.Register(new AtariHardDiskDriverProvider());
            return factory.GetDetectionConfidences(path).TryGetValue("Atari-HD", out float confidence) ? confidence : 0;
        }

        private static byte[] Part(string path, long at, int length)
        {
            using FileStream file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            byte[] data = new byte[length];
            file.Position = at;
            file.ReadExactly(data);
            return data;
        }

        private static void Change(string path, long at, params byte[] values)
        {
            using FileStream file = new FileStream(path, FileMode.Open, FileAccess.Write);
            file.Position = at;
            file.Write(values);
        }

        private static string KindAt(byte[] disk, int entry) => Encoding.ASCII.GetString(disk, entry + 1, 3);

        private static void SetEntry(byte[] disk, int index, byte flags, string kind, long start, long size)
        {
            int at = Entry + index * 12;
            disk[at] = flags;
            Encoding.ASCII.GetBytes(kind).CopyTo(disk, at + 1);
            SetLong(disk, at + 4, start);
            SetLong(disk, at + 8, size);
        }

        private static long Long(byte[] data, int at) => System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(at));

        private static void SetLong(byte[] data, int at, long value) => System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(at), (uint)value);

        private static int SumOf(byte[] disk)
        {
            int sum = 0;
            for (int i = 0; i < 512; i += 2)
            {
                sum += disk[i] << 8 | disk[i + 1];
            }

            return sum & 0xFFFF;
        }
    }
}
