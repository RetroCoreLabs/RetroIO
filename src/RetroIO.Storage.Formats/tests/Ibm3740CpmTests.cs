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
    /// The standard 8-inch single-density CP/M disk (IBM 3740): the layout from Digital Research's
    /// CP/M 2.2 Alteration Guide, and real raw images, checked against cpmtools where it is installed.
    /// </summary>
    /// <remarks>
    /// The images are the CP/M 2.2 and CP/M 3 disks of the z80pack simulator (cpmsim/disks/library,
    /// MIT licence), 77 tracks of 26 sectors of 128 bytes in physical order.
    /// </remarks>
    [TestFixture]
    public class Ibm3740CpmTests
    {
        private static string Image(string name) => TestData.FromVariable(TestData.TestImagesVariable, Path.Combine("cpm", "ibm3740", name));

        [Test]
        public void Layout_IsTheAlterationGuideDisk()
        {
            Assert.That(CpmDriver.TryIbm3740(256256, out CpmDiskParameters? p, out _), Is.True);
            Assert.That(p!.BlockSize, Is.EqualTo(1024));
            Assert.That(p.BlockCount, Is.EqualTo(243), "DSM 242");
            Assert.That(p.DirectoryEntries, Is.EqualTo(64));
            Assert.That(p.DirectoryBlocks, Is.EqualTo(2), "AL0 C0h");
            Assert.That(p.ReservedTracks, Is.EqualTo(2));
            Assert.That(CpmDriver.TryIbm3740(256257, out _, out _), Is.False);
        }

        [TestCase("cpm22-1.dsk", "PIP.COM")]
        [TestCase("cpm22-2.dsk", null)]
        [TestCase("cpm3-1.dsk", "CPM3.SYS")]
        [TestCase("cpm3-2.dsk", null)]
        public void RealDisk_IsDetectedAsCpm_FromTheFileAndFromAStream(string imageName, string? expectedFile)
        {
            string path = RequireImage(Image(imageName));
            DriverFactory factory = new DriverFactory();
            factory.Register(new CpmDriverProvider());
            factory.Register(new PcFloppyDriverProvider());
            Assert.That(factory.Detect(path)?.FileSystemType, Is.EqualTo("CPM"), "from the file");
            Assert.That(factory.Detect(new MemoryStream(File.ReadAllBytes(path), writable: false))?.FileSystemType, Is.EqualTo("CPM"), "from a stream");

            CpmDriver driver = Mount(path);
            Assert.That(driver.ListDirectory("/").Length, Is.GreaterThan(0), "the disk has files");
            if (expectedFile != null)
            {
                Assert.That(driver.GetMetadata("/" + expectedFile), Is.Not.Null, expectedFile);
            }
        }

        [Test]
        public void Cpm3Disk_HelpFile_StartsWithItsTopicTable()
        {
            // HELP.HLP is four extents long, so it reads right only when every block of it is found
            // through the skew. It starts with a table of 16-byte topic entries, a 12-byte name and
            // two words (read with cpmtools: COMMANDS, CONVENTIONS, CNTRLCHARS, ...).
            CpmDriver driver = Mount(Image("cpm3-1.dsk"));
            byte[] help = driver.ReadFile("/HELP.HLP");
            Assert.That(help.Length, Is.GreaterThan(3 * 16384), "four extents");
            Assert.That(Encoding.ASCII.GetString(help, 0, 12), Is.EqualTo("COMMANDS    "));
            Assert.That(Encoding.ASCII.GetString(help, 16, 12), Is.EqualTo("CONVENTIONS "));
            Assert.That(Encoding.ASCII.GetString(help, 0x90, 12), Is.EqualTo("DIR         "));
            Assert.That(Encoding.ASCII.GetString(help, 0x1F0, 12), Is.EqualTo("INITDIR     "));
        }

        // cpmtools has its own definition of this disk (ibm-3740); it reads the real image, and the
        // same image after RetroIO wrote a file to it.
        // The CP/M 3 disk has 2 KB free, so the file written is kept small.
        [TestCase("cpm22-1.dsk", "PIP.COM", 3000)]
        [TestCase("cpm3-1.dsk", "HELP.HLP", 1000)]
        public void RealDisk_RetroIOAndCpmtoolsAgree(string imageName, string existing, int writtenLength)
        {
            byte[] image = File.ReadAllBytes(RequireImage(Image(imageName)));
            CpmDriver.TryIbm3740(image.Length, out CpmDiskParameters? p, out ICpmRecordMap? map);
            CpmFileSystem fs = new CpmFileSystem(image, p!, map!);
            byte[] ours = fs.Read(fs.Find(0, existing)!);
            byte[] written = new byte[writtenLength];
            for (int i = 0; i < written.Length; i++)
            {
                written[i] = (byte)(i * 13);
            }

            fs.Write(5, "NEW.DAT", written);

            string folder = Path.Combine(Path.GetTempPath(), "retroio-3740-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                File.WriteAllBytes(Path.Combine(folder, "disk.img"), fs.Image);
                Cpmtools.Run(folder, "cpmcp -f ibm-3740 disk.img 0:" + existing + " existing.out && cpmcp -f ibm-3740 disk.img 5:NEW.DAT new.out");
                Assert.That(File.ReadAllBytes(Path.Combine(folder, "existing.out")), Is.EqualTo(ours), existing + " as cpmtools reads it");
                byte[] back = File.ReadAllBytes(Path.Combine(folder, "new.out"));
                Assert.That(back.AsSpan(0, written.Length).SequenceEqual(written), Is.True, "NEW.DAT as cpmtools reads it");
            }
            finally
            {
                Directory.Delete(folder, recursive: true);
            }
        }

        private static CpmDriver Mount(string path)
        {
            RequireImage(path);
            CpmDriver driver = new CpmDriver();
            using FileStream stream = File.OpenRead(path);
            driver.Mount(stream, readOnly: true);
            return driver;
        }

        private static string RequireImage(string path)
        {
            if (!File.Exists(path))
            {
                Assert.Ignore("IBM 3740 test image not found: " + path + " (see the README, CP/M test images)");
            }

            return path;
        }
    }
}
