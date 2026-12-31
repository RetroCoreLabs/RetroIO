//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using NUnit.Framework;
using RetroIO.Storage.Core;
using RetroIO.Storage.Formats.Drivers;

namespace RetroIO.Storage.Formats.Tests
{
    /// <summary>
    /// Floppies of the Atari ST with copy protection (.stx). The images are made here from plain disks, in the ways the format has.
    /// The emulator Hatari, which reads .stx with its own code, copies a file from each.
    /// </summary>
    [TestFixture]
    [Category("Atari")]
    public sealed class AtariStxTests
    {
        private const int WeakBits = 0x80;
        private const int NoData = 0x10;
        private const int ChecksumError = 0x08;
        private static readonly Dictionary<string, string> NoOptions = new Dictionary<string, string>();
        private string _folder = string.Empty;

        /// <summary>
        /// How the sectors of a track are stored.
        /// </summary>
        public enum Form
        {
            /// <summary>
            /// One after the other, without a list.
            /// </summary>
            Plain,

            /// <summary>
            /// With a list, behind the image of the track.
            /// </summary>
            BehindTheTrack,

            /// <summary>
            /// With a list that points into the image of the track.
            /// </summary>
            InTheTrack,

            /// <summary>
            /// As behind the track, but the boot sector and the first table of files have sectors of 256 bytes, and only the second table
            /// is good. The cover disk of the magazine Zero, issue 14, is so.
            /// </summary>
            ShortStart,
        }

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

        [Test]
        public void Files_AreRead([Values] Form form, [Values("atari-360k", "atari-720k", "atari-800k")] string layout)
        {
            byte[] data = AmigaHardDiskTests.Content(2, 50000);
            byte[] stx = ToStx(Disk(layout, data), form);
            using IFileSystemDriver driver = Mount(stx);
            Assert.That(driver.ReadFile("/IN.DAT"), Is.EqualTo(data));
            Assert.That(driver.ReadFile("/SUB/SMALL"), Is.EqualTo(new byte[] { 1, 2, 3 }));
            Assert.That(driver.VolumeLabel, Is.EqualTo("GAME"));
        }

        [Test]
        public void NothingIsWritten()
        {
            byte[] stx = ToStx(Disk("atari-720k", new byte[10]), Form.Plain);
            byte[] before = (byte[])stx.Clone();
            using (AtariStxDriver driver = new AtariStxDriver())
            {
                driver.Mount(new MemoryStream(stx), readOnly: false);
                Assert.That(driver.CanWrite, Is.False);
                Assert.That(driver.Capabilities & DriverCapabilities.AllChanges, Is.EqualTo(DriverCapabilities.None));
                Assert.Catch(() => driver.WriteFile("/A", new byte[1]));
                Assert.Catch(() => driver.DeleteFile("/IN.DAT"));
                Assert.Catch(() => driver.WriteBlock(BlockAddress.FromLBA(0), new byte[512]));
            }

            Assert.That(stx, Is.EqualTo(before));
            Assert.That(new AtariStxDriverProvider().SupportsWrite, Is.False);
        }

        // The file starts in cluster 2, which is sector 18: track 1, side 0, sector 1 of a disk with 9 sectors and 2 sides.
        [TestCase(NoData, "has no data")]
        [TestCase(ChecksumError, "wrong checksum")]
        [TestCase(WeakBits, "weak bits")]
        public void SectorThatCannotBeRead_GivesAnError_AndTheOtherFilesStay(int status, string reason)
        {
            byte[] stx = ToStx(Disk("atari-720k", AmigaHardDiskTests.Content(2, 3000)), Form.BehindTheTrack, badTrack: 1, status);
            using IFileSystemDriver driver = Mount(stx);
            Assert.That(() => driver.ReadFile("/IN.DAT"), Throws.TypeOf<IOException>().With.Message.Contains("Sector 1 of track 1, side 0, ").And.Message.Contains(reason));
            Assert.That(driver.ReadFile("/SUB/SMALL"), Is.EqualTo(new byte[] { 1, 2, 3 }));
        }

        [Test]
        public void Image_IsRecognisedByItsContents()
        {
            byte[] stx = ToStx(Disk("atari-720k", new byte[10]), Form.InTheTrack);
            Assert.That(Confidence(stx), Is.EqualTo(0.95f));
            Assert.That(Confidence(ToStx(new byte[737280], Form.Plain)), Is.Zero, "a game without files");
            Assert.That(() => Mount(ToStx(new byte[737280], Form.Plain)), Throws.TypeOf<InvalidDataException>().With.Message.Contains("no files"));
            Assert.That(Confidence(new byte[1000]), Is.Zero);
            byte[] newer = (byte[])stx.Clone();
            newer[4] = 4;
            Assert.That(Confidence(newer), Is.Zero);
            Assert.That(() => Mount(newer), Throws.TypeOf<InvalidDataException>().With.Message.Contains("version 4"));
        }

        // Every place where a file can be cut off, and wrong lengths, give an error that says so and never a crash.
        [Test]
        public void DamagedFile_IsRefused()
        {
            byte[] stx = ToStx(Disk("atari-360k", new byte[3000]), Form.BehindTheTrack);
            for (int length = 0; length < stx.Length; length += 997)
            {
                byte[] cut = stx.AsSpan(0, length).ToArray();
                Assert.That(() => Mount(cut), Throws.TypeOf<InvalidDataException>(), "cut at " + length);
            }

            Random random = new Random(4);
            for (int i = 0; i < 300; i++)
            {
                byte[] damaged = (byte[])stx.Clone();
                for (int j = 0; j < 4; j++)
                {
                    damaged[random.Next(16, 400)] = (byte)random.Next(256);
                }

                try
                {
                    using IFileSystemDriver driver = Mount(damaged);
                    driver.ReadFile("/IN.DAT");
                }
                catch (IOException)
                {
                }
                catch (InvalidDataException)
                {
                }
            }
        }

        // The Atari starts from a hard disk and copies the file from the floppy to it.
        [Test]
        public void Atari_ReadsTheSameFile([Values] Form form)
        {
            AtariEmulator.Require();
            byte[] data = AmigaHardDiskTests.Content(6, 30000);
            string floppy = Path.Combine(_folder, "game.stx");
            File.WriteAllBytes(floppy, ToStx(Disk("atari-720k", data), form));
            string disk = Path.Combine(_folder, "c.img");
            File.WriteAllBytes(disk, new AtariHardDiskDriverProvider().CreateBlank("atari-hd-20m", NoOptions));
            using (AtariHardDiskDriver driver = new AtariHardDiskDriver())
            {
                driver.Mount(new FileStream(disk, FileMode.Open), readOnly: false);
                driver.CreateDirectory("/C/AUTO");
                driver.WriteFile("/C/AUTO/COPY.PRG", AtariEmulator.CopyProgram(data.Length, "A:" + "\\IN.DAT", "\\OUT.DAT"));
            }

            string output = AtariEmulator.Run(_folder, "--acsi", "0=" + disk, "--disk-a", floppy);
            using AtariHardDiskDriver after = new AtariHardDiskDriver();
            after.Mount(new FileStream(disk, FileMode.Open), readOnly: true);
            Assert.That(after.GetMetadata("/C/OUT.DAT"), Is.Not.Null, "written by the Atari; " + output);
            Assert.That(after.ReadFile("/C/OUT.DAT"), Is.EqualTo(data));
            using IFileSystemDriver ours = Mount(File.ReadAllBytes(floppy));
            Assert.That(ours.ReadFile("/IN.DAT"), Is.EqualTo(data));
        }

        // Real disks, which are not in the repository: whatever is in them, each file is read or refused with a reason. When the
        // plain image of the same disk is beside it, with the same name and .st, each file must be the same there.
        [Test]
        public void RealDisks_AreReadOrRefusedWithAReason()
        {
            string folder = Environment.GetEnvironmentVariable("STX_DISKS") ?? string.Empty;
            if (folder.Length == 0)
            {
                Assert.Ignore("Set STX_DISKS to a folder with .stx files to run this test");
            }

            string[] files = Directory.GetFiles(folder, "*.stx");
            Assert.That(files, Is.Not.Empty);
            for (int i = 0; i < files.Length; i++)
            {
                byte[] file = File.ReadAllBytes(files[i]);
                if (Confidence(file) == 0)
                {
                    TestContext.Out.WriteLine(Path.GetFileName(files[i]) + ": no files");
                    continue;
                }

                using IFileSystemDriver driver = Mount(file);
                string plain = Path.ChangeExtension(files[i], ".st");
                using PcFloppyDriver? same = File.Exists(plain) ? new PcFloppyDriver() : null;
                same?.Mount(new MemoryStream(File.ReadAllBytes(plain)), readOnly: true);
                DirectoryEntry[] entries = driver.ListDirectory("/");
                if (same != null)
                {
                    Assert.That(entries, Has.Length.EqualTo(same.ListDirectory("/").Length), files[i]);
                }

                for (int j = 0; j < entries.Length; j++)
                {
                    string result = "folder";
                    if (!entries[j].Metadata.IsDirectory)
                    {
                        try
                        {
                            byte[] data = driver.ReadFile("/" + entries[j].Name);
                            result = data.Length + " bytes";
                            if (same != null)
                            {
                                Assert.That(data, Is.EqualTo(same.ReadFile("/" + entries[j].Name)), files[i] + " " + entries[j].Name);
                                result += ", as in the plain image";
                            }
                        }
                        catch (IOException problem)
                        {
                            result = problem.Message;
                        }
                    }

                    TestContext.Out.WriteLine(Path.GetFileName(files[i]) + " /" + entries[j].Name + ": " + result);
                }
            }
        }

        private static byte[] Disk(string layout, byte[] data)
        {
            byte[] disk = new AtariFloppyDriverProvider().CreateBlank(layout, new Dictionary<string, string> { { "volumeLabel", "Game" } });
            using PcFloppyDriver driver = new PcFloppyDriver();
            driver.Mount(new MemoryStream(disk), readOnly: false);
            driver.WriteFile("/IN.DAT", data);
            driver.CreateDirectory("/SUB");
            driver.WriteFile("/SUB/SMALL", new byte[] { 1, 2, 3 });
            return disk;
        }

        // Pasti File Documentation 0.5. The sectors of a list are in the order 1, 3, 5, ... 2, 4, as they can be on a track. The first
        // sector of side 0 of the bad track gets the status.
        private static byte[] ToStx(byte[] disk, Form form, int badTrack = -1, int status = 0)
        {
            int perTrack = disk[24] == 0 ? 9 : disk[24];
            int sides = disk[26] == 0 ? 2 : disk[26];
            int tracks = disk.Length / 512 / perTrack / sides;
            int shortSectors = 0;
            if (form == Form.ShortStart)
            {
                form = Form.BehindTheTrack;
                shortSectors = 1 + disk[22];
                disk = (byte[])disk.Clone();
                disk.AsSpan(512, disk[22] * 512).Clear();
            }

            using MemoryStream file = new MemoryStream();
            file.Write(Encoding.ASCII.GetBytes("RSY\0"));
            file.Write(new byte[] { 3, 0, 1, 0, 0, 0, (byte)(tracks * sides), 0, 1, 0, 0, 0 });
            for (int number = 0; number < tracks * sides; number++)
            {
                int track = number / sides;
                int side = number % sides;
                ReadOnlySpan<byte> data = disk.AsSpan(number * perTrack * 512, perTrack * 512);
                byte[] header = new byte[16];
                BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(8), (ushort)perTrack);

                // The length of the track. Without a list it is in bits (Hatari, stx.c, FDC_GetBytesPerTrack_STX), otherwise in bytes.
                BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(12), (ushort)(form == Form.Plain ? 6250 * 8 : 6250));
                header[14] = (byte)(track | side << 7);
                if (form == Form.Plain)
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(header, (uint)(16 + data.Length));
                    file.Write(header);
                    file.Write(data);
                    continue;
                }

                bool weak = track == badTrack && side == 0 && (status & WeakBits) != 0;
                byte[] image = new byte[6250];
                byte[] list = new byte[perTrack * 16];
                int place = 0;
                for (int first = 0; first < 2; first++)
                {
                    for (int sector = first; sector < perTrack; sector += 2)
                    {
                        // About 100 bytes of gap and address lie between two sectors. The image starts behind its own header of 2 or 4.
                        int at = perTrack > 9 ? 80 + place * 610 : 100 + place * 660;
                        data.Slice(sector * 512, 512).CopyTo(image.AsSpan(at));
                        Span<byte> entry = list.AsSpan(place * 16, 16);
                        int offset = form == Form.InTheTrack ? 4 + at : 2 + image.Length + sector * 512;
                        BinaryPrimitives.WriteUInt32LittleEndian(entry, (uint)offset);
                        BinaryPrimitives.WriteUInt16LittleEndian(entry.Slice(4), (ushort)((at - 50) * 8));
                        entry[8] = (byte)track;
                        entry[9] = (byte)side;
                        entry[10] = (byte)(sector + 1);
                        entry[11] = (byte)(number == 0 && sector < shortSectors ? 1 : 2);
                        BinaryPrimitives.WriteUInt16BigEndian(entry.Slice(12), Checksum(entry.Slice(8, 4)));
                        entry[14] = (byte)(track == badTrack && side == 0 && sector == 0 ? status : 0);
                        place++;
                    }
                }

                header[10] = (byte)(form == Form.InTheTrack ? 0xC1 : 0x61);
                int size = 16 + list.Length + (weak ? 512 : 0) + (form == Form.InTheTrack ? 4 + image.Length : 2 + image.Length + data.Length);
                BinaryPrimitives.WriteUInt32LittleEndian(header, (uint)size);
                BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), weak ? 512u : 0);
                file.Write(header);
                file.Write(list);
                file.Write(new byte[weak ? 512 : 0]);
                if (form == Form.InTheTrack)
                {
                    file.Write(new byte[2]); // where the first mark is
                }

                file.Write(new byte[] { (byte)image.Length, (byte)(image.Length >> 8) });
                file.Write(image);
                if (form == Form.BehindTheTrack)
                {
                    file.Write(data);
                }
            }

            return file.ToArray();
        }

        // CRC-CCITT over the three marks A1h, the mark FEh and the address, as the floppy controller makes it.
        private static ushort Checksum(ReadOnlySpan<byte> address)
        {
            byte[] bytes = { 0xA1, 0xA1, 0xA1, 0xFE, address[0], address[1], address[2], address[3] };
            int crc = 0xFFFF;
            for (int i = 0; i < bytes.Length; i++)
            {
                crc ^= bytes[i] << 8;
                for (int bit = 0; bit < 8; bit++)
                {
                    crc = (crc & 0x8000) != 0 ? crc << 1 ^ 0x1021 : crc << 1;
                }
            }

            return (ushort)crc;
        }

        private static IFileSystemDriver Mount(byte[] stx)
        {
            AtariStxDriver driver = new AtariStxDriver();
            driver.Mount(new MemoryStream(stx), readOnly: true);
            return driver;
        }

        private float Confidence(byte[] file)
        {
            string path = Path.Combine(_folder, "disk.stx");
            File.WriteAllBytes(path, file);
            DriverFactory factory = new DriverFactory();
            factory.Register(new AtariStxDriverProvider());
            return factory.GetDetectionConfidences(path).TryGetValue("Atari-STX", out float confidence) ? confidence : 0;
        }
    }
}
