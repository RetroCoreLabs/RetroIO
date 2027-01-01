//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Collections.Generic;
using System.IO;
using System.Text;
using NUnit.Framework;
using RetroIO.Storage.Core;
using RetroIO.Storage.Formats.Drivers;

namespace RetroIO.Storage.Formats.Tests
{
    /// <summary>
    /// The drivers that only read close the file they were mounted on, as <see cref="IFileSystemDriver.Mount"/> asks of every
    /// driver. BlankImageRuleTests checks that for the drivers that can make a blank disk; these cannot.
    /// </summary>
    /// <remarks>
    /// The stream itself is asked, and not whether the file can be deleted: only Windows refuses to delete an open file, so on
    /// another system such a test would pass with the fault in place.
    /// </remarks>
    [TestFixture]
    public sealed class ReadOnlyDriverCloseTests
    {
        private static IEnumerable<TestCaseData> Drivers()
        {
            yield return new TestCaseData(new S5DriverProvider(), S5Tests.Disk()).SetName("Close S5");
            yield return new TestCaseData(new CpioDriverProvider(), CpioTests.Archive()).SetName("Close CPIO");
            yield return new TestCaseData(new CpioDriverProvider(), CpioTests.Pack(CpioTests.Archive(), 16, true)).SetName("Close CPIO, packed");
            yield return new TestCaseData(new LhaDriverProvider(), LhaTests.Entry("a", "text")).SetName("Close LHA");
            yield return new TestCaseData(new LzxDriverProvider(), LzxTests.Archive(LzxTests.Entry("a", "text"))).SetName("Close LZX");
            yield return new TestCaseData(new AtariMsaDriverProvider(), new AtariMsaDriverProvider().CreateBlank("atari-msa-720k", new Dictionary<string, string>())).SetName("Close MSA");
            yield return new TestCaseData(new DmsDriverProvider(), DmsTests.Pack(AmigaFloppyTests.Blank(0), 1)).SetName("Close DMS");
            yield return new TestCaseData(new ZipDriverProvider(), ZipTests.Archive(("a", "text"))).SetName("Close ZIP");
            yield return new TestCaseData(new AmigaUnixBootDriverProvider(), AmigaUnixBootTests.Floppy()).SetName("Close AMIX-BOOT");
            yield return new TestCaseData(new AmigaUnixTapeDriverProvider(), Encoding.ASCII.GetBytes("00\n")).SetName("Close AMIX-TAPE");
        }

        // The drivers for the files of the C64. A .prg has no mark, so every file is taken for one and none is refused.
        private static IEnumerable<TestCaseData> C64Drivers()
        {
            yield return new TestCaseData(new TapDriverProvider(), Marked("C64-TAPE-RAW")).SetName("Close TAP");
            yield return new TestCaseData(new T64DriverProvider(), Marked("C64 tape image file")).SetName("Close T64");
            yield return new TestCaseData(new CrtDriverProvider(), Marked("C64 CARTRIDGE   ")).SetName("Close CRT");
        }

        private static IEnumerable<TestCaseData> ProgramDrivers()
        {
            yield return new TestCaseData(new PrgDriverProvider(), new byte[] { 1, 8, 0, 0 }).SetName("Close PRG");
            yield return new TestCaseData(new P00DriverProvider(), Marked("C64File")).SetName("Close P00");
        }

        private static byte[] Marked(string mark)
        {
            byte[] file = new byte[200];
            Encoding.ASCII.GetBytes(mark).CopyTo(file, 0);
            return file;
        }

        [TestCaseSource(nameof(Drivers))]
        [TestCaseSource(nameof(C64Drivers))]
        [TestCaseSource(nameof(ProgramDrivers))]
        public void DisposingTheDriver_ClosesTheImage(IFileSystemDriverProvider provider, byte[] good)
        {
            MemoryStream image = new MemoryStream(good);
            IFileSystemDriver driver = Create(provider);
            driver.Mount(image, true);
            driver.ListDirectory("/");
            Assert.That(image.CanRead, Is.True, "open while the driver is in use");
            driver.Dispose();
            Assert.That(image.CanRead, Is.False, "closed with the driver");
            driver.Dispose();
        }

        [TestCaseSource(nameof(Drivers))]
        [TestCaseSource(nameof(C64Drivers))]
        public void ImageThatIsRefused_IsClosedWithTheDriver(IFileSystemDriverProvider provider, byte[] good)
        {
            MemoryStream image = new MemoryStream(new byte[good.Length]);
            IFileSystemDriver driver = Create(provider);
            Assert.Throws<InvalidDataException>(() => driver.Mount(image, true));
            driver.Dispose();
            Assert.That(image.CanRead, Is.False);
        }

        [TestCaseSource(nameof(Drivers))]
        [TestCaseSource(nameof(C64Drivers))]
        [TestCaseSource(nameof(ProgramDrivers))]
        public void SecondMount_ClosesTheFirstImage(IFileSystemDriverProvider provider, byte[] good)
        {
            MemoryStream first = new MemoryStream(good);
            using IFileSystemDriver driver = Create(provider);
            driver.Mount(first, true);
            driver.Mount(new MemoryStream(good), true);
            Assert.That(first.CanRead, Is.False);
            Assert.DoesNotThrow(() => driver.ListDirectory("/"), "the second image is in use");
        }

        private static IFileSystemDriver Create(IFileSystemDriverProvider provider)
        {
            IFileSystemDriver driver = provider.CreateDriver();
            if (driver is IImagePathReceiver receiver)
            {
                receiver.SetImagePath("index.tape");
            }

            return driver;
        }
    }
}
