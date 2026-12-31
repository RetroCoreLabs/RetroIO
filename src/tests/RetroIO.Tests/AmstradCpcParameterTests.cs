//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using NUnit.Framework;
using RetroIO.Storage.Formats.Drivers;
using RetroIO.Storage.Formats.FileSystems.Cpm;

namespace RetroIO.Tests
{
    /// <summary>
    /// The Amstrad CPC disk parameters against Amstrad's own book: SOFT 968, The Amstrad CPC
    /// 464/664/6128 Firmware Manual (1986), section 9.9 Extended Disc Parameter Blocks.
    /// </summary>
    [TestFixture]
    [Category("Unit")]
    public sealed class AmstradCpcParameterTests
    {
        // SPT 36 records of 128 bytes a track (9 sectors of 512 bytes), 40 tracks.
        private const int RecordsPerTrack = 36;

        // DATA ONLY format: sectors C1h to C9h, OFF 0, DSM 179 (180 blocks), DRM 63, EXM 0, BSH 3.
        [Test]
        public void TheDataFormat_IsTheBooks()
        {
            CpmDiskParameters p = CpmDriver.AmstradParameters(40 * RecordsPerTrack, 0xC1);
            Assert.That(p.BlockSize, Is.EqualTo(1024));
            Assert.That(p.BlockCount, Is.EqualTo(179 + 1));
            Assert.That(p.DirectoryEntries, Is.EqualTo(63 + 1));
            Assert.That(p.ExtentMask, Is.EqualTo(0));
            Assert.That(p.ReservedTracks, Is.EqualTo(0));
        }

        // SYSTEM format: sectors 41h to 49h, OFF 2, DSM 170 (171 blocks on the 38 data tracks).
        [Test]
        public void TheSystemFormat_IsTheBooks()
        {
            CpmDiskParameters p = CpmDriver.AmstradParameters(38 * RecordsPerTrack, 0x41);
            Assert.That(p.BlockSize, Is.EqualTo(1024));
            Assert.That(p.BlockCount, Is.EqualTo(170 + 1));
            Assert.That(p.DirectoryEntries, Is.EqualTo(63 + 1));
            Assert.That(p.ExtentMask, Is.EqualTo(0));
            Assert.That(p.ReservedTracks, Is.EqualTo(2));
        }
    }
}
