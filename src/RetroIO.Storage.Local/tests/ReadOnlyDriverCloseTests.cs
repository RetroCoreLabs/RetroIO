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
using RetroIO.Storage.Local.Drivers;

namespace RetroIO.Storage.Local.Tests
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
            yield return new TestCaseData(new AmigaUnixBootDriverProvider(), AmigaUnixBootTests.Floppy()).SetName("Close AMIX-BOOT");
            yield return new TestCaseData(new AmigaUnixTapeDriverProvider(), Encoding.ASCII.GetBytes("00\n")).SetName("Close AMIX-TAPE");
        }

        [TestCaseSource(nameof(Drivers))]
        public void DisposingTheDriver_ClosesTheImage(IFileSystemDriverProvider provider, byte[] good)
        {
            MemoryStream image = new MemoryStream(good);
            IFileSystemDriver driver = Create(provider);
            driver.Mount(image, true);
            Assert.That(driver.ListDirectory("/"), Is.Not.Empty);
            Assert.That(image.CanRead, Is.True, "open while the driver is in use");
            driver.Dispose();
            Assert.That(image.CanRead, Is.False, "closed with the driver");
            driver.Dispose();
        }

        [TestCaseSource(nameof(Drivers))]
        public void ImageThatIsRefused_IsClosedWithTheDriver(IFileSystemDriverProvider provider, byte[] good)
        {
            MemoryStream image = new MemoryStream(new byte[good.Length]);
            IFileSystemDriver driver = Create(provider);
            Assert.Throws<InvalidDataException>(() => driver.Mount(image, true));
            driver.Dispose();
            Assert.That(image.CanRead, Is.False);
        }

        [TestCaseSource(nameof(Drivers))]
        public void SecondMount_ClosesTheFirstImage(IFileSystemDriverProvider provider, byte[] good)
        {
            MemoryStream first = new MemoryStream(good);
            using IFileSystemDriver driver = Create(provider);
            driver.Mount(first, true);
            driver.Mount(new MemoryStream(good), true);
            Assert.That(first.CanRead, Is.False);
            Assert.That(driver.ListDirectory("/"), Is.Not.Empty);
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
