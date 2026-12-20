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
    /// Object blocks where SINTRAN puts them, file numbers from the position, and files the old placement wrote.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Measured on lane 2 of nd-lang and read in the SINTRAN L carve (norskdata-ndfs
    /// docs/NDFS-OBJECT-BLOCKS-SPEC.md section 6.1):
    /// </para>
    /// <list type="bullet">
    /// <item><description>Block b of user u is object-file pages b*2048 + u*8 .. +7 (OBG7, OBG13 on L; OBGK1 on K,
    /// nd-lang 8b9885d22; carve ROBJE 055607B-055611B, FINDX, COBJE 061502B, which move no block).</description></item>
    /// <item><description>A block-1 file the old rule put at page 512 is not seen by SINTRAN K (OBGK2).</description></item>
    /// <item><description>The file number is block*256 + entry, block from the position: F512 stays FILE 512 after
    /// every block-1 file is deleted (S3FN1-S3FN2, nd-lang 0eaab2174).</description></item>
    /// <item><description>Create writes word 16B := block &lt;&lt; 12. Word 16B is octal: word 14, bytes 28-29
    /// (FileTypeFlags). Read raw 2026-12-20: OBGK1 disc KF004 (file 256) = 010000B; BIGDISK0-K-100 BIGMAN F0500
    /// (FILE 307, entry 67635) = 010020B.</description></item>
    /// <item><description>A new object page is charged to the file's user (row 27) and given back when a delete
    /// leaves it empty (row 29); rows in nd-lang docs/measurements/s3fs-vs-ndfs-c-2026-12-19.md.</description></item>
    /// </list>
    /// <para>
    /// The same cases as norskdata-ndfs ndfs-c tests/test_object_blocks.c, ndfs-py
    /// tests/test_sintran_block_placement.py and ndfs-ts tests/sintran-block-placement.test.ts.
    /// </para>
    /// </remarks>
    [TestFixture]
    public class NdfsSintranBlockPlacementTests
    {
        private const int Files = 256;
        private const int EntriesPerPage = 32;
        private static readonly byte[] OldWayData = { 0x50, 0x4C, 0x41, 0x43, 0x45, 0x44, 0x20, 0x4F, 0x4C, 0x44 };

        /// <summary>
        /// A mounted in-memory image and the driver that owns it.
        /// </summary>
        private sealed class Pack : IDisposable
        {
            public Pack(byte[] image, bool readOnly = false)
            {
                Stream = new MemoryStream();
                Stream.Write(image, 0, image.Length);
                Stream.Position = 0;
                Driver = new NdfsDriver();
                Driver.Mount(Stream, readOnly);
                Fs = Driver.GetFileSystem()!;
            }

            public MemoryStream Stream { get; }

            public NdfsDriver Driver { get; }

            public INdfsFileSystem Fs { get; }

            /// <summary>
            /// Closes the driver, so every write it still holds reaches the image, and returns the image.
            /// </summary>
            public byte[] CloseAndTakeBytes()
            {
                Dispose();
                return Stream.ToArray();
            }

            public void Dispose()
            {
                if (_closed)
                    return;
                _closed = true;
                Driver.Dispose();
            }

            private bool _closed;
        }

        private static Pack NewPack()
        {
            return new Pack(NdfsImageCreator.CreateImageBytes(new NdfsImageCreationOptions
            {
                Template = NdfsImageTemplate.Smd75MB,
            }));
        }

        private static string Name(string prefix, int n)
        {
            return prefix + n.ToString("D4");
        }

        private static void Put(INdfsFileSystem fs, int n, string user = "SYSTEM", string prefix = "F")
        {
            fs.WriteFile(user + "/" + Name(prefix, n) + ":DATA", new byte[] { 0x41 });
        }

        private static ObjectEntry? Entry(INdfsFileSystem fs, string objectName, string user = "SYSTEM")
        {
            IReadOnlyList<ObjectEntry> all = fs.GetObjectEntries();
            for (int i = 0; i < all.Count; i++)
            {
                if (string.Equals(all[i].ObjectName, objectName, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(all[i].UserName, user, StringComparison.OrdinalIgnoreCase))
                {
                    return all[i];
                }
            }

            return null;
        }

        private static int PageOf(INdfsFileSystem fs, string objectName, string user = "SYSTEM")
        {
            ObjectEntry? e = Entry(fs, objectName, user);
            return e == null ? -1 : e.ObjectIndex / EntriesPerPage;
        }

        private static int BlockBits(ObjectEntry e)
        {
            return (ushort)e.FileTypeFlags >> 12;
        }

        private static Pack BlockOnePack()
        {
            Pack p = NewPack();
            p.Fs.GiveObjectBlocks("SYSTEM", 3);
            for (int i = 0; i <= Files; i++)
            {
                Put(p.Fs, i);
            }

            return p;
        }

        /// <summary>
        /// A pack whose F0256 the old placement put at page 512, reopened.
        /// </summary>
        private static Pack OldWayPack()
        {
            byte[] image;
            using (Pack p = NewPack())
            {
                p.Fs.SetObjectBlockPlacement(NdfsObjectBlockPlacement.KRecord);
                p.Fs.GiveObjectBlocks("SYSTEM", 1);
                for (int i = 0; i < Files; i++)
                {
                    Put(p.Fs, i);
                }

                p.Fs.WriteFile("SYSTEM/F0256:DATA", OldWayData);
                Assert.That(PageOf(p.Fs, "F0256"), Is.EqualTo(512));
                image = p.CloseAndTakeBytes();
            }

            return new Pack(image);
        }

        /// <summary>
        /// The measured numbering rule, its edges, and the old rule kept for discs it wrote.
        /// </summary>
        [Test]
        public void FileNumbersFollowTheMeasuredRule()
        {
            Assert.That(ObjectEntry.ComputeFileNumber(0, 0), Is.EqualTo(0));
            Assert.That(ObjectEntry.ComputeFileNumber((7 * 32) + 30, 0), Is.EqualTo(254));
            Assert.That(ObjectEntry.ComputeFileNumber(2048 * 32, 0), Is.EqualTo(256));
            Assert.That(ObjectEntry.ComputeFileNumber((2112 * 32) + 19, 8), Is.EqualTo(275));
            Assert.That(ObjectEntry.ComputeFileNumber(8 * 32, 1), Is.EqualTo(0));
            Assert.That(ObjectEntry.ComputeFileNumber(2040 * 32, 255), Is.EqualTo(0));
            Assert.That(ObjectEntry.ComputeFileNumber((((15 * 2048) + 2040 + 7) * 32) + 31, 255), Is.EqualTo(4095));
            Assert.That(ObjectEntry.ComputeFileNumber(64 * 8 * 32, 64), Is.EqualTo(0));
            Assert.That(ObjectEntry.ComputeFileNumber(8 * 32, 2), Is.EqualTo(-1));

            // BIGMAN's F0500 on BIGDISK0-K-100.IMG, which SINTRAN K lists as FILE 307, is entry 67635 (page 2113,
            // slot 19), read 2026-12-20. 18483 (page 577) is where the old placement would put it.
            Assert.That(ObjectEntry.ComputeFileNumber(67635, 8), Is.EqualTo(307));
            Assert.That(ObjectEntry.ComputeFileNumber(18483, 8), Is.EqualTo(-1));
            Assert.That(ObjectEntry.ComputeFileNumberKRecord(18483, 8), Is.EqualTo(307));
        }

        /// <summary>
        /// A file above an emptied block keeps its number (S3FN1-S3FN2).
        /// </summary>
        [Test]
        public void NumberAboveAnEmptyBlockComesFromThePosition()
        {
            byte[] image;
            using (Pack p = NewPack())
            {
                p.Fs.GiveObjectBlocks("SYSTEM", 2);
                for (int i = 0; i <= 2 * Files; i++)
                {
                    Put(p.Fs, i);
                }

                for (int i = Files; i < 2 * Files; i++)
                {
                    p.Fs.DeleteFile("SYSTEM/" + Name("F", i) + ":DATA");
                }

                Assert.That(Entry(p.Fs, "F0512")!.FileNumber, Is.EqualTo(512));
                image = p.CloseAndTakeBytes();
            }

            using (Pack q = new Pack(image, readOnly: true))
            {
                Assert.That(Entry(q.Fs, "F0512")!.FileNumber, Is.EqualTo(512));
                Assert.That(Entry(q.Fs, "F0255")!.FileNumber, Is.EqualTo(255));
            }
        }

        /// <summary>
        /// Block 1 of user 0 is page 2048.
        /// </summary>
        [Test]
        public void BlockOneOfUserZeroIsAtPage2048()
        {
            using Pack p = BlockOnePack();
            Assert.That(PageOf(p.Fs, "F0000"), Is.EqualTo(0));
            Assert.That(PageOf(p.Fs, "F0256"), Is.EqualTo(2048));
        }

        /// <summary>
        /// Block 1 of user 8 is page 2112 (BIGMAN on the K pack: pages 2112-2119).
        /// </summary>
        [Test]
        public void BlockOneOfUserEightIsAtPage2112()
        {
            using Pack p = NewPack();
            for (int i = 1; i <= 8; i++)
            {
                Assert.That(p.Fs.AddUser("USR" + i, i == 8 ? 2000u : 10u), Is.True);
            }

            Assert.That(p.Fs.GetUser(8)!.UserName, Is.EqualTo("USR8"));
            p.Fs.GiveObjectBlocks("USR8", 1);
            for (int i = 0; i <= Files; i++)
            {
                Put(p.Fs, i, "USR8", "G");
            }

            Assert.That(PageOf(p.Fs, "G0000", "USR8"), Is.EqualTo(64));
            Assert.That(PageOf(p.Fs, "G0256", "USR8"), Is.EqualTo(2112));
        }

        /// <summary>
        /// Block 1 of the highest user is page 4088, above every user's first block.
        /// </summary>
        [Test]
        public void BlockOneOfUser255IsAtPage4088()
        {
            using Pack p = NewPack();
            for (int i = 1; i < 256; i++)
            {
                Assert.That(p.Fs.AddUser("U" + i, i == 255 ? 2000u : 10u), Is.True, "user " + i);
            }

            Assert.That(p.Fs.GetUser(255)!.UserName, Is.EqualTo("U255"));
            p.Fs.GiveObjectBlocks("U255", 1);
            for (int i = 0; i <= Files; i++)
            {
                Put(p.Fs, i, "U255", "H");
            }

            Assert.That(PageOf(p.Fs, "H0000", "U255"), Is.EqualTo(2040));
            Assert.That(PageOf(p.Fs, "H0256", "U255"), Is.EqualTo(4088));
        }

        /// <summary>
        /// Block 15, the last, is page 30720 for user 0.
        /// </summary>
        [Test]
        public void BlockFifteenIsAtPage30720()
        {
            using Pack p = NewPack();
            p.Fs.GiveObjectBlocks("SYSTEM", 15);
            for (int i = 0; i <= 15 * Files; i++)
            {
                Put(p.Fs, i);
            }

            ObjectEntry e = Entry(p.Fs, "F3840")!;
            Assert.That(e.ObjectIndex / EntriesPerPage, Is.EqualTo(30720));
            Assert.That(e.FileNumber, Is.EqualTo(3840));
            Assert.That(BlockBits(e), Is.EqualTo(15));
            Assert.That(e.SintranCannotSee, Is.False);
        }

        /// <summary>
        /// The old rule stays as an option nothing uses by default.
        /// </summary>
        [Test]
        public void OldRuleIsKeptAsAnOption()
        {
            using Pack p = NewPack();
            p.Fs.SetObjectBlockPlacement(NdfsObjectBlockPlacement.KRecord);
            p.Fs.GiveObjectBlocks("SYSTEM", 1);
            for (int i = 0; i <= Files; i++)
            {
                Put(p.Fs, i);
            }

            Assert.That(PageOf(p.Fs, "F0256"), Is.EqualTo(512));
        }

        /// <summary>
        /// Create writes the block into word 16B (bytes 28-29), keeps the file's own flags, and a rewrite keeps it.
        /// </summary>
        [Test]
        public void BlockOneEntryCarriesItsBlockInWord16()
        {
            using Pack p = BlockOnePack();
            ObjectEntry e255 = Entry(p.Fs, "F0255")!;
            ObjectEntry e256 = Entry(p.Fs, "F0256")!;
            Assert.That(BlockBits(e255), Is.EqualTo(0));
            Assert.That(BlockBits(e256), Is.EqualTo(1));
            Assert.That((ushort)e256.FileTypeFlags & 0x0FFF, Is.EqualTo((int)FileTypes.IndexedFile));
            Assert.That(e256.FileType, Is.EqualTo(0));

            p.Fs.WriteFile("SYSTEM/F0256:DATA", new byte[] { 0x41, 0x47 });
            Assert.That((ushort)Entry(p.Fs, "F0256")!.FileTypeFlags, Is.EqualTo((1 << 12) | (int)FileTypes.IndexedFile));
        }

        /// <summary>
        /// Rows 27 and 29: the block-1 object page is charged to the file's user and given back when emptied.
        /// </summary>
        [Test]
        public void BlockOneObjectPageIsChargedAndGivenBack()
        {
            using Pack p = NewPack();
            p.Fs.GiveObjectBlocks("SYSTEM", 3);
            for (int i = 0; i < Files; i++)
            {
                Put(p.Fs, i);
            }

            uint uA = p.Fs.GetUser(0)!.PagesUsed;
            Put(p.Fs, Files);
            uint fB = p.Fs.GetBitFile().GetFreePages();
            uint uB = p.Fs.GetUser(0)!.PagesUsed;
            p.Fs.DeleteFile("SYSTEM/F0010:DATA");
            uint fC = p.Fs.GetBitFile().GetFreePages();
            uint uC = p.Fs.GetUser(0)!.PagesUsed;
            uint c = fC - fB;
            Assert.That(c, Is.GreaterThanOrEqualTo(1u));
            Assert.That(uB - c, Is.EqualTo(uC));
            Assert.That(uA + c + 1, Is.EqualTo(uB), "the file's pages and the new object page");

            p.Fs.DeleteFile("SYSTEM/F0256:DATA");
            Assert.That(p.Fs.GetBitFile().GetFreePages(), Is.EqualTo(fC + c + 1), "the emptied object page is free");
            Assert.That(p.Fs.GetUser(0)!.PagesUsed, Is.EqualTo(uC - (c + 1)), "and no longer charged");
        }

        /// <summary>
        /// A file the old placement wrote is listed, read and marked.
        /// </summary>
        [Test]
        public void OldWayFileIsListedReadAndMarked()
        {
            using Pack p = OldWayPack();
            ObjectEntry e = Entry(p.Fs, "F0256")!;
            Assert.That(e.SintranCannotSee, Is.True);
            Assert.That(e.FileNumber, Is.EqualTo(256));
            Assert.That(Entry(p.Fs, "F0000")!.SintranCannotSee, Is.False);
            Assert.That(p.Fs.ReadFile("SYSTEM/F0256:DATA"), Is.EqualTo(OldWayData));
        }

        /// <summary>
        /// Moving puts the entry where SINTRAN looks; data, number and quota stay.
        /// </summary>
        [Test]
        public void MovingAnOldWayFilePutsItWhereSintranLooks()
        {
            byte[] image;
            uint used;
            using (Pack p = OldWayPack())
            {
                Assert.That(p.Fs.MoveFilesSintranCannotSee().Count, Is.EqualTo(1));
                used = p.Fs.GetUser(0)!.PagesUsed;
                image = p.CloseAndTakeBytes();
            }

            using Pack q = new Pack(image);
            ObjectEntry e = Entry(q.Fs, "F0256")!;
            Assert.That(e.ObjectIndex, Is.EqualTo(2048 * 32));
            Assert.That(e.SintranCannotSee, Is.False);
            Assert.That(e.FileNumber, Is.EqualTo(256));
            Assert.That(BlockBits(e), Is.EqualTo(1));
            Assert.That(q.Fs.ReadFile("SYSTEM/F0256:DATA"), Is.EqualTo(OldWayData));
            Assert.That(q.Fs.MoveFilesSintranCannotSee().Count, Is.EqualTo(0));
            Assert.That(q.Fs.GetUser(0)!.PagesUsed, Is.EqualTo(used));
        }

        /// <summary>
        /// When a new file already took the old file's number, the move takes the next free entry.
        /// </summary>
        [Test]
        public void MoveTakesTheNextFreeEntryWhenTheNumberIsTaken()
        {
            using Pack p = OldWayPack();
            p.Fs.WriteFile("SYSTEM/NEWONE:DATA", new byte[] { 0x42 });
            ObjectEntry n = Entry(p.Fs, "NEWONE")!;
            Assert.That(n.ObjectIndex, Is.EqualTo(2048 * 32));
            Assert.That(n.FileNumber, Is.EqualTo(256));
            Assert.That(n.SintranCannotSee, Is.False);

            p.Fs.MoveFilesSintranCannotSee();
            ObjectEntry e = Entry(p.Fs, "F0256")!;
            Assert.That(e.ObjectIndex, Is.EqualTo((2048 * 32) + 1));
            Assert.That(e.FileNumber, Is.EqualTo(257));
            Assert.That(p.Fs.ReadFile("SYSTEM/F0256:DATA"), Is.EqualTo(OldWayData));
            Assert.That(Entry(p.Fs, "NEWONE")!.ObjectIndex, Is.EqualTo(2048 * 32));
        }

        /// <summary>
        /// The slot helper uses the measured rule.
        /// </summary>
        [Test]
        public void PhysicalSlotUsesTheMeasuredRule()
        {
            Assert.That(ObjectFile.PhysicalSlot(8, 1, 0) / EntriesPerPage, Is.EqualTo(2112));
            Assert.That(ObjectFile.PhysicalSlot(255, 0, 255) / EntriesPerPage, Is.LessThan(2048));
        }
    }
}
