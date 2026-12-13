//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;

using RetroIO.Protocols.Xmsg.Fa;
using RetroIO.Protocols.Xmsg.Ndfs;
using RetroIO.Protocols.Xmsg.Node.Services;
using RetroIO.Protocols.Xmsg.Qform;
using RetroIO.Protocols.Xmsg.Servers.Fa;
using RetroIO.Server.Core.FileSystem;
using RetroIO.Storage.Core;

using Xunit;
using Xunit.Abstractions;

namespace RetroIO.Protocols.Xmsg.Node.Tests
{
    /// <summary>
    /// The COSMOS file server reaches another user's files by rights (PLAN item 3(d), Ronny 2026-11-30):
    /// <c>(BOB)FILE</c> asked by ALICE is checked as ALICE, who is BOB's owner, friend or public, by the
    /// rights check in front of the pack's storage. A refusal is SINTRAN's own number for it: 73 NOT READ
    /// ACCESS, 70 NOT WRITE ACCESS, 56 NOT DIRECTORY ACCESS (SintranErrors, from NDIX release 3
    /// systemerrors.h). Error 48 is only for a wrong password.
    /// </summary>
    public sealed class FaRightsTests : IDisposable
    {
        // The reply field that carries a refusal is selector 1 with the error number (F2 0001 A2 nnnn).
        private const string Refused = "F20001A2";
        private const string NotReadAccess = "F20001A20049";
        private const string NotWriteAccess = "F20001A20046";
        private const string NotReadAndWriteAccess = "F20001A2004B";
        private const string NotDirectoryAccess = "F20001A20038";
        private const string FileAlreadyExists = "F20001A2003E";

        private readonly ITestOutputHelper _output;
        private readonly string _root;

        /// <summary>
        /// Makes a pack with users ALICE, BOB, CAROL and ADMIN. BOB has P.SYMB with no stored rights (the
        /// SINTRAN defaults: public R, friend RWA, own all) and S.SYMB with own all, friend R, public none.
        /// </summary>
        /// <param name="output">
        /// xUnit output sink.
        /// </param>
        public FaRightsTests(ITestOutputHelper output)
        {
            _output = output;
            _root = Path.Combine(Path.GetTempPath(), "fa-rights-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(_root, "ALICE"));
            Directory.CreateDirectory(Path.Combine(_root, "BOB"));
            Directory.CreateDirectory(Path.Combine(_root, "CAROL"));
            Directory.CreateDirectory(Path.Combine(_root, "ADMIN"));
            File.WriteAllText(Path.Combine(_root, "BOB", "P.SYMB"), "public");
            File.WriteAllText(Path.Combine(_root, "BOB", "S.SYMB"), "secret");

            FileRights secret = FileRights.Pack(FileRightBits.All, FileRightBits.Read, FileRightBits.None, false);
            LocalFileSystemBackend local = new LocalFileSystemBackend();
            local.SetObjectProperties(
                SystemSecurityContext.Instance,
                Path.Combine(_root, "BOB", "S.SYMB"),
                new Dictionary<string, object> { { FileRights.PropertyKey, secret.Word } });
        }

        /// <summary>
        /// Removes the pack.
        /// </summary>
        public void Dispose()
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, true);
            }
        }

        [Fact]
        public void AnotherUser_ReadsAPublicReadFile()
        {
            string open = Open(Host(true), "ALICE", "(BOB)P:SYMB", false);
            Assert.DoesNotContain(Refused, open);
        }

        [Fact]
        public void AnotherUser_IsRefusedAFileWithNoPublicRights_WithError73NotWrongPassword()
        {
            string open = Open(Host(true), "ALICE", "(BOB)S:SYMB", false);
            Assert.Contains(NotReadAccess, open);
        }

        [Fact]
        public void AnotherUser_IsRefusedAWrite_WithError70()
        {
            string open = Open(Host(true), "ALICE", "(BOB)P:SYMB", true);
            Assert.Contains(NotWriteAccess, open);
            Assert.Equal("public", File.ReadAllText(Path.Combine(_root, "BOB", "P.SYMB")));
        }

        [Fact]
        public void AnotherUser_IsRefusedANewFileInTheFolder_WithError56()
        {
            string open = Create(Host(true), "ALICE", "(BOB)N:SYMB");
            Assert.Contains(NotDirectoryAccess, open);
            Assert.False(File.Exists(Path.Combine(_root, "BOB", "N.SYMB")));
        }

        [Fact]
        public void AFriend_GetsTheFriendTier()
        {
            // CAROL is BOB's friend: S.SYMB gives a friend R only, so she reads it and may not write it.
            XmsgServerHost host = Host(true);
            Assert.DoesNotContain(Refused, Open(host, "CAROL", "(BOB)S:SYMB", false));
            Assert.Contains(NotWriteAccess, Open(host, "CAROL", "(BOB)S:SYMB", true));

            // P.SYMB has the defaults, friend RWA: she may write it.
            Assert.DoesNotContain(Refused, Open(host, "CAROL", "(BOB)P:SYMB", true));
        }

        [Fact]
        public void WithSecurityOff_EverythingIsAllowed()
        {
            XmsgServerHost host = Host(false);
            Assert.DoesNotContain(Refused, Open(host, "ALICE", "(BOB)S:SYMB", false));
            Assert.DoesNotContain(Refused, Open(host, "ALICE", "(BOB)S:SYMB", true));
        }

        /// <summary>
        /// Over the COSMOS file server an administrator gets only the rights the file itself gives, as
        /// SYSTEM does on SINTRAN (Ronny, 2026-12-13, plan item A4): BOB's S.SYMB gives the public no
        /// rights, so the read is refused with 73 and the replace with 75.
        /// </summary>
        /// <remarks>
        /// MEASURED 2026-12-12 on a private D100 copy (RetroIO 543dab0d, the live tests
        /// <c>SystemReadsOtherUsersClosedFile_OnD100</c> and <c>SystemWritesOtherUsersClosedFile_OnD100</c>):
        /// SYSTEM over <c>*FA-SERVER</c>, another user's file with public access NONE, read refused with
        /// 73 NOT READ ACCESS, replace refused with 75 NOT READ AND WRITE ACCESS.
        /// </remarks>
        [Fact]
        public void AnAdministrator_GetsOnlyTheFilesOwnRights_73OnARead_75OnAReplace()
        {
            XmsgServerHost host = Host(true);
            Assert.Contains(NotReadAccess, Open(host, "ADMIN", "(BOB)S:SYMB", false));
            Assert.Contains(NotReadAndWriteAccess, Open(host, "ADMIN", "(BOB)S:SYMB", true));
            Assert.Equal("secret", File.ReadAllText(Path.Combine(_root, "BOB", "S.SYMB")));
        }

        /// <summary>
        /// An administrator still gets what the file gives everybody: P.SYMB has the SINTRAN defaults,
        /// public R, so the read passes.
        /// </summary>
        [Fact]
        public void AnAdministrator_ReadsAFileThePublicMayRead()
        {
            Assert.DoesNotContain(Refused, Open(Host(true), "ADMIN", "(BOB)P:SYMB", false));
        }

        /// <summary>
        /// Every other front end (TNFS, FTP, management, Econet) calls the shared rights check with the
        /// user's own context, and there the administrator keeps full rights (Ronny, 2026-12-13): the same
        /// ADMIN context reads and writes BOB's S.SYMB straight through the check the COSMOS server sits on.
        /// </summary>
        [Fact]
        public void AnAdministrator_KeepsFullRights_ThroughTheSharedRightsCheck()
        {
            StorageFolderSettings rights = new StorageFolderSettings
            {
                HomeFolderPattern = Path.GetFullPath(_root).Replace('\\', '/').Trim('/') + "/" + StorageFolderSettings.UserToken,
            };
            RightsCheckingFileSystemBackend backend = new RightsCheckingFileSystemBackend(new LocalFileSystemBackend(true), rights, new Friends());
            ISecurityContext admin = new UserSecurityContext("ADMIN", "ADMIN", null, true);
            string path = Path.Combine(_root, "BOB", "S.SYMB");

            using (FileStream read = backend.OpenFile(admin, path, FileMode.Open, FileAccess.Read))
            {
                Assert.True(read.CanRead);
            }

            using (FileStream write = backend.OpenFile(admin, path, FileMode.Open, FileAccess.ReadWrite))
            {
                Assert.True(write.CanWrite);
            }

            // ALICE, no administrator, is refused the same read there: the check is on.
            Assert.Throws<UnauthorizedAccessException>(() => backend.OpenFile(new UserSecurityContext("ALICE", "ALICE"), path, FileMode.Open, FileAccess.Read));
        }

        [Fact]
        public void TheOwner_ReachesItsOwnFile_WhateverThePublicRights()
        {
            Assert.DoesNotContain(Refused, Open(Host(true), "BOB", "S:SYMB", false));
        }

        /// <summary>
        /// A create (the name in quotes) of a file that is already there is refused with SINTRAN error
        /// 62, FILE ALREADY EXISTS, and the file is left as it was.
        /// </summary>
        /// <remarks>
        /// MEASURED on D100's own file server on 2026-08-18 (NDInsight
        /// <c>SINTRAN/XMSG/DOC/WHAT-WE-DO-NOT-KNOW.md</c>, "OPEN 2026-08-18"). Before the fix the
        /// quotes were stripped and ignored, the open succeeded, and a create replaced the file.
        /// </remarks>
        [Fact]
        public void ACreateOfAnExistingFile_IsRefusedWith62_AndTheFileIsKept()
        {
            string open = Create(Host(false), "BOB", "P:SYMB");
            Assert.Contains(FileAlreadyExists, open);
            Assert.Equal("public", File.ReadAllText(Path.Combine(_root, "BOB", "P.SYMB")));
        }

        /// <summary>
        /// A create of a name that is not there makes the file.
        /// </summary>
        [Fact]
        public void ACreateOfANewName_MakesTheFile()
        {
            string open = Create(Host(false), "BOB", "NEW:SYMB");
            Assert.DoesNotContain(Refused, open);
            Assert.True(File.Exists(Path.Combine(_root, "BOB", "NEW.SYMB")));
        }

        /// <summary>
        /// A file server over the pack, with its own rights check as the server builds it: on exactly
        /// when the pack's security is on. Every user is known with password word 0; ADMIN is an
        /// administrator; CAROL is BOB's friend.
        /// </summary>
        private XmsgServerHost Host(bool security)
        {
            StorageFolderSettings rights = new StorageFolderSettings
            {
                HomeFolderPattern = Path.GetFullPath(_root).Replace('\\', '/').Trim('/') + "/" + StorageFolderSettings.UserToken,
            };
            RightsCheckingFileSystemBackend backend = new RightsCheckingFileSystemBackend(new LocalFileSystemBackend(true), rights, new Friends());
            FaUserFolders folders = new FaUserFolders(backend, _root, _root);
            folders.PackRights = rights;

            FaPackSet packs = new FaPackSet(name => true);
            packs.PasswordWordOf = name => (ushort)0;
            packs.CallerOf = name => string.Equals(name, "ADMIN", StringComparison.OrdinalIgnoreCase)
                ? new UserSecurityContext("ADMIN", "ADMIN", null, true)
                : null;
            packs.Add(new FaPack("PACK-ONE", folders, false, security));

            FaServer server = new FaServer(packs);
            server.Log += line => _output.WriteLine(line);
            XmsgServerHost host = new XmsgServerHost(FaTestClient.ServerNode);
            host.Register(server);
            return host;
        }

        /// <summary>
        /// Logs in as <paramref name="user"/> with password word 0, opens <paramref name="name"/> for
        /// reading or writing, closes it, and gives the hex of the open's reply.
        /// </summary>
        /// <remarks>
        /// The name goes BARE, as a SINTRAN client sends it for a file that is already there. A quoted
        /// name asks for a new file; see <see cref="Create"/>.
        /// </remarks>
        private static string Open(XmsgServerHost host, string user, string name, bool forWrite)
        {
            return OpenAs(host, user, forWrite ? FaWriteRequests.OpenFile(name, 'W') : FaReadRequests.OpenFile(name));
        }

        /// <summary>
        /// Logs in as <paramref name="user"/> and opens <paramref name="name"/> for writing with the name
        /// in quotes, which is how a SINTRAN client asks for a new file; gives the hex of the open's reply.
        /// </summary>
        private static string Create(XmsgServerHost host, string user, string name)
        {
            return OpenAs(host, user, FaWriteRequests.OpenFile("\"" + name + "\"", 'W'));
        }

        /// <summary>
        /// Logs in as <paramref name="user"/> with password word 0, sends the open request, closes the
        /// file, and gives the hex of the open's reply.
        /// </summary>
        private static string OpenAs(XmsgServerHost host, string user, byte[] request)
        {
            host.Route(FaTestClient.BuildConnectLetter());
            IReadOnlyList<XmsgFrame> reserve = host.Route(FaTestClient.BuildSessionFrame(
                FaTestClient.BuildRequestEnvelope(FaOperation.ReserveFileEntry, 0, FaWriteRequests.ReserveFileEntry("BAK04", "SYSTEM", user, 0)),
                FaTestClient.ReserveFlags1));
            Assert.DoesNotContain(Refused, Hex(reserve));

            IReadOnlyList<XmsgFrame> open = host.Route(FaTestClient.BuildSessionFrame(
                FaTestClient.BuildRequestEnvelope(FaOperation.OpenFile, 1, request), 0x0002));

            // Close it again, so the folder can be removed when the test ends. A close carries only the
            // end of the list.
            byte[] fields = new byte[3];
            QformWriter writer = new QformWriter(fields);
            writer.WriteEndOfList();
            writer.EnsureComplete("Close request");
            host.Route(FaTestClient.BuildSessionFrame(
                FaTestClient.BuildRequestEnvelope(FaOperation.CloseFile, 2, fields), 0x0003));
            return Hex(open);
        }

        private static string Hex(IReadOnlyList<XmsgFrame> frames)
        {
            System.Text.StringBuilder all = new System.Text.StringBuilder();
            for (int i = 0; i < frames.Count; i++)
            {
                all.Append(Convert.ToHexString(frames[i].ToArray()));
            }

            return all.ToString();
        }

        /// <summary>
        /// CAROL is BOB's friend with every letter; nobody else is anybody's friend.
        /// </summary>
        private sealed class Friends : IFileFriendDirectory
        {
            public FileRightBits FriendMask(string ownerName, string callerName)
            {
                return string.Equals(ownerName, "BOB", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(callerName, "CAROL", StringComparison.OrdinalIgnoreCase)
                    ? FileRightBits.All
                    : FileRightBits.None;
            }
        }
    }
}
