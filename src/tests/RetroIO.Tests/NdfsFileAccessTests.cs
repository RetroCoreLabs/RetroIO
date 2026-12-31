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
using RetroIO.Storage.Ndfs.Security;

namespace RetroIO.Tests
{
    /// <summary>
    /// What one user may do with a file (<see cref="INdfsFileSystem.GetFileRights"/>), as SINTRAN's GFIAC
    /// (S3FS 057771B) works it out.
    /// </summary>
    /// <remarks>
    /// The same cases as norskdata-ndfs ndfs-c tests/test_file_access.c, ndfs-py tests/test_file_access.py and
    /// ndfs-ts tests/file-access.test.ts. Every expected answer comes from a run on SINTRAN L or a read of the carve: nd-lang
    /// docs/measurements/s3fs-vs-ndfs-c-2026-12-19.md row 76 and the sections after it; NDInsight
    /// tools/sintran-segment-carver/versions/L-VSX-500/re/file-system-s3fs/routines/057771-GFIAC/README.md.
    /// </remarks>
    [TestFixture]
    public class NdfsFileAccessTests
    {
        // The directory index the tests give this pack; the rules only compare it.
        private const byte DirIx = 3;
        private const string File = "S3A/S3-F:DATA";

        private NdfsDriver? _driver;
        private MemoryStream? _stream;

        [TearDown]
        public void TearDown()
        {
            _driver?.Dispose();
            _driver = null;
            _stream?.Dispose();
            _stream = null;
        }

        /// <summary>
        /// Rights letters as SINTRAN's access commands write them.
        /// </summary>
        private static byte R(string letters)
        {
            int output = 0;
            for (int i = 0; i < letters.Length; i++)
            {
                output |= letters[i] switch
                {
                    'R' => 1,
                    'W' => 2,
                    'A' => 4,
                    'C' => 8,
                    'D' => 16,
                    _ => 0,
                };
            }

            return (byte)output;
        }

        /// <summary>
        /// The access word "public,friend,own", as SET-FILE-ACCESS takes it.
        /// </summary>
        private static ushort Word(string pub, string fri, string own)
        {
            return (ushort)((R(pub) << 10) | (R(fri) << 5) | R(own));
        }

        private static byte IndexOf(INdfsFileSystem fs, string name)
        {
            IReadOnlyList<UserEntry> users = fs.GetUsers();
            for (int i = 0; i < users.Count; i++)
            {
                if (users[i].UserName == name)
                    return (byte)users[i].UserIndex;
            }

            throw new KeyNotFoundException(name);
        }

        /// <summary>
        /// S3AC1: owner S3A, users S3B (friend, own setting R) and S3C; S3-F:DATA in S3A.
        /// </summary>
        private INdfsFileSystem Pack(ushort access)
        {
            byte[] image = NdfsImageCreator.CreateImageBytes(new NdfsImageCreationOptions
            {
                Template = NdfsImageTemplate.Smd75MB,
            });
            _stream = new MemoryStream();
            _stream.Write(image, 0, image.Length);
            _stream.Position = 0;
            _driver = new NdfsDriver();
            _driver.Mount(_stream, false);
            INdfsFileSystem fs = _driver.GetFileSystem()!;
            Assert.That(fs.AddUser("S3A", 100), Is.True);
            Assert.That(fs.AddUser("S3B", 100), Is.True);
            Assert.That(fs.AddUser("S3C", 100), Is.True);
            fs.AddFriend("S3A", "S3B", "R");
            fs.WriteFile(File, new byte[] { 1 });
            fs.SetFileAccess(File, access);
            return fs;
        }

        private static byte Here(INdfsFileSystem fs, string user, ushort field13b = 0)
        {
            return fs.GetFileRights(File, (ushort)((DirIx << 8) | IndexOf(fs, user)), null, DirIx, field13b);
        }

        private static byte Elsewhere(INdfsFileSystem fs, string name, byte indexAtHome)
        {
            return fs.GetFileRights(File, (ushort)(((DirIx + 1) << 8) | indexAtHome), name, DirIx, 0);
        }

        /// <summary>
        /// S3AC2: RW,RW,RWACD and friend setting R: read but NOT WRITE ACCESS.
        /// </summary>
        [Test]
        public void FriendGetsFriendGroupAndOwnSetting()
        {
            Assert.That(Here(Pack(Word("RW", "RW", "RWACD")), "S3B"), Is.EqualTo(R("R")));
        }

        /// <summary>
        /// S3AC3: S3C, not a friend, read and wrote with public RW.
        /// </summary>
        [Test]
        public void OtherUserGetsPublic()
        {
            Assert.That(Here(Pack(Word("RW", "RW", "RWACD")), "S3C"), Is.EqualTo(R("RW")));
        }

        /// <summary>
        /// S3OW1: RWA,RWA,R: the owner read but got NOT WRITE ACCESS.
        /// </summary>
        [Test]
        public void OwnerGetsOwnerGroupOnly()
        {
            Assert.That(Here(Pack(Word("RWA", "RWA", "R")), "S3A"), Is.EqualTo(R("R")));
        }

        /// <summary>
        /// S3SY2: N,N,RWACD: SYSTEM got NOT READ ACCESS and NOT WRITE ACCESS.
        /// </summary>
        [Test]
        public void SystemHasNoBypass()
        {
            Assert.That(Here(Pack(Word("N", "N", "RWACD")), "SYSTEM"), Is.EqualTo(0));
        }

        /// <summary>
        /// GFIAC 060014B BSKP ONE 30. The measured fields (002001B main disc, 020401B floppy, write-protected or not)
        /// have bit 3 clear: no cut.
        /// </summary>
        [Test]
        public void Field13BBit3CutsToReadAndCommon()
        {
            INdfsFileSystem fs = Pack(Word("RWACD", "RWACD", "RWACD"));
            Assert.That(Here(fs, "S3A", Convert.ToUInt16("002001", 8)), Is.EqualTo(R("RWACD")));
            Assert.That(Here(fs, "S3C", Convert.ToUInt16("020401", 8)), Is.EqualTo(R("RWACD")));
            Assert.That(Here(fs, "S3A", (ushort)(Convert.ToUInt16("002001", 8) | 8)), Is.EqualTo(R("RC")));
            Assert.That(Here(fs, "S3B", 8), Is.EqualTo(R("R")), "friend setting R, then the cut");
        }

        /// <summary>
        /// The owner test compares the whole CUSER word; the lookup by name needs the name.
        /// </summary>
        [Test]
        public void AnotherDirectoryWithoutANameStops()
        {
            INdfsFileSystem fs = Pack(Word("RWACD", "RWACD", "RWACD"));
            Assert.Throws<NdfsOtherDirectoryException>(() =>
                fs.GetFileRights(File, (ushort)(((DirIx + 1) << 8) | IndexOf(fs, "S3A")), null, DirIx, 0));
        }

        /// <summary>
        /// GUSEN/GUSEI: S3B's index at home (77) says nothing; his index here names him in S3A's slot.
        /// </summary>
        [Test]
        public void AnotherDirectoryFriendIsFoundByName()
        {
            Assert.That(Elsewhere(Pack(Word("RW", "RW", "RWACD")), "S3B", 77), Is.EqualTo(R("R")));
        }

        /// <summary>
        /// A user called S3A elsewhere is not the owner and is no friend of S3A: public.
        /// </summary>
        [Test]
        public void AnotherDirectoryOwnerNameIsNotTheOwner()
        {
            INdfsFileSystem fs = Pack(Word("RW", "RW", "RWACD"));
            Assert.That(Elsewhere(fs, "S3A", IndexOf(fs, "S3A")), Is.EqualTo(R("RW")));
        }

        /// <summary>
        /// No match, or a match only as an abbreviation (COMPS), gives public (060043B-060047B).
        /// </summary>
        [Test]
        public void AnotherDirectoryNeedsTheExactName()
        {
            INdfsFileSystem fs = Pack(Word("RW", "RWACD", "RWACD"));
            Assert.That(Elsewhere(fs, "NOBODY", 5), Is.EqualTo(R("RW")));
            Assert.That(Elsewhere(fs, "S3", 5), Is.EqualTo(R("RW")));
            Assert.That(Elsewhere(fs, "S3BX", 5), Is.EqualTo(R("RW")));
        }

        /// <summary>
        /// SYSTEM is index 0 here: a friend from this directory, public from another (060043B-060047B).
        /// </summary>
        [Test]
        public void AnotherDirectoryIndex0GetsPublic()
        {
            INdfsFileSystem fs = Pack(Word("N", "RWACD", "RWACD"));
            Assert.That(IndexOf(fs, "SYSTEM"), Is.EqualTo(0));
            fs.AddFriend("S3A", "SYSTEM", "RWACD");
            Assert.That(Here(fs, "SYSTEM"), Is.EqualTo(R("RWACD")));
            Assert.That(Elsewhere(fs, "SYSTEM", 0), Is.EqualTo(0));
        }

        [Test]
        public void MissingFileThrows()
        {
            INdfsFileSystem fs = Pack(Word("R", "R", "R"));
            Assert.Throws<FileNotFoundException>(() =>
                fs.GetFileRights("S3A/NONE:DATA", (ushort)((DirIx << 8) | IndexOf(fs, "S3A")), null, DirIx, 0));
        }

        /// <summary>
        /// CheckAccess: the owner gets the owner group only (S3OW1). Until 2026-12-20 the owner always got full access.
        /// </summary>
        [Test]
        public void CheckAccessOwnerUsesOwnerGroup()
        {
            UserEntry owner = new UserEntry { UserIndex = 4, UserName = "S3A" };
            ObjectEntry file = new ObjectEntry { UserIndex = 4, AccessBits = Word("RWA", "RWA", "R") };
            Assert.That(AccessControl.CheckAccess(file, owner, owner, FileOperationType.Read), Is.True);
            Assert.That(AccessControl.CheckAccess(file, owner, owner, FileOperationType.Write), Is.False);
        }

        /// <summary>
        /// CheckAccess: a friend gets the file's friend group AND his slot (S3AC2). Until 2026-12-20 the slot replaced
        /// the file's friend group.
        /// </summary>
        [Test]
        public void CheckAccessFriendSlotDoesNotAddToTheFileGroup()
        {
            UserEntry owner = new UserEntry { UserIndex = 4, UserName = "S3A" };
            UserEntry friend = new UserEntry { UserIndex = 5, UserName = "S3B" };
            Assert.That(owner.AddFriend(5, 0x03), Is.True);
            ObjectEntry file = new ObjectEntry { UserIndex = 4, AccessBits = Word("N", "R", "RWACD") };
            Assert.That(AccessControl.CheckAccess(file, friend, owner, FileOperationType.Read), Is.True);
            Assert.That(AccessControl.CheckAccess(file, friend, owner, FileOperationType.Write), Is.False);
        }
    }
}
