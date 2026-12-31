//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.IO;
using System.Text;
using NUnit.Framework;
using RetroIO.Storage.Core;
using RetroIO.Storage.Formats;
using RetroIO.Storage.Formats.Drivers;
using RetroIO.Storage.Formats.FileSystems.Cpm;
using RetroIO.Tests;

namespace RetroIO.Storage.Formats.Tests
{
    /// <summary>
    /// Epson QX-10 CP/M disks, on Dave Dunfield's ImageDisk copies of real disks.
    /// </summary>
    /// <remarks>
    /// The disks (electrickery.nl, QX-10 disk library, dunfield_qx10cpm.zip): CPM2 (CP/M 2.2 system
    /// disk), CPMWS (WordStar), C80BASIC and UNIFORM. Two system cylinders of 16 sectors of 256
    /// bytes a side, then 10 sectors of 512 bytes a side; the layout is measured on them (see
    /// <see cref="CpmDriver.TryEpsonQx10"/>).
    /// TPM.IMD is not a CP/M disk: it holds TPM-III's own directory, whose entries start with A0h
    /// (CP/M has user numbers 0 to 15 there), so it is not used here.
    /// </remarks>
    [TestFixture]
    public class EpsonQx10CpmTests
    {
        private static string Image(string name) => TestData.FromVariable(TestData.TestImagesVariable, Path.Combine("cpm", "qx10", name));

        [Test]
        public void Layout_IsTheMeasuredOne()
        {
            Assert.That(CpmDriver.TryEpsonQx10(405504, out CpmDiskParameters? p, out _), Is.True);
            Assert.That(p!.BlockSize, Is.EqualTo(2048));
            Assert.That(p.BlockCount, Is.EqualTo(190));
            Assert.That(p.DirectoryEntries, Is.EqualTo(128));
            Assert.That(p.ExtentMask, Is.EqualTo(1));
            Assert.That(p.WideBlockNumbers, Is.False, "one-byte block numbers");
        }

        [TestCase("CPM2.IMD", "PIP.COM")]
        [TestCase("CPMWS.IMD", "EXAMPLE.TXT")]
        [TestCase("C80BASIC.IMD", "M80.COM")]
        [TestCase("UNIFORM.IMD", "DUMP.ASM")]
        public void RealDisk_IsDetectedAsCpm(string name, string? expectedFile)
        {
            string path = RequireImage(Image(name));
            DriverFactory factory = new DriverFactory();
            factory.Register(new CpmDriverProvider());
            factory.Register(new PcFloppyDriverProvider());
            IFileSystemDriver driver = factory.Detect(path)!;
            Assert.That(driver.FileSystemType, Is.EqualTo("CPM"));
            using FileStream stream = File.OpenRead(path);
            driver.Mount(stream, readOnly: true);
            Assert.That(driver.ListDirectory("/").Length, Is.GreaterThan(0));
            if (expectedFile != null)
            {
                Assert.That(driver.GetMetadata("/" + expectedFile), Is.Not.Null, expectedFile);
            }
        }

        [Test]
        public void DumpAsm_ReadsAsDigitalResearchsSource_AcrossItsThreeBlocks()
        {
            string text = Encoding.ASCII.GetString(MountRead(File.ReadAllBytes(RequireImage(Image("UNIFORM.IMD"))), "/DUMP.ASM"));
            Assert.That(text, Does.StartWith(";\tFILE DUMP PROGRAM, READS AN INPUT FILE AND PRINTS IN HEX"));
            Assert.That(text, Does.Contain("FINIS:\r\n;\tEND OF DUMP, RETURN TO CCP"), "the line across the first block border");
            Assert.That(text, Does.Contain("SIGNON:\tDB\t'FILE DUMP VERSION 1.4$'"), "the third block");
            Assert.That(text, Does.Contain("STKTOP:\r\n;\r\n\tEND"));
        }

        [TestCase("CPM2.IMD")]
        [TestCase("UNIFORM.IMD")]
        public void Encode_UnchangedImage_GivesBackTheSameFile(string name)
        {
            byte[] file = File.ReadAllBytes(RequireImage(Image(name)));
            Assert.That(ImdDiskImage.Decode(file).Encode(), Is.EqualTo(file));
        }

        [Test]
        public void Write_IsSavedAsImageDiskAndReadsBack()
        {
            byte[] original = File.ReadAllBytes(RequireImage(Image("CPM2.IMD")));
            using MemoryStream stream = new MemoryStream();
            stream.Write(original, 0, original.Length);
            CpmDriver writer = new CpmDriver();
            writer.Mount(stream, readOnly: false);
            byte[] data = new byte[9000];
            for (int i = 0; i < data.Length; i++)
            {
                data[i] = (byte)(i * 11);
            }

            writer.WriteFile("/NOTE.DAT", data);

            byte[] saved = stream.ToArray();
            Assert.That(ImdDiskImage.IsImd(saved), Is.True, "still an ImageDisk file");
            Assert.That(MountRead(saved, "/NOTE.DAT").AsSpan(0, data.Length).SequenceEqual(data), Is.True);
            Assert.That(MountRead(saved, "/PIP.COM"), Is.EqualTo(MountRead(original, "/PIP.COM")), "the other files are unchanged");
        }

        private static byte[] MountRead(byte[] image, string path)
        {
            CpmDriver driver = new CpmDriver();
            using MemoryStream stream = new MemoryStream(image, writable: false);
            driver.Mount(stream, readOnly: true);
            return driver.ReadFile(path);
        }

        private static string RequireImage(string path)
        {
            if (!File.Exists(path))
            {
                Assert.Ignore("QX-10 test image not found: " + path + " (see the README, CP/M test images)");
            }

            return path;
        }
    }
}
