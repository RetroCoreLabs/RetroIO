//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using RetroIO.Storage.Formats.Drivers;

namespace RetroIO.Tests.PC
{
    /// <summary>
    /// A PC hard disk opened whole, at its partition table instead of a partition, is refused with a
    /// plain message, not a divide by zero.
    /// </summary>
    /// <remarks>
    /// Seen 2026-12-20 in RetroCommander (its BUGS.md B17): a blank 20 MB PC/AT disk opened whole ended
    /// the command line with <c>DivideByZeroException</c> in <c>DetectFatFilesystem</c>, which read the
    /// master boot record's zero bytes as FAT fields.
    /// </remarks>
    [TestFixture]
    public class PcWholeHardDiskTests
    {
        [Test]
        public void ABlankAtHardDisk_OpenedWhole_IsRefused_AndToldToOpenAPartition()
        {
            byte[] disk = new PcFloppyDriverProvider().CreateBlank("pc-hd-at-20m", new Dictionary<string, string>());

            PcFloppyDriver driver = new PcFloppyDriver();
            InvalidDataException ex = Assert.Throws<InvalidDataException>(() => driver.Mount(new MemoryStream(disk), true))!;

            Assert.That(ex.Message, Does.Contain("partition table"));
        }
    }
}
