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
using RetroIO.Storage.Ndfs.Creation;
using RetroIO.Storage.Ndfs.Drivers;
using RetroIO.Storage.Ndfs.Elements;
using RetroIO.Storage.Ndfs.FileSystems;
using RetroIO.Storage.Ndfs.Structures;

namespace RetroIO.Tests
{
    /// <summary>
    /// Page counts the way SINTRAN III's DIRECTORY-STATISTICS and GIVE-USER-SPACE / TAKE-USER-SPACE
    /// count them.
    /// </summary>
    /// <remarks>
    /// AUTHORITY: the carve of DIRST 141531B in the NDInsight repository,
    /// tools/sintran-segment-carver/versions/L-VSX-500/re/file-system-s3fs/routines/141531-DIRST/README.md.
    /// UNUSED = the 0 bits of the bit file for pages 0 .. size-1 (size = the directory's capacity),
    /// MAXIMUM UNUSED CONTIGUOUS AREA = the longest run of 0 bits over the same pages, carried on
    /// from one bit-file block to the next. GIVE-USER-SPACE takes n off Unreserved Pages and refuses
    /// with error 54B if that goes below 0; TAKE-USER-SPACE refuses with error 55B if the new
    /// reserved count goes below the pages the user has used.
    /// </remarks>
    [TestFixture]
    public class NdfsDirectoryStatisticsTests
    {
        private string _testDir = string.Empty;

        [SetUp]
        public void SetUp()
        {
            _testDir = Path.Combine(Path.GetTempPath(), "RetroFS_NdfsDirStat_" + Path.GetRandomFileName());
            Directory.CreateDirectory(_testDir);
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_testDir))
                Directory.Delete(_testDir, true);
        }

        // ---- BitFile --------------------------------------------------------------------------

        [Test]
        public void UnusedPages_CountsOnlyPagesBelowTheCapacity()
        {
            var bf = new BitFile();
            bf.Initialize(100);
            bf.AllocCeiling = 80;
            bf.MarkBlockUsed(0);
            bf.MarkBlockUsed(10);
            bf.MarkBlockUsed(79);
            bf.MarkBlockUsed(90); // above the capacity: not counted either way

            // 80 pages in 0..79, 3 used.
            Assert.That(bf.GetUnusedPages(), Is.EqualTo(77u));
            // The old whole-image count stays as it was (100 - 4).
            Assert.That(bf.GetFreePages(), Is.EqualTo(96u));
        }

        [Test]
        public void UnusedPages_NoCapacity_UsesTheWholeBitmap()
        {
            var bf = new BitFile();
            bf.Initialize(64);
            bf.AllocCeiling = 0;
            bf.MarkBlockUsed(3);
            Assert.That(bf.GetUnusedPages(), Is.EqualTo(63u));
        }

        [Test]
        public void LargestFreeRun_IsTheLongestRunBelowTheCapacity()
        {
            var bf = new BitFile();
            bf.Initialize(100);
            bf.AllocCeiling = 80;
            bf.MarkBlockUsed(0);
            bf.MarkBlockUsed(20); // run 1..19 = 19
            bf.MarkBlockUsed(50); // run 21..49 = 29, run 51..79 = 29 (80..99 is past the capacity)
            Assert.That(bf.GetLargestFreeRun(), Is.EqualTo(29u));

            bf.MarkBlockUsed(60); // 51..59 = 9, 61..79 = 19
            Assert.That(bf.GetLargestFreeRun(), Is.EqualTo(29u));
            bf.MarkBlockUsed(30); // 21..29 = 9, 31..49 = 19
            Assert.That(bf.GetLargestFreeRun(), Is.EqualTo(19u));
        }

        [Test]
        public void LargestFreeRun_GoesOnAcrossBitFileBlocks()
        {
            // One bit-file block covers 16384 pages; the run must not stop at page 16384.
            var bf = new BitFile();
            bf.Initialize(40000);
            bf.AllocCeiling = 36945;
            bf.MarkBlockUsed(16000);
            bf.MarkBlockUsed(17000);
            bf.MarkBlockUsed(20000);
            // 17001..19999 = 2999; 16001..16999 = 999; 20001..36944 = 16944; 0..15999 = 16000
            Assert.That(bf.GetLargestFreeRun(), Is.EqualTo(16944u));
            bf.MarkBlockUsed(30000);
            // 20001..29999 = 9999, 30001..36944 = 6944, 0..15999 = 16000
            Assert.That(bf.GetLargestFreeRun(), Is.EqualTo(16000u));
        }

        [Test]
        public void LargestFreeRun_FullBitmap_IsZero()
        {
            var bf = new BitFile();
            bf.Initialize(16);
            for (uint i = 0; i < 16; i++)
                bf.MarkBlockUsed(i);
            Assert.That(bf.GetLargestFreeRun(), Is.EqualTo(0u));
            Assert.That(bf.GetUnusedPages(), Is.EqualTo(0u));
        }

        // ---- The file system ------------------------------------------------------------------

        private string MakeSmd75(string name)
        {
            string path = Path.Combine(_testDir, name);
            NdfsImageCreator.CreateImageFromTemplate(path, NdfsImageTemplate.Smd75MB, "ALLOC");
            return path;
        }

        private static uint CountZeroBitsBelow(BitFile bf, uint size)
        {
            uint n = 0;
            for (uint p = 0; p < size; p++)
            {
                if (!bf.IsBlockUsed(p))
                    n++;
            }
            return n;
        }

        [Test]
        public void FileSystem_PagesAvailable_IsTheUnusedCountBelowTheCapacity()
        {
            string image = MakeSmd75("free.img");
            using var stream = new FileStream(image, FileMode.Open, FileAccess.Read);
            var driver = new NdfsDriver();
            driver.Mount(stream, readOnly: true);
            var ndfs = (NdfsFileSystem)driver.GetFileSystem()!;
            BitFile bf = ndfs.GetBitFile();
            Assert.That(bf.AllocCeiling, Is.EqualTo(36945u));
            Assert.That(bf.TotalPages, Is.GreaterThan(36945u), "the image is longer than the directory");

            uint expected = CountZeroBitsBelow(bf, 36945);
            Assert.That(ndfs.GetPagesAvailable(), Is.EqualTo(expected));
            Assert.That(ndfs.GetBlocksFree(), Is.EqualTo((int)expected));
            driver.Dispose();
        }

        private static int IndexOf(INdfsFileSystem ndfs, string name)
        {
            IReadOnlyList<UserEntry> users = ndfs.GetUsers();
            for (int i = 0; i < users.Count; i++)
            {
                if (users[i].UserName == name)
                    return users[i].UserIndex;
            }
            return -1;
        }

        private static UserEntry UserOf(INdfsFileSystem ndfs, string name)
        {
            IReadOnlyList<UserEntry> users = ndfs.GetUsers();
            for (int i = 0; i < users.Count; i++)
            {
                if (users[i].UserName == name)
                    return users[i];
            }
            throw new InvalidOperationException(name);
        }

        [Test]
        public void UpdateUserQuota_MoreThanUnreserved_IsRefused_NothingChanges()
        {
            string image = MakeSmd75("give.img");
            using (var stream = new FileStream(image, FileMode.Open, FileAccess.ReadWrite))
            {
                var driver = new NdfsDriver();
                driver.Mount(stream, readOnly: false);
                INdfsFileSystem ndfs = driver.GetFileSystem()!;
                Assert.That(ndfs.AddUser("ALPHA", 100), Is.True);
                driver.Dispose();
            }

            byte[] before = File.ReadAllBytes(image);
            using (var stream = new FileStream(image, FileMode.Open, FileAccess.ReadWrite))
            {
                var driver = new NdfsDriver();
                driver.Mount(stream, readOnly: false);
                INdfsFileSystem ndfs = driver.GetFileSystem()!;
                uint unreserved = ndfs.GetUnreservedPages();
                int index = IndexOf(ndfs, "ALPHA");

                // GIVE-USER-SPACE n with n = unreserved + 1: error 54B in SINTRAN.
                Assert.That(ndfs.UpdateUserQuota(index, 100 + unreserved + 1), Is.False);
                Assert.That(UserOf(ndfs, "ALPHA").PagesReserved, Is.EqualTo(100u));
                Assert.That(ndfs.GetUnreservedPages(), Is.EqualTo(unreserved));
                driver.Dispose();
            }
            Assert.That(File.ReadAllBytes(image), Is.EqualTo(before), "nothing written");

            using (var stream = new FileStream(image, FileMode.Open, FileAccess.ReadWrite))
            {
                var driver = new NdfsDriver();
                driver.Mount(stream, readOnly: false);
                INdfsFileSystem ndfs = driver.GetFileSystem()!;
                uint unreserved = ndfs.GetUnreservedPages();
                int index = IndexOf(ndfs, "ALPHA");

                // Exactly all of it is allowed: unreserved goes to 0.
                Assert.That(ndfs.UpdateUserQuota(index, 100 + unreserved), Is.True);
                Assert.That(ndfs.GetUnreservedPages(), Is.EqualTo(0u));
                driver.Dispose();
            }
        }

        [Test]
        public void UpdateUserQuota_BelowPagesUsed_IsRefused_NothingChanges()
        {
            string image = MakeSmd75("take.img");
            using (var stream = new FileStream(image, FileMode.Open, FileAccess.ReadWrite))
            {
                var driver = new NdfsDriver();
                driver.Mount(stream, readOnly: false);
                INdfsFileSystem ndfs = driver.GetFileSystem()!;
                Assert.That(ndfs.AddUser("ALPHA", 100), Is.True);
                ndfs.WriteFile("ALPHA/A:DATA", new byte[5000]);
                driver.Dispose();
            }

            byte[] before = File.ReadAllBytes(image);
            using (var stream = new FileStream(image, FileMode.Open, FileAccess.ReadWrite))
            {
                var driver = new NdfsDriver();
                driver.Mount(stream, readOnly: false);
                INdfsFileSystem ndfs = driver.GetFileSystem()!;
                UserEntry alpha = UserOf(ndfs, "ALPHA");
                uint used = alpha.PagesUsed;
                Assert.That(used, Is.GreaterThan(1u));

                // TAKE-USER-SPACE below the pages used: error 55B in SINTRAN.
                Assert.That(ndfs.UpdateUserQuota(alpha.UserIndex, used - 1), Is.False);
                Assert.That(UserOf(ndfs, "ALPHA").PagesReserved, Is.EqualTo(100u));
                driver.Dispose();
            }
            Assert.That(File.ReadAllBytes(image), Is.EqualTo(before), "nothing written");

            using (var stream = new FileStream(image, FileMode.Open, FileAccess.ReadWrite))
            {
                var driver = new NdfsDriver();
                driver.Mount(stream, readOnly: false);
                INdfsFileSystem ndfs = driver.GetFileSystem()!;
                UserEntry alpha = UserOf(ndfs, "ALPHA");
                // Down to exactly the pages used is allowed.
                Assert.That(ndfs.UpdateUserQuota(alpha.UserIndex, alpha.PagesUsed), Is.True);
                driver.Dispose();
            }
        }

        // ---- A real pack -----------------------------------------------------------------------

        /// <summary>
        /// The ND5000.IMG pack from the nd100x repository, checked against SINTRAN's own
        /// DIRECTORY-STATISTICS. The pack lives outside this repository and is not copied in, so
        /// this test is explicit: it runs on a machine that has the pack at the path given in the
        /// RETROIO_ND5000_IMG environment variable.
        /// </summary>
        [Test]
        [Explicit("Needs the ND5000.IMG pack from nd100x, named by RETROIO_ND5000_IMG")]
        public void Nd5000Pack_UnusedAndLargestRun_MatchDirectoryStatistics()
        {
            string? path = Environment.GetEnvironmentVariable("RETROIO_ND5000_IMG");
            Assert.That(path, Is.Not.Null.And.Not.Empty, "set RETROIO_ND5000_IMG");
            using var stream = new FileStream(path!, FileMode.Open, FileAccess.Read, FileShare.Read);
            var driver = new NdfsDriver();
            driver.Mount(stream, readOnly: true);
            var ndfs = (NdfsFileSystem)driver.GetFileSystem()!;
            BitFile bf = ndfs.GetBitFile();
            Assert.That(bf.TotalPages, Is.EqualTo(38400u));
            Assert.That(bf.AllocCeiling, Is.EqualTo(36945u));
            Assert.That(ndfs.GetUnreservedPages(), Is.EqualTo(4986u));
            Assert.That(ndfs.GetPagesAvailable(), Is.EqualTo(19382u));
            Assert.That(bf.GetLargestFreeRun(), Is.EqualTo(11756u));
            driver.Dispose();
        }
    }
}
