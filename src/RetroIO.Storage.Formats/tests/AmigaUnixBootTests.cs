//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;
using NUnit.Framework;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;
using RetroIO.Storage.Formats.Drivers;

namespace RetroIO.Storage.Formats.Tests
{
    /// <summary>
    /// Reading the boot floppy of Amiga Unix.
    /// </summary>
    [TestFixture]
    [Category("Unix")]
    public sealed class AmigaUnixBootTests
    {
        private const int FloppySize = 901120;

        [Test]
        public void Programs_AreShownAsFiles_TheKernelUnpacked()
        {
            using AmigaUnixBootDriver driver = Mount(Floppy());
            DirectoryEntry[] entries = driver.ListDirectory("/");
            Assert.That(entries, Has.Length.EqualTo(2));
            Assert.That(entries[0].Name, Is.EqualTo("loader"));
            Assert.That(entries[1].Name, Is.EqualTo("kernel"));
            Assert.That(entries[1].Metadata!.Size, Is.EqualTo(3));
            Assert.That(entries[1].Metadata!.ModifiedTime, Is.Null, "the floppy has no times");
            Assert.That(Encoding.ASCII.GetString(driver.ReadFile("/loader")), Is.EqualTo("load"));
            Assert.That(Encoding.ASCII.GetString(driver.ReadFile("/kernel")), Is.EqualTo("abc"));
            Assert.That(driver.VolumeLabel, Is.Empty);
            Assert.That(driver.GetVolumeInfo()!.Sections[1].Fields[3].Value, Is.EqualTo("right"));
            Assert.Throws<UnauthorizedAccessException>(() => driver.WriteFile("/new", new byte[1]));
        }

        [Test]
        public void Damage_IsSaid()
        {
            byte[] floppy = Floppy();
            floppy[1536] ^= 1;
            using (AmigaUnixBootDriver driver = Mount(floppy))
            {
                Assert.That(driver.VolumeLabel, Does.Contain("CHECKSUM"));
                Assert.That(driver.ReadFile("/loader"), Has.Length.EqualTo(4), "the loader of Amiga Unix only warns too");
            }

            floppy = Floppy();
            Long(floppy, 1540 + 12, 4); // one byte more than there is
            using (AmigaUnixBootDriver driver = Mount(floppy))
            {
                Assert.Throws<InvalidDataException>(() => driver.ReadFile("/kernel"));
            }

            floppy = Floppy();
            Long(floppy, 1540, 0);
            Assert.That(Assert.Throws<InvalidDataException>(() => Mount(floppy))!.Message, Does.Contain("no kernel"));
            Assert.Throws<InvalidDataException>(() => Mount(new byte[FloppySize]));
        }

        // The floppy of version 1.1: a COFF file, sections .text and .data in the file and .bss not.
        [Test]
        public void KernelWithoutInfoBlock_EndsWithItsLastSection()
        {
            byte[] floppy = new byte[FloppySize];
            Encoding.ASCII.GetBytes("DOS").CopyTo(floppy, 0);
            floppy[1024] = 1;
            floppy[1025] = 0x50;
            floppy[1027] = 3;
            floppy[1024 + 17] = 28;
            uint[] sizes = { 1000, 200, 5000 };
            uint[] places = { 168, 1168, 0 };
            for (int i = 0; i < sizes.Length; i++)
            {
                Long(floppy, 1024 + 48 + 40 * i + 16, sizes[i]);
                Long(floppy, 1024 + 48 + 40 * i + 20, places[i]);
            }

            using AmigaUnixBootDriver driver = Mount(floppy);
            Assert.That(driver.ListDirectory("/"), Has.Length.EqualTo(1));
            Assert.That(driver.ReadFile("/kernel"), Is.EqualTo(floppy.AsSpan(1024, 1368).ToArray()));
        }

        /// <summary>
        /// The boot floppies of Amiga Unix. They are licensed and not in the repository.
        /// </summary>
        /// <param name="version">
        /// The version.
        /// </param>
        /// <param name="kernel">
        /// The length of the kernel.
        /// </param>
        /// <param name="mark">
        /// How it starts: COFF or ELF.
        /// </param>
        [TestCase("1.1", 821004, "0150")]
        [TestCase("2.01", 1173316, "7F454C46")]
        [TestCase("2.03", 1165676, "7F454C46")]
        [TestCase("2.1", 1171200, "7F454C46")]
        public void AmigaUnixBootFloppy_IsRecognisedAndRead(string version, int kernel, string mark)
        {
            string path = Path.Combine(Environment.GetEnvironmentVariable("AMIGA_UNIX") ?? string.Empty, version, "amix-" + version + "-boot.adf");
            if (!File.Exists(path))
            {
                Assert.Ignore("Set AMIGA_UNIX to the folder with the Amiga Unix disks to run this test");
            }

            DriverFactory factory = new DriverFactory();
            factory.Register(new AmigaFloppyDriverProvider());
            factory.Register(new PcFloppyDriverProvider());
            factory.Register(new S5DriverProvider());
            factory.Register(new AmigaUnixBootDriverProvider());
            using IFileSource source = DiskImageFileSource.Open(factory, path, true);
            Assert.That(source.ListAsync("/").GetAwaiter().GetResult(), Has.Count.EqualTo(version == "1.1" ? 1 : 2));
            using AmigaUnixBootDriver driver = Mount(File.ReadAllBytes(path));
            byte[] data = driver.ReadFile("/kernel");
            Assert.That(data, Has.Length.EqualTo(kernel));
            Assert.That(Convert.ToHexString(data), Does.StartWith(mark));
            Assert.That(driver.VolumeLabel, Is.Empty, "the checksums are right");
        }

        // The loader "load" and the kernel "abc", which packed is three codes of 9 bits: 61h, 62h, 63h, lowest bit first.
        internal static byte[] Floppy()
        {
            byte[] floppy = new byte[FloppySize];
            Encoding.ASCII.GetBytes("DOS").CopyTo(floppy, 0);
            Info(floppy, 1024, Encoding.ASCII.GetBytes("load"), 0);
            Info(floppy, 1540, new byte[] { 0x1F, 0x9D, 0x90, 0x61, 0xC4, 0x8C, 0x01 }, 3);
            return floppy;
        }

        private static void Info(byte[] floppy, int at, byte[] data, uint unpacked)
        {
            uint sum = 0;
            for (int i = 0; i < data.Length; i++)
            {
                sum += data[i];
            }

            Encoding.ASCII.GetBytes("IBLK").CopyTo(floppy, at);
            Long(floppy, at + 8, (uint)data.Length);
            Long(floppy, at + 12, unpacked);
            Long(floppy, at + 16, sum);
            Long(floppy, at + 20, uint.MaxValue);
            data.CopyTo(floppy, at + 512);
        }

        private static void Long(byte[] disk, int at, uint value) => BinaryPrimitives.WriteUInt32BigEndian(disk.AsSpan(at), value);

        private static AmigaUnixBootDriver Mount(byte[] floppy)
        {
            AmigaUnixBootDriver driver = new AmigaUnixBootDriver();
            driver.Mount(new MemoryStream(floppy), readOnly: true);
            return driver;
        }
    }
}
