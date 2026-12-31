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
using RetroIO.Tests;

namespace RetroIO.Storage.Formats.Tests
{
    /// <summary>
    /// A real Amstrad CPC disk in the DATA format (sectors C1h to C9h, no reserved tracks):
    /// robot-pd-10001-data.dsk, a public domain library disk, opened the normal way (detection,
    /// not a named format).
    /// </summary>
    /// <remarks>
    /// <para>
    /// What the disk is, read from its bytes on 30 November 2026: an EXTENDED CPC DSK file, 40
    /// tracks, 1 side, every track sectors C1h to C9h of 512 bytes, stored interleaved (track 0 lists
    /// C1 C6 C2 C7 C3 C8 C4 C9 C5). The directory is user 0, 38 entries for 36 files; FAF91.BIN has
    /// three entries (128, 128 and 40 records).
    /// </para>
    /// <para>
    /// The reference reads below do not use RetroIO's DSK or CP/M code: <see cref="DskReference"/>
    /// is a small decoder of its own, written from the DSK layout (Disk-Info block, a size per
    /// track, Track-Info blocks with 8 bytes of sector ID per sector) and the CP/M 2.2 directory
    /// entry (32 bytes: user, name, type, extent, record count, 16 block numbers).
    /// </para>
    /// </remarks>
    [TestFixture]
    public class AmstradCpcDataDiskTests
    {
        private const string DiskName = "robot-pd-10001-data.dsk";

        // Some of the files, with the record counts their directory entries hold.
        private static readonly string[] SomeNames = { "0.BAS", "AI.BAS", "SDEF.BAS", "COLSWAP.BAS", "WALL91.BAS", "FAF91.BIN" };
        private static readonly int[] SomeRecords = { 31, 41, 89, 98, 50, 128 + 128 + 40 };

        private static string ImagePath()
        {
            string path = TestData.FromVariable(TestData.TestImagesVariable, Path.Combine("cpm", "amstrad", DiskName));
            if (!File.Exists(path))
            {
                Assert.Ignore("Amstrad test image not found: " + path + " (see the README, CP/M test images)");
            }

            return path;
        }

        private static IFileSystemDriver Open(string path, Stream stream)
        {
            DriverFactory factory = new DriverFactory();
            factory.Register(new CpmDriverProvider());
            factory.Register(new DragonDskDriverProvider());
            IFileSystemDriver driver = factory.Detect(path)!;
            Assert.That(driver, Is.Not.Null, "no driver took the disk");
            driver.Mount(stream, readOnly: true);
            return driver;
        }

        [Test]
        public void TheDisk_IsFoundAsTheAmstradDataFormat()
        {
            string path = ImagePath();
            DriverFactory factory = new DriverFactory();
            factory.Register(new CpmDriverProvider());
            factory.Register(new DragonDskDriverProvider());
            IFileSystemDriver driver = factory.Detect(path)!;
            Assert.That(driver, Is.Not.Null);
            Assert.That(driver.FileSystemType, Is.EqualTo("CPM"));

            // Which CP/M layout: the provider's own answer for this file.
            CpmDriverProvider provider = new CpmDriverProvider();
            using FileStream stream = File.OpenRead(path);
            IReadOnlyList<LayoutCandidate> layouts = provider.FindLayouts(stream);
            Assert.That(layouts.Count, Is.EqualTo(1));
            Assert.That(layouts[0].Id, Is.EqualTo("amstrad-cpc-data"));
            Assert.That(layouts[0].Machine, Is.EqualTo("Amstrad CPC"));
        }

        [Test]
        public void TheFileList_HasTheDirectorysNames_AndSizesOfWholeRecords()
        {
            string path = ImagePath();
            using FileStream stream = File.OpenRead(path);
            IFileSystemDriver driver = Open(path, stream);
            DirectoryEntry[] files = driver.ListDirectory("/");

            // 38 directory entries, 36 files: FAF91.BIN has three.
            Assert.That(files.Length, Is.EqualTo(36));

            // CP/M 2.2 keeps no byte count, only records of 128 bytes; RetroIO gives records times 128.
            for (int i = 0; i < SomeNames.Length; i++)
            {
                DirectoryEntry? found = null;
                for (int f = 0; f < files.Length; f++)
                {
                    if (files[f].Name == SomeNames[i])
                    {
                        found = files[f];
                    }
                }

                Assert.That(found, Is.Not.Null, SomeNames[i]);
                Assert.That(found!.Metadata.Size, Is.EqualTo(SomeRecords[i] * 128L), SomeNames[i]);
            }

            // Every size agrees with the reference decoder's own reading of the directory.
            DskReference disk = new DskReference(File.ReadAllBytes(path));
            for (int f = 0; f < files.Length; f++)
            {
                Assert.That(files[f].Metadata.Size, Is.EqualTo(disk.RecordCount(files[f].Name) * 128L), files[f].Name);
            }
        }

        [Test]
        public void Faf91_ReadsBack37888Bytes_ThatMatchTheSectorsReadByIdDirectly()
        {
            string path = ImagePath();
            using FileStream stream = File.OpenRead(path);
            IFileSystemDriver driver = Open(path, stream);
            byte[] ours = driver.ReadFile("/FAF91.BIN");

            DskReference disk = new DskReference(File.ReadAllBytes(path));
            byte[] reference = disk.ReadFile("FAF91.BIN");

            Assert.That(reference.Length, Is.EqualTo(37888), "296 records of 128 bytes");
            Assert.That(ours.Length, Is.EqualTo(37888));
            Assert.That(ours, Is.EqualTo(reference));
        }

        [Test]
        public void ABasicFile_StartsWithAnAmsdosHeader_AndATokenisedProgram()
        {
            string path = ImagePath();
            using FileStream stream = File.OpenRead(path);
            IFileSystemDriver driver = Open(path, stream);
            byte[] data = driver.ReadFile("/0.BAS");

            // A file saved from BASIC under AMSDOS starts with a 128-byte header. As read from this
            // disk's bytes: user 0, the 8.3 name padded with spaces, file type 0
            // (BASIC), load address 0170h, the length, and at 43h a checksum that is the sum of
            // bytes 00h to 42h.
            Assert.That(data[0], Is.EqualTo(0));
            Assert.That(Encoding.ASCII.GetString(data, 1, 11), Is.EqualTo("0       BAS"));
            Assert.That(data[0x12], Is.EqualTo(0x00), "file type BASIC");
            Assert.That(data[0x15] | (data[0x16] << 8), Is.EqualTo(0x0170), "load address of a BASIC program");
            int sum = 0;
            for (int i = 0; i <= 0x42; i++)
            {
                sum += data[i];
            }

            Assert.That(data[0x43] | (data[0x44] << 8), Is.EqualTo(sum & 0xFFFF), "header checksum");
            int length = data[0x40] | (data[0x41] << 8) | (data[0x42] << 16);
            Assert.That(length, Is.EqualTo(data[0x18] | (data[0x19] << 8)), "the two length fields agree");

            // The program: lines of (2-byte length, 2-byte line number, tokens, 00h), ended by a
            // zero length. Walking them must land exactly on the header's length, and the first
            // line is line 10.
            Assert.That(data[0x82] | (data[0x83] << 8), Is.EqualTo(10), "first line number");
            int at = 0x80;
            int lines = 0;
            while (true)
            {
                int lineLength = data[at] | (data[at + 1] << 8);
                if (lineLength == 0)
                {
                    break;
                }

                Assert.That(data[at + lineLength - 1], Is.EqualTo(0x00), "line " + lines + " ends with 00h");
                at += lineLength;
                lines++;
            }

            Assert.That(at + 2 - 0x80, Is.EqualTo(length), "the lines and the end mark fill the length");
            Assert.That(lines, Is.EqualTo(55));
        }

        /// <summary>
        /// A small DSK and CP/M directory reader of its own, so that RetroIO is checked against
        /// something it did not compute.
        /// </summary>
        private sealed class DskReference
        {
            private const int SectorSize = 512;
            private const int SectorsPerTrack = 9;
            private const int FirstId = 0xC1;
            private const int BlockSize = 1024;

            private readonly byte[] _data;
            private readonly byte[] _directory;

            /// <summary>
            /// Lays the 40 tracks out in sector ID order (C1h first), from the DSK file's bytes.
            /// </summary>
            /// <param name="dsk">
            /// The whole DSK file.
            /// </param>
            public DskReference(byte[] dsk)
            {
                Assert.That(Encoding.ASCII.GetString(dsk, 0, 21), Is.EqualTo("EXTENDED CPC DSK File"));
                int tracks = dsk[0x30];
                int sides = dsk[0x31];
                Assert.That(tracks, Is.EqualTo(40));
                Assert.That(sides, Is.EqualTo(1));
                _data = new byte[tracks * SectorsPerTrack * SectorSize];

                // Extended form: the size of each track, in 256-byte units, from byte 34h.
                int trackAt = 0x100;
                for (int t = 0; t < tracks; t++)
                {
                    Assert.That(Encoding.ASCII.GetString(dsk, trackAt, 10), Is.EqualTo("Track-Info"), "track " + t);
                    int count = dsk[trackAt + 0x15];
                    Assert.That(count, Is.EqualTo(SectorsPerTrack), "track " + t);

                    // Sector data follows the 256-byte Track-Info block in the order the list
                    // gives; each list entry is C, H, R (the ID), N, two status bytes and the
                    // stored length.
                    int sectorAt = trackAt + 0x100;
                    for (int s = 0; s < count; s++)
                    {
                        int info = trackAt + 0x18 + (s * 8);
                        int id = dsk[info + 2];
                        int stored = dsk[info + 6] | (dsk[info + 7] << 8);
                        Assert.That(stored, Is.EqualTo(SectorSize), "track " + t + " sector " + id.ToString("X2"));
                        Assert.That(id - FirstId, Is.InRange(0, SectorsPerTrack - 1));
                        Array.Copy(dsk, sectorAt, _data, ((t * SectorsPerTrack) + (id - FirstId)) * SectorSize, SectorSize);
                        sectorAt += stored;
                    }

                    trackAt += dsk[0x34 + t] * 256;
                }

                // No reserved tracks: the directory is blocks 0 and 1, 64 entries.
                _directory = new byte[2 * BlockSize];
                Array.Copy(_data, 0, _directory, 0, _directory.Length);
            }

            /// <summary>
            /// Adds up the record counts of every user 0 entry of one file.
            /// </summary>
            /// <param name="name">
            /// The name as NAME.TYP.
            /// </param>
            /// <returns>
            /// The number of 128-byte records.
            /// </returns>
            public int RecordCount(string name)
            {
                int records = 0;
                for (int e = 0; e < 64; e++)
                {
                    if (IsEntryOf(e, name))
                    {
                        records += _directory[(e * 32) + 15];
                    }
                }

                return records;
            }

            /// <summary>
            /// Reads one file: its entries in extent order, each block in turn, up to the records
            /// the entries count.
            /// </summary>
            /// <param name="name">
            /// The name as NAME.TYP.
            /// </param>
            /// <returns>
            /// The file's records.
            /// </returns>
            public byte[] ReadFile(string name)
            {
                byte[] file = new byte[RecordCount(name) * 128];
                int written = 0;
                for (int extent = 0; extent < 32; extent++)
                {
                    for (int e = 0; e < 64; e++)
                    {
                        int at = e * 32;
                        if (!IsEntryOf(e, name) || _directory[at + 12] != extent)
                        {
                            continue;
                        }

                        int left = _directory[at + 15] * 128;
                        for (int b = 0; b < 16 && left > 0; b++)
                        {
                            int block = _directory[at + 16 + b];
                            int take = Math.Min(left, BlockSize);
                            Array.Copy(_data, block * BlockSize, file, written, take);
                            written += take;
                            left -= take;
                        }
                    }
                }

                return file;
            }

            // The top bit of each name and type byte is an attribute (read-only, system and so on),
            // not part of the name.
            private bool IsEntryOf(int entry, string name)
            {
                int at = entry * 32;
                if (_directory[at] != 0)
                {
                    return false;
                }

                StringBuilder text = new StringBuilder();
                for (int i = 1; i <= 8; i++)
                {
                    char c = (char)(_directory[at + i] & 0x7F);
                    if (c != ' ')
                    {
                        text.Append(c);
                    }
                }

                text.Append('.');
                for (int i = 9; i <= 11; i++)
                {
                    char c = (char)(_directory[at + i] & 0x7F);
                    if (c != ' ')
                    {
                        text.Append(c);
                    }
                }

                return text.ToString() == name;
            }
        }
    }
}
