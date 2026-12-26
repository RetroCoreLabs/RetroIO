//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using NUnit.Framework;
using RetroIO.Storage.Local.Drivers;
using static RetroIO.Storage.Local.Tests.CbmTestDisk;

namespace RetroIO.Storage.Local.Tests
{
    /// <summary>
    /// Relative (REL) files on a D64, a D71 and a D81: written with their side sectors, copied with their
    /// record length, and deleted with every block freed.
    /// </summary>
    [TestFixture]
    [Category("CBM")]
    public sealed class CbmRelativeFileTests
    {
        private const int RecordLength = 100;

        // One side sector, two, and on a D81 more than the six of one group (788 data blocks).
        private static readonly object[] s_sizes =
        {
            new object[] { CbmDiskType.D64, 5, 1 },
            new object[] { CbmDiskType.D64, 400, 2 },
            new object[] { CbmDiskType.D71, 400, 2 },
            new object[] { CbmDiskType.D81, 5, 2 },
            new object[] { CbmDiskType.D81, 2000, 8 },
        };

        [TestCaseSource(nameof(s_sizes))]
        public void RelativeFile_KeepsDataAndRecordLength_AndADeleteFreesEveryBlock(CbmDiskType type, int records, int sideSectors)
        {
            byte[] data = Content(3, records * RecordLength);
            using MemoryStream stream = Blank(type);
            using CommodoreDiskDriver driver = Mount(stream);
            int free = FreeBlocks(driver);
            driver.WriteFileWithProperties("/DATA", data, Relative(RecordLength));

            int blocks = (data.Length + DataPerBlock - 1) / DataPerBlock + sideSectors;
            Assert.That(FreeBlocks(driver), Is.EqualTo(free - blocks));
            Assert.That(driver.GetMetadata("/DATA")!.GetProperty<ushort>("Blocks"), Is.EqualTo(blocks));

            Dictionary<string, object> properties = new Dictionary<string, object>();
            Assert.That(driver.ReadFileWithProperties("/DATA", properties), Is.EqualTo(data));
            Assert.That(properties[CommodoreDiskDriver.FileTypeKey], Is.EqualTo("REL"));
            Assert.That(properties[CommodoreDiskDriver.RecordLengthKey], Is.EqualTo(RecordLength));

            driver.WriteFileWithProperties("/DATA", data, properties);
            Assert.That(FreeBlocks(driver), Is.EqualTo(free - blocks), "written over itself");

            driver.DeleteFile("/DATA");
            Assert.That(FreeBlocks(driver), Is.EqualTo(free));
        }

        [Test]
        public void RecordLengthThatIsMissingOrWrong_IsRefused_AndTheOldFileStays()
        {
            using MemoryStream stream = Blank(CbmDiskType.D64);
            using CommodoreDiskDriver driver = Mount(stream);
            driver.WriteFile("/DATA", Content(1, 300));
            Dictionary<string, object> none = new Dictionary<string, object> { { CommodoreDiskDriver.FileTypeKey, "REL" } };
            Assert.Throws<ArgumentException>(() => driver.WriteFileWithProperties("/DATA", Content(2, 300), none));
            Assert.Throws<ArgumentException>(() => driver.WriteFileWithProperties("/DATA", Content(2, 300), Relative(0)));
            Assert.Throws<ArgumentException>(() => driver.WriteFileWithProperties("/DATA", Content(2, 300), Relative(255)));
            Assert.That(driver.ReadFile("/DATA"), Is.EqualTo(Content(1, 300)));
        }

        [Test]
        public void MoreThan720DataBlocks_IsRefusedOnA1571_BecauseSixSideSectorsHoldNoMore()
        {
            using MemoryStream stream = Blank(CbmDiskType.D71);
            using CommodoreDiskDriver driver = Mount(stream);
            int free = FreeBlocks(driver);
            Assert.Throws<IOException>(() => driver.WriteFileWithProperties("/DATA", new byte[721 * DataPerBlock], Relative(254)));
            Assert.That(FreeBlocks(driver), Is.EqualTo(free));
            driver.WriteFileWithProperties("/DATA", new byte[720 * DataPerBlock], Relative(254));
            Assert.That(FreeBlocks(driver), Is.EqualTo(free - 726));
        }

        [Test]
        public void ARelativeFile_CanBeLocked_ButNotTurnedIntoAnotherType()
        {
            using MemoryStream stream = Blank(CbmDiskType.D64);
            using CommodoreDiskDriver driver = Mount(stream);
            driver.WriteFileWithProperties("/DATA", Content(1, 300), Relative(50));
            driver.WriteFile("/PROG", Content(2, 300));
            driver.SetFileProperties("/DATA", new Dictionary<string, object> { { CommodoreDiskDriver.LockedKey, true } });
            Assert.That(driver.GetFileProperties("/DATA")![CommodoreDiskDriver.LockedKey], Is.True);
            Assert.That(driver.GetFileProperties("/DATA")![CommodoreDiskDriver.FileTypeKey], Is.EqualTo("REL"));
            Dictionary<string, object> program = new Dictionary<string, object> { { CommodoreDiskDriver.FileTypeKey, "PRG" } };
            Assert.Throws<ArgumentException>(() => driver.SetFileProperties("/DATA", program));
        }

        [Test]
        public void OtherTypes_AreWrittenWithTheirProperties_AndHaveRecordLength0([Values("DEL", "SEQ", "PRG", "USR")] string fileType)
        {
            using MemoryStream stream = Blank(CbmDiskType.D64);
            using CommodoreDiskDriver driver = Mount(stream);
            Dictionary<string, object> properties = Relative(0);
            properties[CommodoreDiskDriver.FileTypeKey] = fileType;
            driver.WriteFileWithProperties("/DATA", Content(1, 300), properties);
            Assert.That(driver.GetFileProperties("/DATA")![CommodoreDiskDriver.FileTypeKey], Is.EqualTo(fileType));
            Assert.That(driver.GetFileProperties("/DATA")![CommodoreDiskDriver.RecordLengthKey], Is.EqualTo(0));
        }

        /// <summary>
        /// c1541 makes the same REL file: the side sectors are compared with every place on the disk
        /// replaced by its order in the file. The delete of its file frees every block too.
        /// </summary>
        [TestCase(CbmDiskType.D64, 400)]
        [TestCase(CbmDiskType.D81, 2000)]
        public void C1541_MakesTheSameSideSectors(CbmDiskType type, int records)
        {
            string? c1541 = Environment.GetEnvironmentVariable("C1541");
            if (string.IsNullOrEmpty(c1541) || !File.Exists(c1541))
            {
                Assert.Ignore("Set C1541 to the VICE c1541 program to run this test");
                return;
            }

            byte[] data = Content(5, records * RecordLength);
            using MemoryStream ours = Blank(type);
            using (CommodoreDiskDriver driver = Mount(ours))
            {
                driver.WriteFileWithProperties("/DATA", data, Relative(RecordLength));
            }

            string folder = Directory.CreateTempSubdirectory("retroio_rel_").FullName;
            try
            {
                string source = Path.Combine(folder, "data.bin");
                string image = Path.Combine(folder, type == CbmDiskType.D81 ? "rel.d81" : "rel.d64");
                File.WriteAllBytes(source, data);
                File.WriteAllBytes(image, CbmImageFactory.CreateBlank(type, "TESTDISK", "01"));
                ProcessStartInfo start = new ProcessStartInfo(c1541) { RedirectStandardOutput = true, UseShellExecute = false };
                string[] arguments = { "-attach", image, "-write", source, "data,l," + RecordLength };
                for (int i = 0; i < arguments.Length; i++)
                {
                    start.ArgumentList.Add(arguments[i]);
                }

                using Process process = Process.Start(start)!;
                process.StandardOutput.ReadToEnd();
                process.WaitForExit();

                byte[] theirs = File.ReadAllBytes(image);
                Assert.That(SideSectors(ours.ToArray(), type), Is.EqualTo(SideSectors(theirs, type)));

                using CommodoreDiskDriver other = Mount(ToStream(theirs));
                byte[] read = other.ReadFile("/DATA");
                Assert.That(read.AsSpan(0, data.Length).ToArray(), Is.EqualTo(data));
                Assert.That(read, Has.Length.EqualTo(data.Length + RecordLength), "c1541 adds one empty record");
                Assert.That(other.GetFileProperties("/DATA")![CommodoreDiskDriver.RecordLengthKey], Is.EqualTo(RecordLength));
                other.DeleteFile("/DATA");
                using CommodoreDiskDriver blank = Mount(Blank(type));
                Assert.That(FreeBlocks(other), Is.EqualTo(FreeBlocks(blank)));
            }
            finally
            {
                Directory.Delete(folder, recursive: true);
            }
        }

        private static Dictionary<string, object> Relative(int recordLength)
        {
            // The number as text, as a .xat file has it.
            return new Dictionary<string, object>
            {
                { CommodoreDiskDriver.FileTypeKey, "REL" },
                { CommodoreDiskDriver.RecordLengthKey, recordLength.ToString() },
            };
        }

        // The side sectors of the first file as text, each place written as "data block n" or "side sector n".
        private static string SideSectors(byte[] image, CbmDiskType type)
        {
            int entry = Offset(type, type == CbmDiskType.D81 ? 40 : 18, type == CbmDiskType.D81 ? 3 : 1) + 2;
            Dictionary<int, string> names = new Dictionary<int, string>();
            Name(image, type, image[entry + 1], image[entry + 2], "d", names);
            List<int> side = Name(image, type, image[entry + 19], image[entry + 20], "s", names);
            System.Text.StringBuilder text = new System.Text.StringBuilder();
            text.Append("record ").Append(image[entry + 21]).Append(" blocks ").Append(image[entry + 28] + (image[entry + 29] << 8));
            for (int i = 0; i < side.Count; i++)
            {
                bool super = image[side[i] + 2] == 0xFE;
                text.Append("\n").Append(i).Append(": ").Append(image[side[i] + 2]);
                for (int at = 0; at < 255; at += 2)
                {
                    if (at == 2)
                    {
                        at = super ? 3 : 4; // past the number (and the record length)
                    }

                    byte track = image[side[i] + at];
                    byte sector = image[side[i] + at + 1];
                    text.Append(' ').Append(track == 0 ? sector.ToString() : names[Offset(type, track, sector)]);
                }
            }

            return text.ToString();
        }

        private static List<int> Name(byte[] image, CbmDiskType type, int track, int sector, string kind, Dictionary<int, string> names)
        {
            List<int> places = new List<int>();
            while (track != 0)
            {
                int at = Offset(type, track, sector);
                names.Add(at, kind + places.Count);
                places.Add(at);
                track = image[at];
                sector = image[at + 1];
            }

            return places;
        }

        private static int Offset(CbmDiskType type, int track, int sector)
        {
            int blocks = sector;
            for (int t = 1; t < track; t++)
            {
                blocks += type == CbmDiskType.D81 ? 40 : t < 18 ? 21 : t < 25 ? 19 : t < 31 ? 18 : 17;
            }

            return blocks * BlockSize;
        }
    }
}
