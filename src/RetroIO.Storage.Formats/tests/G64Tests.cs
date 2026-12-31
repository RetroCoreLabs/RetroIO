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
using NUnit.Framework;
using RetroIO.Storage.Core;
using RetroIO.Storage.Formats.Drivers;
using RetroIO.Storage.Formats.Images;

namespace RetroIO.Storage.Formats.Tests
{
    /// <summary>
    /// Disk images of the Commodore 1541 with raw tracks (.g64): the tracks as they are in the file, and the files on them.
    /// </summary>
    /// <remarks>
    /// The images are made here from a .d64, by the VICE manual (section 17.3.1) and the block layout in gcr.c of VICE. With C1541 set, VICE's
    /// own program reads them too, and makes one for the driver.
    /// </remarks>
    [TestFixture]
    public sealed class G64Tests
    {
        private const int Places = 84;
        private const int LargestTrack = 7928;
        private const int FirstData = 12 + Places * 8;

        // What the drive writes for four bits: the table in the 1541's ROM, as in gcr.c of VICE.
        private static readonly int[] Code = { 0x0A, 0x0B, 0x12, 0x13, 0x0E, 0x0F, 0x16, 0x17, 0x09, 0x19, 0x1A, 0x1B, 0x0D, 0x1D, 0x1E, 0x15 };

        // Bytes on a track at 300 turns a minute for the zones 0 to 3, as VICE makes them.
        private static readonly int[] TrackBytes = { 6250, 6666, 7142, 7692 };

        /// <summary>
        /// What is wrong with one sector.
        /// </summary>
        public enum Fault
        {
            /// <summary>
            /// The checksum of the data.
            /// </summary>
            DataChecksum,

            /// <summary>
            /// The checksum of the header.
            /// </summary>
            HeaderChecksum,

            /// <summary>
            /// There is a header, and the next block is the next header.
            /// </summary>
            NoData,

            /// <summary>
            /// The header has another track number.
            /// </summary>
            OtherTrack,

            /// <summary>
            /// Zero bits in the data, where the drive reads something else each time.
            /// </summary>
            WeakBits,
        }

        // Turn: how many bits the start of each track is moved, so blocks begin inside a byte or go over the end of the track.
        [Test]
        public void Files_AreRead([Values(0, 3, 1000, 2500, 2503)] int turn)
        {
            byte[] big = CbmTestDisk.Content(1, 40000);
            byte[] small = CbmTestDisk.Content(2, 10);
            using IFileSystemDriver driver = Mount(ToG64(Disk(big, small), turn));
            Assert.That(driver.ListDirectory("/"), Has.Length.EqualTo(2));
            Assert.That(driver.ReadFile("/BIG"), Is.EqualTo(big));
            Assert.That(driver.ReadFile("/SMALL"), Is.EqualTo(small));
            Assert.That(driver.VolumeLabel, Is.EqualTo("TESTDISK"));
            Assert.That(driver.GetMetadata("/BIG")!.FileType, Is.EqualTo("PRG"));
        }

        [Test]
        public void EverySector_IsTheOneOfThePlainDisk()
        {
            byte[] plain = Disk(CbmTestDisk.Content(1, 100000), new byte[1]);
            using IFileSystemDriver driver = Mount(ToG64(plain, 5));
            BlockDeviceInfo info = driver.GetBlockDeviceInfo()!;
            Assert.That(info.TrackCount, Is.EqualTo(35));
            Assert.That(info.TotalBlocks, Is.EqualTo(683));
            byte[] sector = new byte[256];
            int at = 0;
            for (int track = 1; track <= 35; track++)
            {
                for (int i = 0; i < SectorsOn(track); i++, at += 256)
                {
                    driver.ReadBlock(BlockAddress.FromTrackSector((byte)track, (byte)i), sector);
                    Assert.That(sector, Is.EqualTo(plain.AsSpan(at, 256).ToArray()), "track " + track + " sector " + i);
                }
            }

            Assert.That(() => driver.ReadBlock(BlockAddress.FromTrackSector(18, 19), sector), Throws.InstanceOf<ArgumentException>());
            Assert.That(() => driver.ReadBlock(BlockAddress.FromTrackSector(36, 0), sector), Throws.InstanceOf<ArgumentException>());
        }

        // BIG begins on track 17, sector 0: the drive takes the tracks nearest to the directory first.
        [TestCase(Fault.DataChecksum, "has a wrong checksum")]
        [TestCase(Fault.HeaderChecksum, "has a header with a wrong checksum")]
        [TestCase(Fault.NoData, "has no data block after its header")]
        [TestCase(Fault.OtherTrack, "is not on the disk")]
        [TestCase(Fault.WeakBits, "has bits that are no data at byte 100")]
        public void SectorThatCannotBeRead_GivesAnError_AndTheOtherFilesStay(Fault fault, string reason)
        {
            byte[] small = CbmTestDisk.Content(2, 10);
            byte[] plain = Disk(CbmTestDisk.Content(1, 1000), small);
            int track;
            int sector;
            using (CommodoreDiskDriver whole = CbmTestDisk.Mount(CbmTestDisk.ToStream(plain)))
            {
                FileMetadata big = whole.GetMetadata("/BIG")!;
                track = Convert.ToInt32(big.GetProperty<object>("StartTrack"));
                sector = Convert.ToInt32(big.GetProperty<object>("StartSector"));
            }

            using IFileSystemDriver driver = Mount(ToG64(plain, 0, track, sector, fault));
            Assert.That(() => driver.ReadFile("/BIG"), Throws.TypeOf<IOException>().With.Message.StartsWith($"Sector {sector} of track {track} {reason}."));
            Assert.That(driver.ReadFile("/SMALL"), Is.EqualTo(small));
        }

        [Test]
        public void DiskWithoutADirectory_SaysWhichSectorIsMissing()
        {
            byte[] g64 = Empty();
            PutTrack(g64, 0, Filled(7692, 0x55), 3);
            CommodoreDiskDriver driver = new CommodoreDiskDriver();
            Assert.That(() => driver.Mount(new MemoryStream(g64), readOnly: true), Throws.TypeOf<IOException>().With.Message.Contains("Sector 0 of track 18 is not on the disk"));
        }

        [Test]
        public void TracksAfter35_CountWhenTheyHaveSectors([Values(36, 41)] int last)
        {
            byte[] g64 = ToG64(Disk(new byte[10], new byte[10]), 0);
            PutTrack(g64, (36 - 1) * 2, Filled(6250, 0xFF), 0); // only one bits: no sector
            PutTrack(g64, (last - 1) * 2, Track(last, new byte[17 * 256], 0, -1, Fault.NoData), 0);
            using IFileSystemDriver driver = Mount(g64);
            Assert.That(driver.GetBlockDeviceInfo()!.TrackCount, Is.EqualTo(last == 36 ? 40 : 42));
            Assert.That(driver.ReadBlock(BlockAddress.FromTrackSector((byte)last, 16), new byte[256]), Is.EqualTo(256));
        }

        [Test]
        public void NothingIsWritten()
        {
            byte[] g64 = ToG64(Disk(new byte[10], new byte[10]), 0);
            byte[] before = (byte[])g64.Clone();
            using (CommodoreDiskDriver driver = new CommodoreDiskDriver())
            {
                driver.Mount(new MemoryStream(g64), readOnly: false);
                Assert.That(driver.CanWrite, Is.False);
                Assert.That(driver.Capabilities & DriverCapabilities.AllChanges, Is.EqualTo(DriverCapabilities.None));
                Assert.Catch(() => driver.WriteFile("/A", new byte[1]));
                Assert.Catch(() => driver.DeleteFile("/BIG"));
                Assert.Catch(() => driver.RenameFile("/BIG", "/C"));
                Assert.Catch(() => driver.WriteRawName(0, new byte[16]));
                Assert.Catch(() => driver.WriteBlock(BlockAddress.FromTrackSector(1, 0), new byte[256]));
            }

            Assert.That(g64, Is.EqualTo(before));
            Assert.That(new G64DriverProvider().SupportsWrite, Is.False);
        }

        [Test]
        public void ClosingTheDriver_ClosesTheFile()
        {
            MemoryStream file = new MemoryStream(ToG64(Disk(new byte[10], new byte[10]), 0));
            CommodoreDiskDriver driver = new CommodoreDiskDriver();
            driver.Mount(file, readOnly: true);
            driver.Dispose();
            Assert.That(file.CanRead, Is.False);
        }

        [Test]
        public void TheFormat_IsRecognised_ByItsStart()
        {
            DriverFactory factory = new DriverFactory();
            factory.Register(new CommodoreDiskDriverProvider());
            factory.Register(new G64DriverProvider());
            using IFileSystemDriver? driver = factory.Detect(new MemoryStream(ToG64(Disk(new byte[10], new byte[10]), 0)));
            Assert.That(driver, Is.Not.Null);
            Assert.That(factory.Detect(new MemoryStream(new byte[333744])), Is.Null);
        }

        [Test]
        public void RawTracks_AreAsInTheFile()
        {
            byte[] g64 = Empty();
            byte[] whole = CbmTestDisk.Content(3, 7692);
            byte[] half = CbmTestDisk.Content(4, 6000);
            PutTrack(g64, 0, whole, 3);
            PutTrack(g64, 35, half, 1); // track 18.5
            G64Image image = G64Image.Read(g64);
            Assert.That(image.HalfTracks, Is.EqualTo(Places));
            Assert.That(image.LargestTrackBytes, Is.EqualTo(LargestTrack));
            Assert.That(image.TrackAt(0)!.Data.ToArray(), Is.EqualTo(whole));
            Assert.That(image.TrackAt(0)!.Length, Is.EqualTo(7692));
            Assert.That(image.TrackAt(0)!.SpeedZone, Is.EqualTo(3));
            Assert.That(image.TrackAt(0)!.SpeedMap.Length, Is.Zero);
            Assert.That(image.TrackAt(0)!.SpeedZoneAt(7691), Is.EqualTo(3));
            Assert.That(() => image.TrackAt(0)!.SpeedZoneAt(7692), Throws.InstanceOf<ArgumentOutOfRangeException>());
            Assert.That(image.TrackAt(35)!.Data.ToArray(), Is.EqualTo(half));
            Assert.That(image.TrackAt(35)!.SpeedZone, Is.EqualTo(1));
            Assert.That(image.TrackAt(1), Is.Null);
            Assert.That(() => image.TrackAt(Places), Throws.InstanceOf<ArgumentOutOfRangeException>());
            Assert.That(G64Image.Read(new MemoryStream(g64)).TrackAt(0)!.Data.ToArray(), Is.EqualTo(whole));
        }

        [Test]
        public void SpeedOfEachByte_IsRead()
        {
            byte[] map = CbmTestDisk.Content(5, LargestTrack / 4);
            map[0] = 0b11_10_01_00;
            byte[] g64 = new byte[Empty().Length + map.Length];
            Empty().CopyTo(g64, 0);
            map.CopyTo(g64, g64.Length - map.Length);
            PutTrack(g64, 2, new byte[7000], g64.Length - map.Length);
            G64Track track = G64Image.Read(g64).TrackAt(2)!;
            Assert.That(track.SpeedZone, Is.Null);
            Assert.That(track.SpeedMap.ToArray(), Is.EqualTo(map));
            Assert.That(new[] { track.SpeedZoneAt(0), track.SpeedZoneAt(1), track.SpeedZoneAt(2), track.SpeedZoneAt(3) }, Is.EqualTo(new[] { 3, 2, 1, 0 }));
            Assert.That(track.SpeedZoneAt(6999), Is.EqualTo(map[6999 / 4] & 3));
            G64Image cut = G64Image.Read(g64.AsSpan(0, g64.Length - 1));
            Assert.That(cut.TrackAt(2), Is.Null);
            Assert.That(cut.ProblemAt(2), Is.EqualTo("its speed map is not all in the file"));
        }

        [TestCase(5000)]
        [TestCase(7692)]
        [TestCase(LargestTrack)]
        public void WrittenTrack_GoesToItsOldPlace_AndTheRestStays(int length)
        {
            byte[] g64 = ToG64(Disk(new byte[10], new byte[10]), 0);
            byte[] data = CbmTestDisk.Content(6, length);
            byte[] expected = (byte[])g64.Clone();
            expected.AsSpan(FirstData + 4 * (LargestTrack + 2), LargestTrack + 2).Clear();
            PutTrack(expected, 4, data, 2);
            G64Image image = G64Image.Read(g64);
            image.WriteTrack(4, data, 2);
            Assert.That(image.TrackAt(4)!.Data.ToArray(), Is.EqualTo(data));
            Assert.That(image.TrackAt(4)!.SpeedZone, Is.EqualTo(2));
            Assert.That(Saved(image), Is.EqualTo(expected));
        }

        // As the drive does when a program writes to track 36 or to a half track of a disk that has none there.
        [Test]
        public void NewTrack_GoesBehindTheEnd_AndIsThenWrittenInPlace()
        {
            byte[] g64 = ToG64(Disk(new byte[10], new byte[10]), 0);
            G64Image image = G64Image.Read(g64);
            image.WriteTrack(70, CbmTestDisk.Content(6, 100), 0);
            image.WriteTrack(70, CbmTestDisk.Content(7, 6250), 1);
            byte[] saved = Saved(image);
            Assert.That(saved, Has.Length.EqualTo(g64.Length + LargestTrack + 2));
            Assert.That(saved.AsSpan(FirstData, g64.Length - FirstData).SequenceEqual(g64.AsSpan(FirstData)), Is.True);
            G64Image again = G64Image.Read(saved);
            Assert.That(again.TrackAt(70)!.Data.ToArray(), Is.EqualTo(CbmTestDisk.Content(7, 6250)));
            Assert.That(again.TrackAt(70)!.SpeedZone, Is.EqualTo(1));
            Assert.That(again.TrackAt(71), Is.Null);
        }

        // Two tracks without room between them, and a third entry that points to the second.
        [Test]
        public void TracksWithoutRoom_OrWithSharedData_AreNotDamaged([Values(0, 2, 4)] int place, [Values(50, 200)] int length)
        {
            byte[] g64 = new byte[FirstData + 2 * 102];
            Empty().AsSpan(0, FirstData).CopyTo(g64);
            byte[][] data = { CbmTestDisk.Content(1, 100), CbmTestDisk.Content(2, 100), CbmTestDisk.Content(2, 100) };
            for (int i = 0; i < 3; i++)
            {
                int at = FirstData + Math.Min(i, 1) * 102;
                BinaryPrimitives.WriteInt32LittleEndian(g64.AsSpan(12 + i * 2 * 4), at);
                g64[at] = 100;
                data[i].CopyTo(g64, at + 2);
            }

            G64Image image = G64Image.Read(g64);
            data[place / 2] = CbmTestDisk.Content(9, length);
            image.WriteTrack(place, data[place / 2], 3);
            G64Image again = G64Image.Read(Saved(image));
            for (int i = 0; i < 3; i++)
            {
                Assert.That(again.TrackAt(i * 2)!.Data.ToArray(), Is.EqualTo(data[i]), "place " + i * 2);
                Assert.That(again.TrackAt(i * 2)!.SpeedZone, Is.EqualTo(i * 2 == place ? 3 : 0));
            }
        }

        [Test]
        public void LastTrackOfAFileWithoutRoom_CanBecomeLonger()
        {
            byte[] g64 = new byte[FirstData + 102];
            Empty().AsSpan(0, FirstData).CopyTo(g64);
            BinaryPrimitives.WriteInt32LittleEndian(g64.AsSpan(12), FirstData);
            g64[FirstData] = 100;
            G64Image image = G64Image.Read(g64);
            image.WriteTrack(0, CbmTestDisk.Content(9, 7000), 3);
            byte[] saved = Saved(image);
            Assert.That(saved, Has.Length.EqualTo(FirstData + 7002));
            Assert.That(G64Image.Read(saved).TrackAt(0)!.Data.ToArray(), Is.EqualTo(CbmTestDisk.Content(9, 7000)));
        }

        [Test]
        public void SpeedOfEachByte_IsWritten()
        {
            byte[] first = CbmTestDisk.Content(5, LargestTrack / 4);
            byte[] second = CbmTestDisk.Content(6, LargestTrack / 4);
            G64Image image = G64Image.Read(Empty());
            image.WriteTrack(2, new byte[7000], first);
            int length = Saved(image).Length;
            image.WriteTrack(2, new byte[7000], second);
            Assert.That(Saved(image), Has.Length.EqualTo(length)); // the map is written in place
            G64Track track = G64Image.Read(Saved(image)).TrackAt(2)!;
            Assert.That(track.SpeedMap.ToArray(), Is.EqualTo(second));
            Assert.That(track.SpeedZone, Is.Null);
            image.WriteTrack(2, new byte[7000], 1);
            Assert.That(G64Image.Read(Saved(image)).TrackAt(2)!.SpeedZone, Is.EqualTo(1));
        }

        [Test]
        public void WrongTrack_IsRefused_AndNothingChanges()
        {
            byte[] g64 = ToG64(Disk(new byte[10], new byte[10]), 0);
            G64Image image = G64Image.Read(g64);
            Assert.That(() => image.WriteTrack(0, Array.Empty<byte>(), 3), Throws.ArgumentException);
            Assert.That(() => image.WriteTrack(0, new byte[LargestTrack + 1], 3), Throws.ArgumentException);
            Assert.That(() => image.WriteTrack(0, new byte[10], 4), Throws.InstanceOf<ArgumentOutOfRangeException>());
            Assert.That(() => image.WriteTrack(0, new byte[10], new byte[10]), Throws.ArgumentException);
            Assert.That(() => image.WriteTrack(Places, new byte[10], 3), Throws.InstanceOf<ArgumentOutOfRangeException>());
            Assert.That(() => image.WriteTrack(Places, new byte[10], new byte[LargestTrack / 4]), Throws.InstanceOf<ArgumentOutOfRangeException>());
            Assert.That(Saved(image), Is.EqualTo(g64));
        }

        [Test]
        public void DamagedFile_IsRefusedWithTheReason()
        {
            byte[] good = Empty();
            PutTrack(good, 3, new byte[7000], 2);
            Refused(new byte[100], "does not start with GCR-1541");
            Refused(Array.Empty<byte>(), "does not start with GCR-1541");
            Refused(good.AsSpan(0, 10).ToArray(), "its header is not all there");
            Refused(good.AsSpan(0, 100).ToArray(), "its list of tracks is not all there");
            Refused(good.AsSpan(0, 400).ToArray(), "its list of speeds is not all there");
            Refused(Changed(good, 8, 1), "has version 1");
        }

        // As the disk Sextett of the archive ftp.funet.fi, where tracks 23 to 42 have the length 5555h.
        [Test]
        public void TrackThatCannotBeRead_HasTheReason_AndTheOthersStay()
        {
            const int At = FirstData + 3 * (LargestTrack + 2);
            byte[] good = Empty();
            PutTrack(good, 0, new byte[7692], 3);
            PutTrack(good, 3, new byte[7000], 2);
            Bad(good.AsSpan(0, At + 7001).ToArray(), "it is not all in the file");
            Bad(good.AsSpan(0, At + 1).ToArray(), "it is not all in the file");
            Bad(Changed(good, 12 + 3 * 4 + 3, 0xFF), "it is not all in the file"); // an offset over 2 GB
            Bad(Changed(Changed(good, At, 0x55), At + 1, 0x55), "the file gives it 21845 bytes, and the largest track has 7928");
            Bad(Changed(Changed(good, At, 0), At + 1, 0), "the file gives it 0 bytes, and the largest track has 7928");
            Assert.That(G64Image.Read(good).ProblemAt(3), Is.Empty);
            Assert.That(G64Image.Read(good).ProblemAt(5), Is.Empty, "no track is no problem");
        }

        [Test]
        public void FilesOnOtherTracks_AreRead_WhenATrackIsBad()
        {
            byte[] small = CbmTestDisk.Content(2, 10);
            byte[] g64 = ToG64(Disk(CbmTestDisk.Content(1, 30000), small), 0);
            using CommodoreDiskDriver whole = (CommodoreDiskDriver)Mount(g64);
            int track = whole.GetMetadata("/BIG")!.GetProperty<byte>("StartTrack");
            Assert.That(whole.GetMetadata("/SMALL")!.GetProperty<byte>("StartTrack"), Is.Not.EqualTo(track));
            g64[FirstData + (track - 1) * 2 * (LargestTrack + 2) + 1] = 0xFF;
            using IFileSystemDriver driver = Mount(g64);
            Assert.That(driver.ReadFile("/SMALL"), Is.EqualTo(small));
            Assert.That(() => driver.ReadFile("/BIG"), Throws.TypeOf<IOException>().With.Message.Contains($"of track {track} cannot be read, like the whole track: the file gives it"));
        }

        // VICE's own program makes a disk for the driver, and reads one that is made here.
        [Test]
        public void C1541_ReadsTheSameFiles()
        {
            string c1541 = OutsideProgram.FromVariable("C1541");
            string folder = Directory.CreateTempSubdirectory("retroio-g64").FullName;
            try
            {
                byte[] big = CbmTestDisk.Content(7, 30000);
                byte[] other = CbmTestDisk.Content(8, 700);
                File.WriteAllBytes(Path.Combine(folder, "big.bin"), big);
                File.WriteAllBytes(Path.Combine(folder, "other.bin"), other);
                OutsideProgram.RunC1541(c1541, folder, "format \"vicedisk,01\" g64 vice.g64", "attach vice.g64", "write big.bin big", "write other.bin other");
                using (IFileSystemDriver driver = Mount(File.ReadAllBytes(Path.Combine(folder, "vice.g64"))))
                {
                    Assert.That(driver.ListDirectory("/"), Has.Length.EqualTo(2));
                    Assert.That(driver.ReadFile("/BIG"), Is.EqualTo(big));
                    Assert.That(driver.ReadFile("/OTHER"), Is.EqualTo(other));
                }

                File.WriteAllBytes(Path.Combine(folder, "ours.g64"), ToG64(Disk(big, other), 2503));
                OutsideProgram.RunC1541(c1541, folder, "attach ours.g64", "read big big.out", "read small small.out");
                CheckRead(folder, big, other);

                // Every track of the disk is written over with one of another disk.
                G64Image changed = G64Image.Read(ToG64(Disk(new byte[1], new byte[1]), 0));
                G64Image source = G64Image.Read(ToG64(Disk(other, big), 5));
                for (int track = 0; track < 35; track++)
                {
                    changed.WriteTrack(track * 2, source.TrackAt(track * 2)!.Data.Span, source.TrackAt(track * 2)!.SpeedZone!.Value);
                }

                File.WriteAllBytes(Path.Combine(folder, "ours.g64"), Saved(changed));
                OutsideProgram.RunC1541(c1541, folder, "attach ours.g64", "read small big.out", "read big small.out");
                CheckRead(folder, big, other);
            }
            finally
            {
                Directory.Delete(folder, recursive: true);
            }
        }

        // Disks that are not in the repository. Each file is read, or refused with the place and the reason. With C1541 set, what that
        // program can read must be the same.
        [Test]
        public void RealDisks_AreReadOrRefusedWithAReason()
        {
            string disks = Environment.GetEnvironmentVariable("G64_DISKS") ?? string.Empty;
            if (disks.Length == 0)
            {
                Assert.Ignore("Set G64_DISKS to a folder with .g64 files to run this test");
            }

            string c1541 = Environment.GetEnvironmentVariable("C1541") ?? string.Empty;
            string[] files = Directory.GetFiles(disks, "*.g64", SearchOption.AllDirectories);
            Assert.That(files, Is.Not.Empty);
            string folder = Directory.CreateTempSubdirectory("retroio-g64").FullName;
            try
            {
                for (int i = 0; i < files.Length; i++)
                {
                    // On a copy: the disks of others are only read.
                    byte[] file = File.ReadAllBytes(files[i]);
                    File.WriteAllBytes(Path.Combine(folder, "disk.g64"), file);
                    using IFileSystemDriver driver = Mount(file);
                    DirectoryEntry[] entries = driver.ListDirectory("/");
                    TestContext.Out.WriteLine(Path.GetFileName(files[i]) + ": " + driver.VolumeLabel + ", " + driver.GetBlockDeviceInfo()!.TrackCount + " tracks");
                    for (int j = 0; j < entries.Length; j++)
                    {
                        TestContext.Out.WriteLine("  " + entries[j].Name + ": " + ReadAndCompare(driver, entries[j].Metadata, c1541, folder));
                    }
                }
            }
            finally
            {
                Directory.Delete(folder, recursive: true);
            }
        }

        private static string ReadAndCompare(IFileSystemDriver driver, FileMetadata file, string c1541, string folder)
        {
            byte[] data;
            try
            {
                data = driver.ReadFile(file.Path);
            }
            catch (IOException problem)
            {
                Assert.That(problem.Message, Does.StartWith("Sector "));
                return problem.Message;
            }
            catch (InvalidDataException problem)
            {
                Assert.That(problem.Message, Does.StartWith("66, ILLEGAL TRACK OR SECTOR"));
                return problem.Message;
            }

            string output = Path.Combine(folder, "out");
            File.Delete(output);
            string name = file.Name;

            // c1541 takes the first file of that name, and a question mark for any character.
            if (File.Exists(c1541) && file.Path == "/" + name && name.IndexOfAny(new[] { '?', '*', '"' }) < 0)
            {
                OutsideProgram.RunC1541(c1541, folder, "attach disk.g64", "read \"" + name.ToLowerInvariant() + "\" out");
            }

            if (!File.Exists(output))
            {
                return data.Length + " bytes";
            }

            Assert.That(data, Is.EqualTo(File.ReadAllBytes(output)), name);
            return data.Length + " bytes, as c1541 reads it";
        }

        // The files that c1541 took out, which are then removed so that the next check does not see them.
        private static void CheckRead(string folder, byte[] big, byte[] small)
        {
            Assert.That(File.ReadAllBytes(Path.Combine(folder, "big.out")), Is.EqualTo(big));
            Assert.That(File.ReadAllBytes(Path.Combine(folder, "small.out")), Is.EqualTo(small));
            File.Delete(Path.Combine(folder, "big.out"));
            File.Delete(Path.Combine(folder, "small.out"));
        }

        // Over a longer file, of which nothing may be left.
        private static byte[] Saved(G64Image image)
        {
            MemoryStream stream = CbmTestDisk.ToStream(Filled(2000000, 0xEE));
            image.Save(stream);
            return stream.ToArray();
        }

        // Track 2.5 is bad, and track 1 is there.
        private static void Bad(byte[] file, string reason)
        {
            G64Image image = G64Image.Read(file);
            Assert.That(image.TrackAt(3), Is.Null);
            Assert.That(image.ProblemAt(3), Is.EqualTo(reason));
            Assert.That(image.TrackAt(0)!.Length, Is.EqualTo(7692));
            image.WriteTrack(3, new byte[6000], 1);
            Assert.That(image.ProblemAt(3), Is.Empty);
            Assert.That(G64Image.Read(Saved(image)).TrackAt(3)!.Length, Is.EqualTo(6000));
        }

        private static void Refused(byte[] file, string reason)
        {
            Assert.That(() => G64Image.Read(file), Throws.TypeOf<InvalidDataException>().With.Message.Contains(reason));
        }

        private static byte[] Changed(byte[] file, int at, byte value)
        {
            byte[] changed = (byte[])file.Clone();
            changed[at] = value;
            return changed;
        }

        private static IFileSystemDriver Mount(byte[] g64)
        {
            IFileSystemDriver driver = new G64DriverProvider().CreateDriver();
            driver.Mount(new MemoryStream(g64), readOnly: true);
            return driver;
        }

        // A plain disk with the files BIG and SMALL.
        private static byte[] Disk(byte[] big, byte[] small)
        {
            MemoryStream stream = CbmTestDisk.Blank(CbmDiskType.D64);
            using (CommodoreDiskDriver driver = CbmTestDisk.Mount(stream))
            {
                driver.WriteFile("/BIG", big);
                driver.WriteFile("/SMALL", small);
            }

            return stream.ToArray();
        }

        private static int ZoneOf(int track) => track <= 17 ? 3 : track <= 24 ? 2 : track <= 30 ? 1 : 0;

        private static int SectorsOn(int track) => track <= 17 ? 21 : track <= 24 ? 19 : track <= 30 ? 18 : 17;

        private static byte[] Filled(int length, byte value)
        {
            byte[] bytes = new byte[length];
            Array.Fill(bytes, value);
            return bytes;
        }

        // A file with room for every half track and no track in it.
        private static byte[] Empty()
        {
            byte[] g64 = new byte[FirstData + Places * (LargestTrack + 2)];
            "GCR-1541"u8.CopyTo(g64);
            g64[9] = Places;
            BinaryPrimitives.WriteUInt16LittleEndian(g64.AsSpan(10), LargestTrack);
            return g64;
        }

        private static void PutTrack(byte[] g64, int place, byte[] data, int speed)
        {
            int at = FirstData + place * (LargestTrack + 2);
            BinaryPrimitives.WriteInt32LittleEndian(g64.AsSpan(12 + place * 4), at);
            BinaryPrimitives.WriteInt32LittleEndian(g64.AsSpan(12 + (Places + place) * 4), speed);
            BinaryPrimitives.WriteUInt16LittleEndian(g64.AsSpan(at), (ushort)data.Length);
            data.CopyTo(g64, at + 2);
        }

        private static byte[] ToG64(byte[] d64, int turn, int badTrack = 0, int badSector = -1, Fault fault = Fault.NoData)
        {
            byte[] g64 = Empty();
            int at = 0;
            for (int track = 1; track <= 35; track++)
            {
                int length = SectorsOn(track) * 256;
                PutTrack(g64, (track - 1) * 2, Track(track, d64.AsSpan(at, length), turn, track == badTrack ? badSector : -1, fault), ZoneOf(track));
                at += length;
            }

            return g64;
        }

        private static byte[] Track(int track, ReadOnlySpan<byte> sectors, int turn, int badSector, Fault fault)
        {
            List<int> bits = new List<int>();
            for (int i = 0; i < SectorsOn(track); i++)
            {
                bool bad = i == badSector;
                int number = bad && fault == Fault.OtherTrack ? track + 1 : track;
                int sum = i ^ number ^ '0' ^ '1';
                AddSync(bits);
                AddBytes(bits, new byte[] { 0x08, (byte)(bad && fault == Fault.HeaderChecksum ? sum ^ 1 : sum), (byte)i, (byte)number, (byte)'0', (byte)'1', 0x0F, 0x0F });
                AddGap(bits, 9);
                if (bad && fault == Fault.NoData)
                {
                    continue;
                }

                byte[] block = new byte[260];
                block[0] = 0x07;
                sectors.Slice(i * 256, 256).CopyTo(block.AsSpan(1));
                for (int j = 1; j <= 256; j++)
                {
                    block[257] ^= block[j];
                }

                block[257] ^= (byte)(bad && fault == Fault.DataChecksum ? 1 : 0);
                AddSync(bits);
                int start = bits.Count;
                AddBytes(bits, block);
                for (int j = 0; bad && fault == Fault.WeakBits && j < 10; j++)
                {
                    bits[start + 101 * 10 + j] = 0; // byte 100 of the data, behind the 07h
                }

                AddGap(bits, 8);
            }

            byte[] raw = new byte[TrackBytes[ZoneOf(track)]];
            while (bits.Count < raw.Length * 8)
            {
                bits.Add(bits.Count & 1);
            }

            for (int i = 0; i < bits.Count; i++)
            {
                int to = (i + bits.Count - turn) % bits.Count;
                raw[to >> 3] |= (byte)(bits[i] << (7 - (to & 7)));
            }

            return raw;
        }

        // The drive writes 40 one bits.
        private static void AddSync(List<int> bits)
        {
            for (int i = 0; i < 40; i++)
            {
                bits.Add(1);
            }
        }

        private static void AddGap(List<int> bits, int bytes)
        {
            for (int i = 0; i < bytes * 8; i++)
            {
                bits.Add(i & 1);
            }
        }

        private static void AddBytes(List<int> bits, byte[] bytes)
        {
            for (int i = 0; i < bytes.Length; i++)
            {
                int code = Code[bytes[i] >> 4] << 5 | Code[bytes[i] & 15];
                for (int j = 9; j >= 0; j--)
                {
                    bits.Add(code >> j & 1);
                }
            }
        }
    }
}
