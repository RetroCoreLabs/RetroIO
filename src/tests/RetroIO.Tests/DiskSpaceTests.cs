//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;
using RetroIO.Storage.Local.Drivers;

namespace RetroIO.Tests
{
    /// <summary>
    /// A disk image source gives its free and total space from the disk's own allocation table.
    /// </summary>
    [TestFixture]
    [Category("Unit")]
    public sealed class DiskSpaceTests
    {
        // The BLOCKS FREE a blank disk shows in each drive's User's Guide, 256 bytes a block.
        [TestCase("cbm-d64", 664)]
        [TestCase("cbm-d71", 1328)]
        [TestCase("cbm-d81", 3160)]
        public void ABlankCommodoreDisk_IsAllFree_AsTheDriveManualSays(string layout, int blocks)
        {
            using DriverFileSource source = Open(new CommodoreDiskDriverProvider(), layout);
            FileSourceDescription d = source.Describe();
            Assert.That(d.TotalBytes, Is.EqualTo(blocks * 256L));
            Assert.That(d.FreeBytes, Is.EqualTo(blocks * 256L));
        }

        [Test]
        public void AFileOnACommodoreDisk_TakesItsBlocksFromTheFreeSpace()
        {
            using DriverFileSource source = Open(new CommodoreDiskDriverProvider(), "cbm-d64");
            // 600 bytes are 3 blocks of 254 data bytes each.
            source.WriteAsync("/DATA", new MemoryStream(new byte[600])).GetAwaiter().GetResult();
            FileSourceDescription d = source.Describe();
            Assert.That(d.TotalBytes, Is.EqualTo(664 * 256L));
            Assert.That(d.FreeBytes, Is.EqualTo((664 - 3) * 256L));
        }

        private static DriverFileSource Open(IBlankImageProvider provider, string layout)
        {
            byte[] image = provider.CreateBlank(layout, new Dictionary<string, string>());
            MemoryStream stream = new MemoryStream();
            stream.Write(image, 0, image.Length);
            stream.Position = 0;
            IFileSystemDriver driver = provider.Mount(stream, false, layout);
            return new DriverFileSource(driver, "blank", string.Empty, false);
        }
    }
}
