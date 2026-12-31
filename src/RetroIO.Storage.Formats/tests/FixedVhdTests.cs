//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Buffers.Binary;
using System.IO;
using NUnit.Framework;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;
using RetroIO.Storage.Formats.Drivers;
using RetroIO.Storage.Formats.Images;

namespace RetroIO.Storage.Formats.Tests
{
    /// <summary>
    /// Tests for PC hard-disk images kept as raw <c>.img</c>, raw <c>.hdd</c> and fixed <c>.vhd</c>,
    /// and for the converter between raw and fixed VHD.
    /// </summary>
    /// <remarks>
    /// Every image is built by the test in its own temporary folder (an MBR with one FAT16 partition,
    /// from <see cref="PcImageFactory"/>); no real disk image is touched. The VHD footer is written by
    /// the test itself, byte by byte, with the same field values RetroCore's PC/AT hard-disk code
    /// writes (creator "rcl ", host "Wi2k", the spec's checksum), so a disk made there is shown to open
    /// here without the test leaning on RetroIO's own footer writer.
    /// </remarks>
    [TestFixture]
    public class FixedVhdTests
    {
        private string _dir = string.Empty;

        [SetUp]
        public void SetUp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "retroio-vhd-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_dir))
            {
                Directory.Delete(_dir, recursive: true);
            }
        }

        // ---------------------------------------------------------------------------------------
        // Opening the three formats
        // ---------------------------------------------------------------------------------------

        [TestCase(".img")]
        [TestCase(".hdd")]
        [TestCase(".vhd")]
        public void EachFormat_ListsPartition_WritesOverwritesReadsAndDeletes(string extension)
        {
            string path = MakeDisk("DISK" + extension, extension == ".vhd");

            byte[] first = Pattern(5000, 1);
            byte[] second = Pattern(3000, 7);
            using (IFileSource v = Open(path, readOnly: false))
            {
                Assert.That(((DriverFileSource)v).Driver.FileSystemType, Is.EqualTo("FAT16"));
                Assert.That(v.ListAsync("/").GetAwaiter().GetResult(), Is.Empty);
                Write(v, "/HELLO.TXT", first);
                Assert.That(Read(v, "/HELLO.TXT"), Is.EqualTo(first));
                Write(v, "/HELLO.TXT", second);
                Assert.That(Read(v, "/HELLO.TXT"), Is.EqualTo(second));
                Write(v, "/GONE.BIN", first);
                v.DeleteAsync("/GONE.BIN").GetAwaiter().GetResult();
            }

            // Open again: what was written is on the file.
            using IFileSource w = Open(path, readOnly: true);
            Assert.That(w.ListAsync("/").GetAwaiter().GetResult().Count, Is.EqualTo(1));
            Assert.That(Read(w, "/HELLO.TXT"), Is.EqualTo(second));
        }

        [Test]
        public void Vhd_PartitionTableIsListed()
        {
            string path = MakeDisk("DISK.vhd", vhd: true);
            Assert.That(Partitions.PartitionDetectionService.DetectMbrPartitions(path).Count, Is.EqualTo(1));

            using Stream disk = DiskImageFile.Open(path, FileAccess.Read, FileShare.Read);
            PcFloppyDriver driver = new PcFloppyDriver();
            ((IPartitionProvider)driver).SelectPartition("0");
            driver.Mount(disk, readOnly: true);
            Assert.That(driver.SupportsPartitions(), Is.True);
            Assert.That(driver.ListPartitions().Count, Is.EqualTo(1));
            Assert.That(driver.FileSystemType, Is.EqualTo("FAT16"));
            driver.Dispose();
        }

        [Test]
        public void Vhd_FooterIsByteForByteUnchangedAfterWrites()
        {
            string path = MakeDisk("DISK.vhd", vhd: true);
            byte[] footerBefore = Tail(path, FixedVhd.FooterBytes);

            using (IFileSource v = Open(path, readOnly: false))
            {
                for (int i = 0; i < 20; i++)
                {
                    Write(v, "/F" + i + ".BIN", Pattern(20000, i));
                }
            }

            Assert.That(Tail(path, FixedVhd.FooterBytes), Is.EqualTo(footerBefore));
        }

        [Test]
        public void Vhd_StreamEndsBeforeFooter_LastSectorWritable_PastItRefused()
        {
            string path = MakeDisk("DISK.vhd", vhd: true);
            long fileBytes = new FileInfo(path).Length;
            byte[] footerBefore = Tail(path, FixedVhd.FooterBytes);

            using (Stream disk = DiskImageFile.Open(path, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.That(disk.Length, Is.EqualTo(fileBytes - FixedVhd.FooterBytes));
                disk.Position = disk.Length - 512;
                disk.Write(Pattern(512, 3), 0, 512);
                Assert.Throws<IOException>(() => disk.Write(new byte[1], 0, 1));
            }

            Assert.That(new FileInfo(path).Length, Is.EqualTo(fileBytes));
            Assert.That(Tail(path, FixedVhd.FooterBytes), Is.EqualTo(footerBefore));
        }

        [Test]
        public void Vhd_RecognisedByFooterNotByName()
        {
            // A fixed VHD under the name .img still opens without its footer.
            string path = MakeDisk("REALLYVHD.img", vhd: true);
            using Stream disk = DiskImageFile.Open(path, FileAccess.Read, FileShare.Read);
            Assert.That(disk.Length, Is.EqualTo(new FileInfo(path).Length - FixedVhd.FooterBytes));
        }

        [Test]
        public void RawImage_OpensWhole()
        {
            string path = MakeDisk("DISK.img", vhd: false);
            using Stream disk = DiskImageFile.Open(path, FileAccess.Read, FileShare.Read);
            Assert.That(disk.Length, Is.EqualTo(new FileInfo(path).Length));
        }

        [Test]
        public void Probe_ReadsRetroCoreStyleFooter()
        {
            string path = MakeDisk("DISK.vhd", vhd: true);
            using FileStream file = File.OpenRead(path);
            Assert.That(FixedVhd.Probe(file, out FixedVhdFooter footer, out string? problem), Is.EqualTo(VhdProbeResult.Fixed), problem);
            Assert.That(footer.DiskBytes, Is.EqualTo(file.Length - 512));
            Assert.That(footer.Geometry.Cylinders, Is.EqualTo(TestCylinders));
            Assert.That(footer.Geometry.Heads, Is.EqualTo(TestHeads));
            Assert.That(footer.Geometry.SectorsPerTrack, Is.EqualTo(TestSectors));
        }

        [Test]
        public void BadCookie_IsARawImage()
        {
            string path = MakeDisk("DISK.vhd", vhd: true);
            PatchFooterByte(path, 7, (byte)'y', fixChecksum: true);   // "conectiy"
            using FileStream file = File.OpenRead(path);
            Assert.That(FixedVhd.Probe(file, out _, out _), Is.EqualTo(VhdProbeResult.NotVhd));
        }

        [Test]
        public void BadChecksum_IsRefusedByName()
        {
            string path = MakeDisk("DISK.vhd", vhd: true);
            PatchFooterByte(path, 200, 0x55, fixChecksum: false);
            InvalidDataException ex = Assert.Throws<InvalidDataException>(() => DiskImageFile.Open(path, FileAccess.Read, FileShare.Read).Dispose())!;
            Assert.That(ex.Message, Does.Contain("checksum"));
        }

        [TestCase(3u, "dynamic")]
        [TestCase(4u, "differencing")]
        public void NonFixedVhd_IsRefusedByName(uint diskType, string word)
        {
            string path = MakeDisk("DISK.vhd", vhd: true);
            PatchFooterByte(path, 63, (byte)diskType, fixChecksum: true);
            InvalidDataException ex = Assert.Throws<InvalidDataException>(() => DiskImageFile.Open(path, FileAccess.Read, FileShare.Read).Dispose())!;
            Assert.That(ex.Message, Does.Contain(word));
        }

        [Test]
        public void NonFixedVhd_MountIsRefusedWithTheReason()
        {
            string path = MakeDisk("DISK.vhd", vhd: true);
            PatchFooterByte(path, 63, 3, fixChecksum: true);
            FileSourceException ex = Assert.Throws<FileSourceException>(() => Open(path, readOnly: true))!;
            Assert.That(ex.Message, Does.Contain("dynamic"));
        }

        [Test]
        public void BuildFooter_MatchesHandBuiltFooterExceptCreatorTimeAndId()
        {
            // RetroIO's writer and the test's hand-built footer agree on every field the spec fixes.
            byte[] mine = FixedVhd.BuildFooter(TestDiskBytes, TestCylinders, TestHeads, TestSectors, Guid.Empty, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            byte[] spec = HandBuiltFooter(TestDiskBytes, TestCylinders, TestHeads, TestSectors);
            for (int i = 0; i < 512; i++)
            {
                bool varies = (i >= 24 && i < 32) || (i >= 64 && i < 84);   // time, creator, checksum, id
                if (!varies)
                {
                    Assert.That(mine[i], Is.EqualTo(spec[i]), "footer byte " + i);
                }
            }
            Assert.That(BinaryPrimitives.ReadUInt32BigEndian(mine.AsSpan(64)), Is.EqualTo(SpecChecksum(mine)));
        }

        [Test]
        public void ComputeGeometry_FollowsSpecAppendix()
        {
            // 20 MB = 40960 sectors: 17 sectors, 4 heads, 602 cylinders by the appendix.
            DiskGeometry g = FixedVhd.ComputeGeometry(40960);
            Assert.That(g.ToString(), Is.EqualTo("602/4/17"));
        }

        // ---------------------------------------------------------------------------------------
        // Converter
        // ---------------------------------------------------------------------------------------

        [Test]
        public void Convert_RawToVhdToRaw_IsByteIdentical()
        {
            string raw = MakeDisk("DISK.img", vhd: false);
            string vhd = Path.Combine(_dir, "OUT.vhd");
            string back = Path.Combine(_dir, "BACK.hdd");

            Assert.That(DiskImageConverter.Convert(raw, vhd, null), Is.True);
            Assert.That(DiskImageConverter.Convert(vhd, back, null), Is.False);

            Assert.That(File.ReadAllBytes(back), Is.EqualTo(File.ReadAllBytes(raw)));
        }

        [Test]
        public void Convert_RawToVhd_FooterChecksOut()
        {
            string raw = MakeDisk("DISK.img", vhd: false);
            string vhd = Path.Combine(_dir, "OUT.vhd");
            DiskImageConverter.RawToFixedVhd(raw, vhd, null);

            byte[] tail = Tail(vhd, 512);
            Assert.That(System.Text.Encoding.ASCII.GetString(tail, 0, 8), Is.EqualTo("conectix"));
            Assert.That(BinaryPrimitives.ReadUInt32BigEndian(tail.AsSpan(64)), Is.EqualTo(SpecChecksum(tail)));
            Assert.That(BinaryPrimitives.ReadUInt32BigEndian(tail.AsSpan(60)), Is.EqualTo(2u));
            Assert.That(BinaryPrimitives.ReadUInt64BigEndian(tail.AsSpan(48)), Is.EqualTo((ulong)new FileInfo(raw).Length));
            Assert.That(BinaryPrimitives.ReadUInt64BigEndian(tail.AsSpan(40)), Is.EqualTo((ulong)new FileInfo(raw).Length));
            // Geometry read from the partition table: 615/4/17.
            Assert.That(DiskImageConverter.TryDetectGeometry(raw, out DiskGeometry g), Is.True);
            Assert.That(g.ToString(), Is.EqualTo("615/4/17"));
            Assert.That(BinaryPrimitives.ReadUInt16BigEndian(tail.AsSpan(56)), Is.EqualTo((ushort)g.Cylinders));
            Assert.That(tail[58], Is.EqualTo((byte)g.Heads));
            Assert.That(tail[59], Is.EqualTo((byte)g.SectorsPerTrack));
            Assert.That(File.ReadAllBytes(vhd).AsSpan(0, (int)new FileInfo(raw).Length).SequenceEqual(File.ReadAllBytes(raw)), Is.True);
        }

        [Test]
        public void Convert_FileWrittenBefore_ReadsBackAfter()
        {
            string raw = MakeDisk("DISK.img", vhd: false);
            byte[] data = Pattern(12345, 9);
            using (IFileSource v = Open(raw, readOnly: false))
            {
                Write(v, "/KEEP.DAT", data);
            }

            string vhd = Path.Combine(_dir, "OUT.vhd");
            DiskImageConverter.RawToFixedVhd(raw, vhd, null);
            using (IFileSource w = Open(vhd, readOnly: true))
            {
                Assert.That(Read(w, "/KEEP.DAT"), Is.EqualTo(data));
            }
        }

        [Test]
        public void Convert_SourceHeldOpenForWritingByAnotherProgram_StillConverts()
        {
            // As an emulator holds a mounted disk: open for writing, others may only read.
            string raw = MakeDisk("DISK.img", vhd: false);
            using FileStream held = new FileStream(raw, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
            string vhd = Path.Combine(_dir, "OUT.vhd");
            DiskImageConverter.RawToFixedVhd(raw, vhd, null);
            string back = Path.Combine(_dir, "BACK.img");
            DiskImageConverter.FixedVhdToRaw(vhd, back);
            Assert.That(new FileInfo(back).Length, Is.EqualTo(held.Length));
        }

        [Test]
        public void Convert_GivenGeometry_IsRecorded()
        {
            string raw = MakeDisk("DISK.img", vhd: false);
            string vhd = Path.Combine(_dir, "OUT.vhd");
            DiskImageConverter.RawToFixedVhd(raw, vhd, new DiskGeometry(100, 8, 33));
            Assert.That(DiskImageConverter.TryDetectGeometry(vhd, out DiskGeometry g), Is.True);
            Assert.That(g.ToString(), Is.EqualTo("100/8/33"));
        }

        [Test]
        public void Convert_RefusesExistingTarget_AndLeavesItAlone()
        {
            string raw = MakeDisk("DISK.img", vhd: false);
            string target = Path.Combine(_dir, "THERE.vhd");
            File.WriteAllBytes(target, new byte[] { 1, 2, 3 });
            IOException ex = Assert.Throws<IOException>(() => DiskImageConverter.Convert(raw, target, null))!;
            Assert.That(ex.Message, Does.Contain("always writes a new file"));
            Assert.That(File.ReadAllBytes(target), Is.EqualTo(new byte[] { 1, 2, 3 }));
        }

        [Test]
        public void Convert_RefusesSourceThatIsNotWholeSectors()
        {
            string bad = Path.Combine(_dir, "BAD.img");
            File.WriteAllBytes(bad, new byte[1000]);
            string target = Path.Combine(_dir, "OUT.vhd");
            InvalidDataException ex = Assert.Throws<InvalidDataException>(() => DiskImageConverter.Convert(bad, target, null))!;
            Assert.That(ex.Message, Does.Contain("512-byte sectors"));
            Assert.That(File.Exists(target), Is.False);
        }

        [Test]
        public void Convert_RefusesDamagedVhd()
        {
            string vhd = MakeDisk("DISK.vhd", vhd: true);
            PatchFooterByte(vhd, 200, 0x55, fixChecksum: false);
            string target = Path.Combine(_dir, "OUT.img");
            InvalidDataException ex = Assert.Throws<InvalidDataException>(() => DiskImageConverter.Convert(vhd, target, null))!;
            Assert.That(ex.Message, Does.Contain("checksum"));
            Assert.That(File.Exists(target), Is.False);
        }

        [Test]
        public void Convert_RawWithoutGeometry_AsksForIt()
        {
            string blank = Path.Combine(_dir, "BLANK.img");
            File.WriteAllBytes(blank, new byte[512 * 100]);
            string target = Path.Combine(_dir, "OUT.vhd");
            InvalidDataException ex = Assert.Throws<InvalidDataException>(() => DiskImageConverter.RawToFixedVhd(blank, target, null))!;
            Assert.That(ex.Message, Does.Contain("cylinders, heads and sectors"));
            Assert.That(File.Exists(target), Is.False);
        }

        [Test]
        public void TryDetectGeometry_FromFatBootSector()
        {
            // A DOS 1.44 MB boot sector: jump, 512 bytes per sector, 18 sectors per track, 2 heads.
            byte[] floppy = new byte[512];
            floppy[0] = 0xEB;
            floppy[1] = 0x3C;
            floppy[2] = 0x90;
            floppy[12] = 2;     // 512 bytes per sector
            floppy[24] = 18;
            floppy[26] = 2;
            floppy[510] = 0x55;
            floppy[511] = 0xAA;
            Assert.That(DiskImageConverter.TryDetectGeometry(floppy, 2880, out DiskGeometry g), Is.True);
            Assert.That(g.ToString(), Is.EqualTo("80/2/18"));
        }

        [Test]
        public void TryDetectGeometry_FromPartitionTable()
        {
            // 300/16/63: partition from sector 63 to the last sector; end position 299/15/63.
            byte[] sector = Mbr(start: 63, count: 300 * 16 * 63 - 63, endCylinder: 299, endHead: 15, endSector: 63);
            Assert.That(DiskImageConverter.TryDetectGeometry(sector, 16 * 63 * 300, out DiskGeometry g), Is.True);
            Assert.That(g.ToString(), Is.EqualTo("300/16/63"));
        }

        [Test]
        public void TryDetectGeometry_TheMsDos622DiskOfRetroCore()
        {
            // The partition entry of RetroCore's MS-DOS 6.22 disk, as read from it: 80 01 01 00 06 07 D1 FE
            // 11 00 00 00 67 1F 02 00, on a 139264-sector disk. That is 1024/8/17.
            byte[] sector = new byte[512];
            byte[] entry = { 0x80, 0x01, 0x01, 0x00, 0x06, 0x07, 0xD1, 0xFE, 0x11, 0x00, 0x00, 0x00, 0x67, 0x1F, 0x02, 0x00 };
            entry.CopyTo(sector, 446);
            sector[510] = 0x55;
            sector[511] = 0xAA;
            Assert.That(DiskImageConverter.TryDetectGeometry(sector, 139264, out DiskGeometry g), Is.True);
            Assert.That(g.ToString(), Is.EqualTo("1024/8/17"));
        }

        [Test]
        public void TryDetectGeometry_LbaFillerIsNotAShape()
        {
            // FE FF FF ("use the sector numbers") read as a position would say 255 heads, 63 sectors.
            byte[] disk = PcImageFactory.CreateBlankHardDisk(PcHddPreset.At20MB);
            byte[] sector = new byte[512];
            Array.Copy(disk, sector, 512);
            Assert.That(sector[446 + 5], Is.EqualTo(0xFE), "the factory still writes the filler");
            Assert.That(DiskImageConverter.TryDetectGeometry(sector, disk.Length / 512, out _), Is.False);
            string path = Path.Combine(_dir, "FILLER.img");
            File.WriteAllBytes(path, disk);
            Assert.That(DiskImageConverter.TryDetectGeometry(path, out DiskGeometry g), Is.True, "from the boot sector of the partition");
            Assert.That(g.ToString(), Is.EqualTo("615/4/17"));

            // A disk made before 27 December 2026 has no geometry there either.
            disk.AsSpan(17 * 512 + 24, 4).Clear();
            File.WriteAllBytes(path, disk);
            Assert.That(DiskImageConverter.TryDetectGeometry(path, out _), Is.False);
        }

        [Test]
        public void TryDetectGeometry_CappedAtCylinder1023_OnALargeDisk()
        {
            // An 8 GB partition: the end position stops at 1023/254/63, the sectors go further.
            long total = 16450560L;     // 1024 x 255 x 63
            byte[] sector = Mbr(start: 63, count: (uint)(total * 2 - 63), endCylinder: 1023, endHead: 254, endSector: 63);
            Assert.That(DiskImageConverter.TryDetectGeometry(sector, total * 2, out DiskGeometry g), Is.True);
            Assert.That(g.Heads + "/" + g.SectorsPerTrack, Is.EqualTo("255/63"));
        }

        [Test]
        public void TryDetectGeometry_FromThePartitionsBootSector_WhenTheTableHasFiller()
        {
            byte[] sector = Mbr(start: 17, count: 1000, endCylinder: 1023, endHead: 254, endSector: 63);
            byte[] boot = new byte[512];
            boot[0] = 0xEB;
            boot[12] = 2;
            boot[24] = 17;
            boot[26] = 6;
            boot[510] = 0x55;
            boot[511] = 0xAA;
            Assert.That(DiskImageConverter.TryDetectGeometry(sector, boot, 615 * 6 * 17, out DiskGeometry g), Is.True);
            Assert.That(g.ToString(), Is.EqualTo("615/6/17"));
        }

        private static byte[] Mbr(uint start, uint count, int endCylinder, int endHead, int endSector)
        {
            byte[] sector = new byte[512];
            sector[510] = 0x55;
            sector[511] = 0xAA;
            sector[446 + 4] = 0x06;
            sector[446 + 5] = (byte)endHead;
            sector[446 + 6] = (byte)(endSector | ((endCylinder >> 8) << 6));
            sector[446 + 7] = (byte)endCylinder;
            BinaryPrimitives.WriteUInt32LittleEndian(sector.AsSpan(446 + 8), start);
            BinaryPrimitives.WriteUInt32LittleEndian(sector.AsSpan(446 + 12), count);
            return sector;
        }
        // ---------------------------------------------------------------------------------------
        // Helpers
        // ---------------------------------------------------------------------------------------

        // The geometry the hand-built footer records (PcImageFactory's 20 MB AT disk).
        private const int TestCylinders = 615;
        private const int TestHeads = 4;
        private const int TestSectors = 17;
        private static readonly long TestDiskBytes = PcImageFactory.CreateBlankHardDisk(PcHddPreset.At20MB).Length;

        // Opens the image's first MBR partition through the disk image source, as a program would.
        private static IFileSource Open(string path, bool readOnly)
        {
            DriverFactory factory = new DriverFactory();
            factory.Register(new PcFloppyDriverProvider());
            return DiskImageFileSource.Open(factory, path, readOnly, null, "0");
        }

        private static void Write(IFileSource source, string path, byte[] data)
        {
            source.WriteAsync(path, new MemoryStream(data)).GetAwaiter().GetResult();
        }

        private static byte[] Read(IFileSource source, string path)
        {
            using Stream s = source.OpenReadAsync(path).GetAwaiter().GetResult();
            using MemoryStream copy = new MemoryStream();
            s.CopyTo(copy);
            return copy.ToArray();
        }

        private string MakeDisk(string name, bool vhd)
        {
            byte[] disk = WithRealChs(PcImageFactory.CreateBlankHardDisk(PcHddPreset.At20MB, "TESTHDD"));
            string path = Path.Combine(_dir, name);
            using FileStream fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            fs.Write(disk, 0, disk.Length);
            if (vhd)
            {
                byte[] footer = HandBuiltFooter(disk.Length, TestCylinders, TestHeads, TestSectors);
                fs.Write(footer, 0, footer.Length);
            }
            return path;
        }

        // PcImageFactory writes the filler FE FF FF in the partition table's start and end positions.
        // Real disks carry the real positions (MS-DOS 6.22, Windows 95 and PC-DOS 3.3 disks read
        // 2026-11-19 all do), so the test disk gets them: start cylinder 0 head 1 sector 1, end
        // cylinder 614 head 3 sector 17 for 615/4/17.
        private static byte[] WithRealChs(byte[] disk)
        {
            disk[446 + 1] = 1;      // start head
            disk[446 + 2] = 1;      // start sector, cylinder bits 8-9 = 0
            disk[446 + 3] = 0;      // start cylinder
            disk[446 + 5] = 3;      // end head
            disk[446 + 6] = 0x91;   // end sector 17, cylinder bits 8-9 = 2 (614 = 0x266)
            disk[446 + 7] = 0x66;   // end cylinder bits 0-7
            return disk;
        }

        // The footer RetroCore's PC/AT code writes, built here field by field from the spec.
        private static byte[] HandBuiltFooter(long diskBytes, int cylinders, int heads, int sectors)
        {
            byte[] f = new byte[512];
            System.Text.Encoding.ASCII.GetBytes("conectix").CopyTo(f, 0);
            BinaryPrimitives.WriteUInt32BigEndian(f.AsSpan(8), 0x00000002);
            BinaryPrimitives.WriteUInt32BigEndian(f.AsSpan(12), 0x00010000);
            BinaryPrimitives.WriteUInt64BigEndian(f.AsSpan(16), ulong.MaxValue);
            BinaryPrimitives.WriteUInt32BigEndian(f.AsSpan(24), 600000000);
            System.Text.Encoding.ASCII.GetBytes("rcl ").CopyTo(f, 28);
            BinaryPrimitives.WriteUInt32BigEndian(f.AsSpan(32), 0x00010000);
            BinaryPrimitives.WriteUInt32BigEndian(f.AsSpan(36), 0x5769326B);
            BinaryPrimitives.WriteUInt64BigEndian(f.AsSpan(40), (ulong)diskBytes);
            BinaryPrimitives.WriteUInt64BigEndian(f.AsSpan(48), (ulong)diskBytes);
            BinaryPrimitives.WriteUInt16BigEndian(f.AsSpan(56), (ushort)cylinders);
            f[58] = (byte)heads;
            f[59] = (byte)sectors;
            BinaryPrimitives.WriteUInt32BigEndian(f.AsSpan(60), 2);
            Guid.NewGuid().TryWriteBytes(f.AsSpan(68, 16), bigEndian: true, out _);
            BinaryPrimitives.WriteUInt32BigEndian(f.AsSpan(64), SpecChecksum(f));
            return f;
        }

        // The spec's checksum, written out again here so the test does not use the code it checks.
        private static uint SpecChecksum(byte[] footer)
        {
            uint sum = 0;
            for (int i = 0; i < footer.Length; i++)
            {
                if (i < 64 || i >= 68)
                {
                    sum += footer[i];
                }
            }
            return ~sum;
        }

        private static void PatchFooterByte(string path, int offset, byte value, bool fixChecksum)
        {
            byte[] all = File.ReadAllBytes(path);
            int start = all.Length - 512;
            all[start + offset] = value;
            if (fixChecksum)
            {
                byte[] f = new byte[512];
                Array.Copy(all, start, f, 0, 512);
                BinaryPrimitives.WriteUInt32BigEndian(all.AsSpan(start + 64), SpecChecksum(f));
            }
            File.WriteAllBytes(path, all);
        }

        private static byte[] Tail(string path, int count)
        {
            byte[] all = File.ReadAllBytes(path);
            byte[] t = new byte[count];
            Array.Copy(all, all.Length - count, t, 0, count);
            return t;
        }

        private static byte[] Pattern(int length, int seed)
        {
            byte[] b = new byte[length];
            for (int i = 0; i < length; i++)
            {
                b[i] = (byte)(i * 31 + seed);
            }
            return b;
        }
    }
}
