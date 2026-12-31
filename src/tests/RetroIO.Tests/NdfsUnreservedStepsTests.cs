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
using RetroIO.Storage.Formats.BlockDevices;
using RetroIO.Storage.Ndfs.BlockDevices;
using RetroIO.Storage.Ndfs.Creation;
using RetroIO.Storage.Ndfs.Diagnostics;
using RetroIO.Storage.Ndfs.Drivers;
using RetroIO.Storage.Ndfs.Elements;
using RetroIO.Storage.Ndfs.FileSystems;
using RetroIO.Storage.Ndfs.Structures;

namespace RetroIO.Tests
{
    /// <summary>
    /// The master block's "unreserved pages" word (offset 0x1C, SINTRAN's directory field 23B) is
    /// kept and changed step by step, as SINTRAN does, never rewritten from a formula.
    /// </summary>
    /// <remarks>
    /// AUTHORITY: the carve in the NDInsight repository,
    /// tools/sintran-segment-carver/versions/L-VSX-500/re/file-system-s3fs/routines/141531-DIRST/README.md
    /// and 052501-WINDX/README.md beside it. Every test starts by patching the stored word to a value
    /// no formula gives, so a recompute shows up as a wrong number.
    /// </remarks>
    [TestFixture]
    public class NdfsUnreservedStepsTests
    {
        private const int WordOffset = NdfsBlockDeviceDescriptor.MASTER_BLOCK_OFFSET + 0x1C;
        private string _testDir = string.Empty;

        [SetUp]
        public void SetUp()
        {
            _testDir = Path.Combine(Path.GetTempPath(), "RetroFS_NdfsUnreservedSteps_" + Path.GetRandomFileName());
            Directory.CreateDirectory(_testDir);
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_testDir))
                Directory.Delete(_testDir, true);
        }

        /// <summary>
        /// Makes a 75 MB SMD image and sets its stored unreserved word to <paramref name="value"/>.
        /// </summary>
        private string MakeImage(string name, uint value)
        {
            string path = Path.Combine(_testDir, name);
            NdfsImageCreator.CreateImageFromTemplate(path, NdfsImageTemplate.Smd75MB, "PACK-ONE");
            SetWord(path, value);
            return path;
        }

        /// <summary>
        /// Patches the stored unreserved word of an image.
        /// </summary>
        private static void SetWord(string path, uint value)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.ReadWrite))
            {
                fs.Position = WordOffset;
                fs.WriteByte((byte)(value >> 24));
                fs.WriteByte((byte)(value >> 16));
                fs.WriteByte((byte)(value >> 8));
                fs.WriteByte((byte)value);
            }
        }

        private static uint OnDisk(string image)
        {
            byte[] page0 = new byte[NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE];
            using (var fs = new FileStream(image, FileMode.Open, FileAccess.Read))
                fs.ReadExactly(page0, 0, page0.Length);
            return ((uint)page0[WordOffset] << 24) | ((uint)page0[WordOffset + 1] << 16)
                 | ((uint)page0[WordOffset + 2] << 8) | page0[WordOffset + 3];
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

        private static UserEntry UserOf(INdfsFileSystem ndfs, int index)
        {
            return ndfs.GetUser(index) ?? throw new InvalidOperationException("no user " + index);
        }

        /// <summary>
        /// Runs <paramref name="body"/> on a read-write mount and closes it, so the writes reach the file.
        /// </summary>
        private static void WithMount(string image, Action<INdfsFileSystem> body)
        {
            using var stream = new FileStream(image, FileMode.Open, FileAccess.ReadWrite);
            var driver = new NdfsDriver();
            driver.Mount(stream, readOnly: false);
            try
            {
                body(driver.GetFileSystem()!);
            }
            finally
            {
                driver.Dispose();
            }
        }

        /// <summary>
        /// Runs <paramref name="body"/> on a block device and file system made by hand, as the
        /// analyzer needs them, and writes the device back to the file.
        /// </summary>
        private static void WithDevice(string image, Action<NdfsFileSystem, GenericBlockDevice> body)
        {
            byte[] bytes = File.ReadAllBytes(image);
            using var stream = new MemoryStream();
            stream.Write(bytes, 0, bytes.Length);
            stream.Position = 0;
            var device = new GenericBlockDevice(NdfsBlockDeviceDescriptor.Create(bytes.Length));
            device.Mount(stream, readOnly: false);
            var ndfs = new NdfsFileSystem();
            ndfs.Initialize(device);
            body(ndfs, device);
            device.Flush();
            File.WriteAllBytes(image, stream.ToArray());
            ndfs.Dispose();
            device.Dispose();
        }

        /// <summary>
        /// The measured lane-2 sequence (DST4, SINTRAN III L): CREATE-USER on a user page that already
        /// exists changes nothing, GIVE-USER-SPACE 10 takes 10, TAKE-USER-SPACE 5 gives 5 back,
        /// DELETE-USER gives the user's reserved pages back.
        /// </summary>
        [Test]
        public void Lane2Dst4Sequence_StepsFromTheStoredValue()
        {
            string image = MakeImage("dst4.img", 4986);

            WithMount(image, ndfs =>
            {
                Assert.That(ndfs.AddUser("DST4", 0), Is.True);
                Assert.That(ndfs.GetUnreservedPages(), Is.EqualTo(4986u), "CREATE-USER");
            });
            Assert.That(OnDisk(image), Is.EqualTo(4986u), "CREATE-USER on disk");

            WithMount(image, ndfs =>
            {
                int index = IndexOf(ndfs, "DST4");
                Assert.That(ndfs.UpdateUserQuota(index, 10), Is.True);
                Assert.That(ndfs.GetUnreservedPages(), Is.EqualTo(4976u), "GIVE-USER-SPACE 10");
            });
            Assert.That(OnDisk(image), Is.EqualTo(4976u), "GIVE-USER-SPACE 10 on disk");

            WithMount(image, ndfs =>
            {
                int index = IndexOf(ndfs, "DST4");
                Assert.That(ndfs.UpdateUserQuota(index, 5), Is.True);
                Assert.That(ndfs.GetUnreservedPages(), Is.EqualTo(4981u), "TAKE-USER-SPACE 5");
            });
            Assert.That(OnDisk(image), Is.EqualTo(4981u), "TAKE-USER-SPACE 5 on disk");

            WithMount(image, ndfs =>
            {
                Assert.That(ndfs.RemoveUser(IndexOf(ndfs, "DST4")), Is.True);
                Assert.That(ndfs.GetUnreservedPages(), Is.EqualTo(4986u), "DELETE-USER");
            });
            Assert.That(OnDisk(image), Is.EqualTo(4986u), "DELETE-USER on disk");
        }

        [Test]
        public void CreateUserWithQuota_IsCreateThenGive()
        {
            string image = MakeImage("give.img", 4986);
            WithMount(image, ndfs => Assert.That(ndfs.AddUser("ALPHA", 100), Is.True));
            Assert.That(OnDisk(image), Is.EqualTo(4886u));
        }

        [Test]
        public void WritingAndDeletingANormalFile_LeavesTheStoredValue()
        {
            string image = MakeImage("file.img", 4986);
            WithMount(image, ndfs => ndfs.WriteFile("SYSTEM/A:DATA", new byte[5000]));
            Assert.That(OnDisk(image), Is.EqualTo(4986u), "after the write");

            WithMount(image, ndfs => ndfs.WriteFile("SYSTEM/A:DATA", new byte[9000]));
            Assert.That(OnDisk(image), Is.EqualTo(4986u), "after the overwrite");

            WithMount(image, ndfs => ndfs.DeleteFile("SYSTEM/A:DATA"));
            Assert.That(OnDisk(image), Is.EqualTo(4986u), "after the delete");
        }

        /// <summary>
        /// WUSER: a user entry that needs a new user-file data page takes T + 1 = 1 (the user-file
        /// index page already exists, T = 0). The created image holds user-file data page 0 (users
        /// 0..31), so user 32 is the first that needs a new one.
        /// </summary>
        [Test]
        public void NewUserFileDataPage_TakesOne()
        {
            string image = MakeImage("userpage.img", 4986);
            WithMount(image, ndfs =>
            {
                for (int i = 1; i < 32; i++)
                    Assert.That(ndfs.AddUser("U" + i, 0), Is.True);
                Assert.That(ndfs.GetUnreservedPages(), Is.EqualTo(4986u), "users 1..31 fit in page 0");

                Assert.That(ndfs.AddUser("U32", 0), Is.True);
                Assert.That(IndexOf(ndfs, "U32"), Is.EqualTo(32));
                Assert.That(ndfs.GetUnreservedPages(), Is.EqualTo(4985u), "user 32 takes a new data page");

                Assert.That(ndfs.AddUser("U33", 0), Is.True);
                Assert.That(ndfs.GetUnreservedPages(), Is.EqualTo(4985u), "user 33 uses that page");
            });
            Assert.That(OnDisk(image), Is.EqualTo(4985u));
        }

        /// <summary>
        /// WOBJE: a new object-file data page is charged to the owning user's pages used, not taken
        /// from unreserved.
        /// </summary>
        [Test]
        public void NewObjectFileDataPage_TakesNothing_ChargesTheUser()
        {
            string image = MakeImage("objpage.img", 4986);
            WithMount(image, ndfs =>
            {
                Assert.That(ndfs.AddUser("ALPHA", 100), Is.True);
                Assert.That(ndfs.GetUnreservedPages(), Is.EqualTo(4886u));
                int alpha = IndexOf(ndfs, "ALPHA");
                uint used0 = UserOf(ndfs, alpha).PagesUsed;

                // First file: a new object-file data page for ALPHA.
                ndfs.WriteFile("ALPHA/A:DATA", new byte[] { 1, 2, 3 });
                uint used1 = UserOf(ndfs, alpha).PagesUsed;
                Assert.That(ndfs.GetUnreservedPages(), Is.EqualTo(4886u), "new object page");

                // Second file of the same size: same object page, no new one.
                ndfs.WriteFile("ALPHA/B:DATA", new byte[] { 1, 2, 3 });
                uint used2 = UserOf(ndfs, alpha).PagesUsed;
                Assert.That(ndfs.GetUnreservedPages(), Is.EqualTo(4886u), "same object page");

                Assert.That(used1 - used0, Is.EqualTo((used2 - used1) + 1), "the object page is charged to ALPHA");
            });
            Assert.That(OnDisk(image), Is.EqualTo(4886u));
        }

        /// <summary>
        /// WOBJE/WINDX: user U owns object-file pages U*8..U*8+7, so user 64's first file is on
        /// page 512. The Indexed object file becomes SubIndexed (a new sub-index page) and a new
        /// inner index page is linked into it: T = 2, measured on SINTRAN (OBG7).
        /// </summary>
        [Test]
        public void ObjectFileIndexedToSubIndexed_WithANewInnerIndex_TakesTwo()
        {
            string image = MakeImage("subidx.img", 4986);
            WithMount(image, ndfs =>
            {
                for (int i = 1; i <= 64; i++)
                    Assert.That(ndfs.AddUser("U" + i, 0), Is.True);
                Assert.That(IndexOf(ndfs, "U64"), Is.EqualTo(64));

                // New user-file data pages for users 32 and 64, one each.
                Assert.That(ndfs.GetUnreservedPages(), Is.EqualTo(4984u));

                // Give user 64 room for its files, so the writes below need no GIVE of their own.
                Assert.That(ndfs.UpdateUserQuota(64, 10), Is.True);
                Assert.That(ndfs.GetUnreservedPages(), Is.EqualTo(4974u));
                Assert.That(ndfs.GetMasterBlock().ObjectFilePointer!.Type, Is.EqualTo(BlockPointer.PointerType.Indexed));

                ndfs.WriteFile("U64/A:DATA", new byte[] { 1, 2, 3 });
                Assert.That(ndfs.GetMasterBlock().ObjectFilePointer!.Type, Is.EqualTo(BlockPointer.PointerType.SubIndexed));
                Assert.That(ndfs.GetUnreservedPages(), Is.EqualTo(4972u));

                // A second file of user 64: same inner index, same object page, nothing taken.
                ndfs.WriteFile("U64/B:DATA", new byte[] { 1, 2, 3 });
                Assert.That(ndfs.GetUnreservedPages(), Is.EqualTo(4972u));
            });
            Assert.That(OnDisk(image), Is.EqualTo(4972u));
        }

        /// <summary>
        /// GIVE-USER-SPACE refuses with 54B against the STORED value, and changes nothing.
        /// </summary>
        [Test]
        public void Give_MoreThanTheStoredValue_IsRefused54B()
        {
            string image = MakeImage("refuse.img", 50);
            WithMount(image, ndfs =>
            {
                Assert.That(ndfs.AddUser("ALPHA", 0), Is.True);
                int alpha = IndexOf(ndfs, "ALPHA");
                Assert.That(ndfs.UpdateUserQuota(alpha, 51), Is.False);
                Assert.That(UserOf(ndfs, alpha).PagesReserved, Is.EqualTo(0u));
                Assert.That(ndfs.GetUnreservedPages(), Is.EqualTo(50u));

                // CREATE-USER then GIVE 60: the give is refused, and no user is left behind.
                Assert.That(ndfs.AddUser("BETA", 60), Is.False);
                Assert.That(IndexOf(ndfs, "BETA"), Is.EqualTo(-1));
                Assert.That(ndfs.GetUnreservedPages(), Is.EqualTo(50u));

                Assert.That(ndfs.UpdateUserQuota(alpha, 50), Is.True);
                Assert.That(ndfs.GetUnreservedPages(), Is.EqualTo(0u));
            });
            Assert.That(OnDisk(image), Is.EqualTo(0u));
        }

        /// <summary>
        /// An index or data page take that would push unreserved below 0: what SINTRAN does there has
        /// not been read, so it stops by name instead of clamping to 0.
        /// </summary>
        [Test]
        public void PageTakeBelowZero_StopsByName()
        {
            string image = MakeImage("zero.img", 0);

            // No user may hold an unused reserved page either, or the library would take it back first
            // (TakeBackUnusedFor): SYSTEM down to its used pages, then the word patched back to 0.
            WithMount(image, ndfs => Assert.That(ndfs.UpdateUserQuota(0, UserOf(ndfs, 0).PagesUsed), Is.True));
            SetWord(image, 0);

            WithMount(image, ndfs =>
            {
                for (int i = 1; i < 32; i++)
                    Assert.That(ndfs.AddUser("U" + i, 0), Is.True);

                NotSupportedException? ex = Assert.Throws<NotSupportedException>(() => ndfs.AddUser("U32", 0));
                Assert.That(ex!.Message, Does.Contain("below 0"));
                Assert.That(IndexOf(ndfs, "U32"), Is.EqualTo(-1), "nothing changed");
                Assert.That(ndfs.GetUnreservedPages(), Is.EqualTo(0u));
            });
            Assert.That(OnDisk(image), Is.EqualTo(0u));
        }

        private string MakeFloppy(string name)
        {
            string path = Path.Combine(_testDir, name);
            NdfsImageCreator.CreateImageFromTemplate(path, NdfsImageTemplate.Floppy360KB, "FLOPPY");
            return path;
        }

        /// <summary>
        /// Library convenience chosen by Ronny (2026-12-21), not SINTRAN behaviour: a write that needs more
        /// pages than the user has reserved takes them off the stored unreserved count, and when that is too
        /// low first takes SYSTEM's unused reserved pages back into it (as TAKE-USER-SPACE would). A fresh
        /// floppy gives SYSTEM every page, so unreserved is 0.
        /// </summary>
        [Test]
        public void Write_UnreservedTooLow_TakesSystemsUnusedPagesBack()
        {
            string image = MakeFloppy("takeback.img");
            WithMount(image, ndfs =>
            {
                Assert.That(ndfs.GetUnreservedPages(), Is.EqualTo(0u), "a fresh floppy");
                Assert.That(ndfs.AddUser("ALICE", 0), Is.True);
                int alice = IndexOf(ndfs, "ALICE");
                uint systemBefore = UserOf(ndfs, 0).PagesReserved;

                ndfs.WriteFile("ALICE/A:DATA", new byte[] { 1, 2, 3 });

                uint given = UserOf(ndfs, alice).PagesReserved;
                Assert.That(given, Is.GreaterThan(0u));
                Assert.That(UserOf(ndfs, alice).PagesUsed, Is.LessThanOrEqualTo(given));
                Assert.That(UserOf(ndfs, 0).PagesReserved, Is.EqualTo(systemBefore - given), "SYSTEM gave exactly what ALICE got");
                Assert.That(ndfs.GetUnreservedPages(), Is.EqualTo(0u), "only what is needed is taken back");
            });
            Assert.That(OnDisk(image), Is.EqualTo(0u));
        }

        /// <summary>
        /// The same convenience refuses only when the disc is truly full: the stored count plus SYSTEM's
        /// unused reserved pages is still too small. Nothing changes.
        /// </summary>
        [Test]
        public void Write_TrulyFull_IsRefused()
        {
            string image = MakeFloppy("full.img");
            WithMount(image, ndfs =>
            {
                Assert.That(ndfs.AddUser("ALICE", 0), Is.True);
                uint systemBefore = UserOf(ndfs, 0).PagesReserved;

                // More pages than the whole floppy has.
                Assert.Throws<InvalidOperationException>(() => ndfs.WriteFile("ALICE/BIG:DATA", new byte[200 * 2048]));
                Assert.That(UserOf(ndfs, IndexOf(ndfs, "ALICE")).PagesReserved, Is.EqualTo(0u));
                Assert.That(UserOf(ndfs, 0).PagesReserved, Is.EqualTo(systemBefore));
                Assert.That(ndfs.GetUnreservedPages(), Is.EqualTo(0u));
            });
        }

        /// <summary>
        /// The folder-style new user (CreateDirectory) gets 10% of the unused pages, at least 100, given with
        /// GIVE-USER-SPACE off the stored count (Ronny, 2026-12-21).
        /// </summary>
        [Test]
        public void CreateDirectory_DefaultQuota_IsGivenOffTheStoredCount()
        {
            string image = MakeImage("default.img", 18466);
            using (var stream = new FileStream(image, FileMode.Open, FileAccess.ReadWrite))
            {
                var driver = new NdfsDriver();
                driver.Mount(stream, readOnly: false);
                INdfsFileSystem ndfs = driver.GetFileSystem()!;
                uint unused = ndfs.GetBitFile().GetUnusedPages();
                uint expected = Math.Max(100u, unused / 10);
                driver.CreateDirectory("/ALPHA");
                Assert.That(UserOf(ndfs, IndexOf(ndfs, "ALPHA")).PagesReserved, Is.EqualTo(expected));
                Assert.That(ndfs.GetUnreservedPages(), Is.EqualTo(18466u - expected));
                driver.Dispose();
            }
        }

        /// <summary>
        /// On a fresh floppy nothing is unreserved: the default quota comes from SYSTEM's unused pages.
        /// </summary>
        [Test]
        public void CreateDirectory_DefaultQuota_TakesSystemsUnusedPagesBack()
        {
            string image = MakeFloppy("default-floppy.img");
            using (var stream = new FileStream(image, FileMode.Open, FileAccess.ReadWrite))
            {
                var driver = new NdfsDriver();
                driver.Mount(stream, readOnly: false);
                INdfsFileSystem ndfs = driver.GetFileSystem()!;
                uint systemBefore = UserOf(ndfs, 0).PagesReserved;
                driver.CreateDirectory("/ALPHA");
                Assert.That(UserOf(ndfs, IndexOf(ndfs, "ALPHA")).PagesReserved, Is.EqualTo(100u));
                Assert.That(UserOf(ndfs, 0).PagesReserved, Is.EqualTo(systemBefore - 100));
                Assert.That(ndfs.GetUnreservedPages(), Is.EqualTo(0u));
                driver.Dispose();
            }
        }

        /// <summary>
        /// Option A (Ronny, 2026-12-21): when the default cannot be given in full, a later user gets what is
        /// left (the stored count plus SYSTEM's unused pages), down to 0, and is still created.
        /// </summary>
        [Test]
        public void CreateDirectory_DefaultQuota_LaterUsersGetWhatIsLeft()
        {
            string image = MakeFloppy("default-left.img");
            using (var stream = new FileStream(image, FileMode.Open, FileAccess.ReadWrite))
            {
                var driver = new NdfsDriver();
                driver.Mount(stream, readOnly: false);
                INdfsFileSystem ndfs = driver.GetFileSystem()!;
                UserEntry system = UserOf(ndfs, 0);
                uint spare = system.PagesReserved - system.PagesUsed;
                Assert.That(spare, Is.GreaterThan(100u).And.LessThan(200u), "a 360 KB floppy");

                driver.CreateDirectory("/ALPHA");
                Assert.That(UserOf(ndfs, IndexOf(ndfs, "ALPHA")).PagesReserved, Is.EqualTo(100u));

                // A1: "left" also counts the other users' unused pages. BETA gets its 100: SYSTEM gives all
                // its unused pages first, then ALPHA (the most unused) gives the rest.
                driver.CreateDirectory("/BETA");
                Assert.That(UserOf(ndfs, IndexOf(ndfs, "BETA")).PagesReserved, Is.EqualTo(100u));
                Assert.That(UserOf(ndfs, 0).PagesReserved, Is.EqualTo(UserOf(ndfs, 0).PagesUsed), "SYSTEM gave all its unused pages");
                Assert.That(UserOf(ndfs, IndexOf(ndfs, "ALPHA")).PagesReserved, Is.EqualTo(spare - 100), "ALPHA gave the rest");
                Assert.That(ndfs.GetUnreservedPages(), Is.EqualTo(0u));

                // Every page is now reserved and none used but the system's: a user whose default cannot be
                // given in full gets what is left and is still created.
                for (int i = 0; i < 3; i++)
                    driver.CreateDirectory("/LATE" + i);
                Assert.That(UserOf(ndfs, IndexOf(ndfs, "LATE2")).PagesReserved, Is.LessThanOrEqualTo(100u));
                Assert.That(ndfs.GetUnreservedPages(), Is.EqualTo(0u));

                driver.Dispose();
            }
        }
        /// <summary>
        /// A1 (Ronny, 2026-12-21): when the stored count plus SYSTEM's unused pages is too small, a write
        /// takes unused reserved pages back from the other users, the one with the most unused first,
        /// never from the writing user, only what is needed.
        /// </summary>
        [Test]
        public void Write_AllPagesReservedByOthers_TakesFromTheUserWithTheMostUnused()
        {
            string path = Path.Combine(_testDir, "a1.img");
            NdfsImageCreator.CreateImage(path, new NdfsImageCreationOptions
            {
                Template = NdfsImageTemplate.Custom,
                CustomNdfsPages = 90000,
                DevicePages = 90000,
                ControllerType = NdfsControllerType.Smd,
                DirectoryName = "A1"
            });
            WithMount(path, ndfs =>
            {
                // SYSTEM keeps nothing unused; BIG and SMALL hold every other page.
                Assert.That(ndfs.UpdateUserQuota(0, UserOf(ndfs, 0).PagesUsed), Is.True);
                uint all = ndfs.GetUnreservedPages();
                Assert.That(ndfs.AddUser("BIG", all - 1000), Is.True);
                Assert.That(ndfs.AddUser("SMALL", 1000), Is.True);
                Assert.That(ndfs.GetUnreservedPages(), Is.EqualTo(0u));
                Assert.That(ndfs.AddUser("LATE", 0), Is.True);

                int big = IndexOf(ndfs, "BIG"), small = IndexOf(ndfs, "SMALL"), late = IndexOf(ndfs, "LATE");
                uint bigBefore = UserOf(ndfs, big).PagesReserved;

                ndfs.WriteFile("LATE/A:DATA", new byte[] { 1, 2, 3 });

                uint given = UserOf(ndfs, late).PagesReserved;
                Assert.That(given, Is.GreaterThan(0u));
                Assert.That(UserOf(ndfs, big).PagesReserved, Is.EqualTo(bigBefore - given), "the most unused gives");
                Assert.That(UserOf(ndfs, small).PagesReserved, Is.EqualTo(1000u), "the other is not touched");
                Assert.That(ndfs.GetUnreservedPages(), Is.EqualTo(0u), "only what is needed");
            });
        }
        /// <summary>
        /// A1 tie rule: on equal unused counts the lower user index gives first.
        /// </summary>
        [Test]
        public void Write_TieOnUnused_LowerUserIndexGivesFirst()
        {
            string image = MakeImage("tie.img", 4986);
            WithMount(image, ndfs =>
            {
                Assert.That(ndfs.UpdateUserQuota(0, UserOf(ndfs, 0).PagesUsed), Is.True);
                Assert.That(ndfs.AddUser("TIEA", 50), Is.True);
                Assert.That(ndfs.AddUser("TIEB", 50), Is.True);
                Assert.That(ndfs.AddUser("TIEW", 0), Is.True);
            });
            SetWord(image, 0);

            WithMount(image, ndfs =>
            {
                int a = IndexOf(ndfs, "TIEA"), b = IndexOf(ndfs, "TIEB"), w = IndexOf(ndfs, "TIEW");
                Assert.That(a, Is.LessThan(b));
                ndfs.WriteFile("TIEW/A:DATA", new byte[] { 1, 2, 3 });
                uint given = UserOf(ndfs, w).PagesReserved;
                Assert.That(given, Is.EqualTo(3u), "the write needs 3 pages");
                Assert.That(UserOf(ndfs, a).PagesReserved, Is.EqualTo(50u - given));
                Assert.That(UserOf(ndfs, b).PagesReserved, Is.EqualTo(50u));
                Assert.That(ndfs.GetUnreservedPages(), Is.EqualTo(0u));
            });
        }

        /// <summary>
        /// AddUser with a quota the stored count cannot give is refused with 54B BEFORE any page is taken
        /// back for its new user-file data page: the pack is byte-identical afterwards.
        /// </summary>
        [Test]
        public void AddUser_QuotaRefused54B_ChangesNothing_EvenWhenANewUserPageIsNeeded()
        {
            string image = MakeImage("refuse-page.img", 0);
            WithMount(image, ndfs =>
            {
                for (int i = 1; i < 32; i++)
                    Assert.That(ndfs.AddUser("U" + i, 0), Is.True);
                Assert.That(UserOf(ndfs, 0).PagesReserved, Is.GreaterThan(UserOf(ndfs, 0).PagesUsed), "SYSTEM has unused pages");
                Assert.That(ndfs.GetUnreservedPages(), Is.EqualTo(0u));
            });

            byte[] before = File.ReadAllBytes(image);
            WithMount(image, ndfs => Assert.That(ndfs.AddUser("U32", 1), Is.False));
            Assert.That(File.ReadAllBytes(image), Is.EqualTo(before), "nothing written");
        }
        /// <summary>
        /// Image creation: CREATE-DIRECTORY (size - 1 - bit-file pages), WUSER (-2), WOBJE (-1), then
        /// GIVE every user's quota, the extra users' quotas included.
        /// </summary>
        [Test]
        public void ImageCreation_GivesEveryUsersQuota()
        {
            string path = Path.Combine(_testDir, "users.img");
            var options = new NdfsImageCreationOptions
            {
                Template = NdfsImageTemplate.Smd75MB,
                DirectoryName = "PACK-ONE",
                Users = new List<NdfsUserCreationInfo>
                {
                    new NdfsUserCreationInfo { UserName = "ALPHA", PageQuota = 100 },
                    new NdfsUserCreationInfo { UserName = "BETA", PageQuota = 25 },
                }
            };
            NdfsImageCreator.CreateImage(path, options);

            // 36945 - 1 - 3 (CREATE-DIRECTORY) - 2 (WUSER) - 1 (WOBJE) - 18472 (SYSTEM) - 100 - 25
            Assert.That(OnDisk(path), Is.EqualTo(18341u));
        }

        /// <summary>
        /// The analyzer must not compare the stored value with the free page count.
        /// </summary>
        [Test]
        public void Analyzer_DoesNotCallTheStoredValueAMismatch()
        {
            string image = MakeImage("analyze.img", 4986);
            WithDevice(image, (ndfs, device) =>
            {
                AnalysisReport report = new NdfsAnalyzer(ndfs, device).Analyze();
                for (int i = 0; i < report.Issues.Count; i++)
                    Assert.That(report.Issues[i].Category, Is.Not.EqualTo(IssueCategory.UnreservedPagesMismatch));

                var repair = new NdfsRepairTool(ndfs, device, report);
                RepairPlan plan = repair.GenerateRepairPlan();
                for (int i = 0; i < plan.Actions.Count; i++)
                    Assert.That(plan.Actions[i].ActionType, Is.Not.EqualTo(RepairActionType.FixUnreservedPages));
            });
            Assert.That(OnDisk(image), Is.EqualTo(4986u));
        }

        /// <summary>
        /// The repair tool must never rewrite the stored value; asked to, it stops by name.
        /// </summary>
        [Test]
        public void RepairTool_FixUnreservedPages_StopsByName_AndWritesNothing()
        {
            string image = MakeImage("repair.img", 4986);
            WithDevice(image, (ndfs, device) =>
            {
                AnalysisReport report = new NdfsAnalyzer(ndfs, device).Analyze();
                var repair = new NdfsRepairTool(ndfs, device, report);
                var plan = new RepairPlan();
                var action = new RepairAction { ActionType = RepairActionType.FixUnreservedPages, AutoApprove = true };
                plan.Actions.Add(action);

                RepairResult result = repair.ExecuteRepairs(plan, autoApproveAll: true);
                Assert.That(result.FailedActions.Count, Is.EqualTo(1));
                Assert.That(action.ErrorMessage, Does.Contain("no check of the unreserved"));
            });
            Assert.That(OnDisk(image), Is.EqualTo(4986u));
        }
    }
}
