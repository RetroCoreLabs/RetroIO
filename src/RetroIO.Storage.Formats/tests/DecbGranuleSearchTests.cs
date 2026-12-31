//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Reflection;
using NUnit.Framework;
using RetroIO.Storage.Formats.FileSystems;

namespace RetroIO.Storage.Formats.Tests
{
    /// <summary>
    /// Tests the order in which <c>DecbFileSystem</c> looks for a free granule when a file grows.
    /// </summary>
    /// <remarks>
    /// The expected orders come from the ROM routine "find first free granule" in "Disk Basic Unravelled II" (Spectral
    /// Associates, revised by Walter K. Zydhek), appendix B, page B12.
    /// </remarks>
    [TestFixture]
    public class DecbGranuleSearchTests
    {
        private static readonly Func<byte[], int, int, int> Find =
            typeof(DecbFileSystem).GetMethod("FindFreeGranule", BindingFlags.NonPublic | BindingFlags.Static)!
                .CreateDelegate<Func<byte[], int, int, int>>();

        // A table with every granule in use, except the ones named.
        private static byte[] FatWithFree(int granuleCount, params int[] free)
        {
            byte[] fat = new byte[granuleCount];
            Array.Fill(fat, (byte)0xC1);
            for (int i = 0; i < free.Length; i++)
            {
                fat[free[i]] = 0xFF;
            }

            return fat;
        }

        /// <summary>
        /// The whole order on a standard disk, given as the even granule of each pair of a track. On an empty disk the
        /// search is asked again and again from the same granule, and each granule found is then marked as used.
        /// </summary>
        /// <param name="nextTo">The granule the file grows from.</param>
        /// <param name="pairs">The even granules in the order expected.</param>
        [TestCase(0, new[] { 0, 2, 4, 6, 8, 10, 12, 14, 16, 18, 20, 22, 24, 26, 28, 30, 32, 34, 36, 38, 40, 42, 44, 46, 48, 50, 52, 54, 56, 58, 60, 62, 64, 66 })]
        [TestCase(33, new[] { 32, 34, 30, 36, 28, 38, 26, 40, 24, 42, 22, 44, 20, 46, 18, 48, 16, 50, 14, 52, 12, 54, 10, 56, 8, 58, 6, 60, 4, 62, 2, 64, 0, 66 })]
        [TestCase(34, new[] { 34, 36, 32, 38, 30, 40, 28, 42, 26, 44, 24, 46, 22, 48, 20, 50, 18, 52, 16, 54, 14, 56, 12, 58, 10, 60, 8, 62, 6, 64, 4, 66, 2, 0 })]
        [TestCase(66, new[] { 66, 64, 62, 60, 58, 56, 54, 52, 50, 48, 46, 44, 42, 40, 38, 36, 34, 32, 30, 28, 26, 24, 22, 20, 18, 16, 14, 12, 10, 8, 6, 4, 2, 0 })]
        [TestCase(67, new[] { 66, 64, 62, 60, 58, 56, 54, 52, 50, 48, 46, 44, 42, 40, 38, 36, 34, 32, 30, 28, 26, 24, 22, 20, 18, 16, 14, 12, 10, 8, 6, 4, 2, 0 })]
        public void FindFreeGranule_TriesAllGranulesInTheOrderOfTheRom(int nextTo, int[] pairs)
        {
            byte[] fat = new byte[68];
            Array.Fill(fat, (byte)0xFF);

            for (int i = 0; i < 68; i++)
            {
                int granule = Find(fat, nextTo, 68);
                Assert.That(granule, Is.EqualTo(pairs[i / 2] + (i % 2)), "try " + i);
                fat[granule] = 0xC0;
            }

            Assert.That(Find(fat, nextTo, 68), Is.EqualTo(-1), "disk full");
        }

        /// <summary>
        /// Single steps of the order: which of the free granules is taken.
        /// </summary>
        /// <param name="granuleCount">68, 78 or 156 granules.</param>
        /// <param name="nextTo">The granule the file grows from.</param>
        /// <param name="free">The free granules.</param>
        /// <param name="expected">The one to be taken.</param>
        [TestCase(68, 11, new[] { 10, 12 }, 10, Description = "the other granule of the same track first, also when it is the lower one")]
        [TestCase(68, 10, new[] { 9, 11 }, 11, Description = "same track before a neighbour track")]
        [TestCase(68, 10, new[] { 8, 9, 13 }, 13, Description = "one track up before one track down")]
        [TestCase(68, 10, new[] { 8, 9, 14 }, 8, Description = "one track down before two tracks up, even before odd")]
        [TestCase(68, 4, new[] { 10, 60 }, 10, Description = "past the low end it goes on upwards")]
        [TestCase(68, 62, new[] { 3, 50 }, 50, Description = "past the high end it goes on downwards")]
        [TestCase(68, 0, new[] { 67 }, 67, Description = "the last granule tried from granule 0")]
        [TestCase(78, 67, new[] { 64, 68 }, 68, Description = "40 tracks: granule 68 exists")]
        [TestCase(78, 77, new[] { 0 }, 0, Description = "40 tracks: from one end to the other")]
        [TestCase(156, 0, new[] { 155 }, 155, Description = "80 tracks: from one end to the other")]
        [TestCase(156, 130, new[] { 128, 132 }, 132, Description = "80 tracks: up first above granule 127")]
        public void FindFreeGranule_TakesTheRightOne(int granuleCount, int nextTo, int[] free, int expected)
        {
            Assert.That(Find(FatWithFree(granuleCount, free), nextTo, granuleCount), Is.EqualTo(expected));
        }

        /// <summary>
        /// A free byte behind the last granule is not a granule, and a full disk answers -1.
        /// </summary>
        /// <param name="granuleCount">68, 78 or 156 granules.</param>
        [TestCase(68)]
        [TestCase(78)]
        [TestCase(156)]
        public void FindFreeGranule_StaysInsideTheDisk(int granuleCount)
        {
            byte[] fat = new byte[256];
            Array.Fill(fat, (byte)0xFF, granuleCount, 256 - granuleCount);

            for (int nextTo = 0; nextTo < granuleCount; nextTo++)
            {
                Assert.That(Find(fat, nextTo, granuleCount), Is.EqualTo(-1), "from granule " + nextTo);
            }
        }
    }
}
