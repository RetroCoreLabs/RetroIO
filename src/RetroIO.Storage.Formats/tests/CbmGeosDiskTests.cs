//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using RetroIO.Storage.Core;
using RetroIO.Storage.Formats.Drivers;
using static RetroIO.Storage.Formats.Tests.CbmTestDisk;

namespace RetroIO.Storage.Formats.Tests
{
    /// <summary>
    /// New disks with the mark of GEOS.
    /// </summary>
    [TestFixture]
    [Category("CBM")]
    public sealed class CbmGeosDiskTests
    {
        // Blocks are counted from the start of the image: track 19 of a 1541 starts at 376, track 40 of a 1581 at 1560.
        // The places are those of SetGEOSDisk in the GEOS 2.0 source; 19/8 is also on eight disks that GEOS wrote.
        [TestCase("cbm-d64", 357, 19, 8, 384)]
        [TestCase("cbm-d71", 357, 19, 6, 382)]
        [TestCase("cbm-d81", 1560, 40, 19, 1579)]
        public void GeosDisk_HasTheMark_AndNothingElseChanges(string layout, int header, int track, int sector, int border)
        {
            byte[] plain = Make(layout, "false");
            byte[] geos = Make(layout, "true");
            Assert.That(geos.AsSpan(header * 256 + 0xAB, 18).ToArray(), Is.EqualTo(Mark(track, sector)));
            Assert.That(geos.AsSpan(border * 256, 256).ToArray(), Is.EqualTo(EmptyDirectory()));

            int map = layout == "cbm-d81" ? (header + 1) * 256 + 0x10 + 39 * 6 : header * 256 + 4 * 19;
            Assert.That(geos[map], Is.EqualTo(plain[map] - 1), "one block fewer is free");
            Assert.That(geos[map + 1 + sector / 8], Is.EqualTo(plain[map + 1 + sector / 8] & ~(1 << (sector % 8))));

            int others = 0;
            for (int i = 0; i < plain.Length; i++)
            {
                bool expected = i == map || i == map + 1 + sector / 8 || i == border * 256 + 1 || (i >= header * 256 + 0xAB && i < header * 256 + 0xAB + 18);
                others += plain[i] != geos[i] && !expected ? 1 : 0;
            }

            Assert.That(others, Is.Zero);
            Assert.That(Make(layout, null), Is.EqualTo(plain), "off when nothing is said");
        }

        // The mark, the border block and the files stay when the disk is filled to the last block and emptied again.
        [TestCase("cbm-d64", 357, 384)]
        [TestCase("cbm-d71", 357, 382)]
        [TestCase("cbm-d81", 1560, 1579)]
        public void GeosDisk_KeepsItsMark_WhenItIsFilled(string layout, int header, int border)
        {
            using MemoryStream stream = ToStream(Make(layout, "true"));
            using CommodoreDiskDriver driver = Mount(stream);
            Assert.That(driver.TryGetSpace(out long free, out _), Is.True);
            byte[] all = Content(1, (int)(free / 256) * 254);
            driver.WriteFile("/ALL", all);
            Assert.That(driver.ReadFile("/ALL"), Is.EqualTo(all));
            Assert.Throws<IOException>(() => driver.WriteFile("/MORE", Content(2, 10)));
            driver.DeleteFile("/ALL");
            for (int i = 0; i < 100; i++)
            {
                driver.WriteFile("/F" + i, Content(i, 10));
            }

            byte[] after = stream.ToArray();
            Assert.That(after.AsSpan(border * 256, 256).ToArray(), Is.EqualTo(EmptyDirectory()));
            Assert.That(System.Text.Encoding.ASCII.GetString(after, header * 256 + 0xAD, 16), Is.EqualTo("GEOS format V1.0"));
            Assert.That(driver.ReadFile("/F99"), Is.EqualTo(Content(99, 10)));
        }

        private static byte[] Make(string layout, string? geos)
        {
            Dictionary<string, string> options = new Dictionary<string, string> { { "diskName", "WORK" }, { "diskId", "RC" } };
            if (geos != null)
            {
                options.Add("geos", geos);
            }

            return new CommodoreDiskDriverProvider().CreateBlank(layout, options);
        }

        private static byte[] Mark(int track, int sector)
        {
            byte[] mark = new byte[18];
            mark[0] = (byte)track;
            mark[1] = (byte)sector;
            "GEOS format V1.0"u8.CopyTo(mark.AsSpan(2));
            return mark;
        }

        private static byte[] EmptyDirectory()
        {
            byte[] block = new byte[256];
            block[1] = 0xFF;
            return block;
        }
    }
}
