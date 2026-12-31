//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.IO;
using NUnit.Framework;
using RetroIO.Storage.Formats.Drivers;

namespace RetroIO.Storage.Formats.Tests
{
    /// <summary>
    /// What the CBM DOS tests that make their own disks share: a blank disk in memory, mounting it,
    /// file content and the number of free blocks.
    /// </summary>
    internal static class CbmTestDisk
    {
        internal const int BlockSize = 256;
        internal const int DataPerBlock = 254; // two bytes of each block are the link

        internal static MemoryStream Blank(CbmDiskType type)
        {
            return ToStream(CbmImageFactory.CreateBlank(type, "TESTDISK", "01"));
        }

        // A stream that can grow, so a test also sees a write past the end of the image.
        internal static MemoryStream ToStream(byte[] image)
        {
            MemoryStream stream = new MemoryStream();
            stream.Write(image, 0, image.Length);
            stream.Position = 0;
            return stream;
        }

        internal static CommodoreDiskDriver Mount(Stream stream)
        {
            CommodoreDiskDriver driver = new CommodoreDiskDriver();
            driver.Mount(stream, readOnly: false);
            return driver;
        }

        // Different content for each seed and each position, so mixed-up blocks are seen.
        internal static byte[] Content(int seed, int length)
        {
            byte[] data = new byte[length];
            for (int i = 0; i < length; i++)
            {
                data[i] = (byte)(seed * 131 + i * 7 + (i >> 8) * 13);
            }

            return data;
        }

        internal static int FreeBlocks(CommodoreDiskDriver driver)
        {
            Assert.That(driver.TryGetSpace(out long freeBytes, out _), Is.True);
            return (int)(freeBytes / BlockSize);
        }
    }
}
