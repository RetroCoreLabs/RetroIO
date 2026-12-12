//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;

using RetroIO.Protocols.Xmsg;
using RetroIO.Protocols.Xmsg.Fa;
using RetroIO.Protocols.Xmsg.Ndfs;
using RetroIO.Protocols.Xmsg.Node.Services;
using RetroIO.Protocols.Xmsg.Qform;
using RetroIO.Protocols.Xmsg.Servers.Fa;

using Xunit;
using Xunit.Abstractions;

namespace RetroIO.Protocols.Xmsg.Node.Tests
{
    /// <summary>
    /// The file server serves one folder per SINTRAN user, takes the user from the reserve, and
    /// never shows a <c>.xat</c> metadata file (Ronny, 2026-11-22).
    /// </summary>
    public sealed class FaPerUserFolderTests : IDisposable
    {
        /// <summary>
        /// The FA body of the reserve D102 sent for <c>LIST-FILES d19999(ronny).</c>, from the hub
        /// capture of 2026-11-22, byte for byte from the message type to the end-of-list selector.
        /// The asker is <c>BAK02  SYSTEM</c> and the user slot holds <c>RONNY''</c>.
        /// </summary>
        private const string CapturedRonnyReserve =
            "07F000C280000001"
            + "920002920001F20001A207D0F200028C06920001920001F20003BD42414B3032202053595354454D"
            + "F200048C38B010524F4E4E592727000000000000000000E180"
            + "B01000000000000000000000000000000000B01000000000000000000000000000000000F200FF";

        private readonly ITestOutputHelper _output;
        private readonly string _root;

        /// <summary>
        /// Makes a root with two users, SYSTEM and RONNY, each with one file.
        /// </summary>
        /// <param name="output">
        /// xUnit output sink.
        /// </param>
        public FaPerUserFolderTests(ITestOutputHelper output)
        {
            _output = output;
            _root = Path.Combine(Path.GetTempPath(), "fa-per-user-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(_root, "SYSTEM"));
            Directory.CreateDirectory(Path.Combine(_root, "Ronny"));
            File.WriteAllText(Path.Combine(_root, "SYSTEM", "SYSFILE.SYMB"), "system");
            File.WriteAllText(Path.Combine(_root, "Ronny", "LETTER.SYMB"), "dear ronny");
        }

        /// <summary>
        /// Removes the root.
        /// </summary>
        public void Dispose()
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, true);
            }
        }

        [Fact]
        public void TheCapturedReserveNamesRonny_TheNameEndsAtTheFirstApostrophe()
        {
            byte[] body = Convert.FromHexString(CapturedRonnyReserve);

            Assert.True(FaWriteRequests.TryReadReserveUser(
                new ReadOnlySpan<byte>(body, FaExchangeCodec.QformOffset, body.Length - FaExchangeCodec.QformOffset),
                out string user, out ushort password));

            Assert.Equal("RONNY", user);
            Assert.Equal(0, password);
        }

        [Fact]
        public void TheBuiltReserveReadsBack_WithItsPasswordWord()
        {
            byte[] fields = FaWriteRequests.ReserveFileEntry("BAK04", "SYSTEM", "SECRET", 0x6D2A);
            byte[] body = FaTestClient.BuildRequestEnvelope(FaOperation.ReserveFileEntry, 1, fields);

            Assert.True(FaWriteRequests.TryReadReserveUser(
                new ReadOnlySpan<byte>(body, FaExchangeCodec.QformOffset, body.Length - FaExchangeCodec.QformOffset),
                out string user, out ushort password));

            Assert.Equal("SECRET", user);
            Assert.Equal(0x6D2A, password);
        }

        [Fact]
        public void AUserIsAFolder_MatchedWithoutRegardToCase()
        {
            FaUserFolders folders = new FaUserFolders(_root);

            IFaFileStore? ronny = folders.ForUser("RONNY");
            Assert.NotNull(ronny);
            Assert.Single(ronny!.ListFiles());
            Assert.Equal("LETTER", ronny.ListFiles()[0].Name.Name);

            Assert.Same(ronny, folders.ForUser("ronny"));
            Assert.Null(folders.ForUser("NOUSR"));

            IReadOnlyList<string> users = folders.ListUsers();
            Assert.Equal(2, users.Count);
        }

        [Theory]
        [InlineData("..")]
        [InlineData("A/B")]
        [InlineData("A\\B")]
        [InlineData("")]
        [InlineData("SIXTEEN-LETTERSX")]
        public void ANameThatCannotBeAUser_IsRefusedNotCleaned(string name)
        {
            Directory.CreateDirectory(Path.Combine(_root, "A"));
            FaUserFolders folders = new FaUserFolders(_root);

            Assert.False(FaUserFolders.IsValidUserName(name));
            Assert.Null(folders.ForUser(name));
        }

        [Fact]
        public void AMetadataFile_IsNeverListedNorOpened()
        {
            File.WriteAllText(Path.Combine(_root, "Ronny", "LETTER.SYMB.xat"), "{}");
            File.WriteAllText(Path.Combine(_root, "Ronny", "OLD.xat.bad"), "x");
            FaUserFolders folders = new FaUserFolders(_root);
            IFaFileStore ronny = folders.ForUser("RONNY")!;

            Assert.Single(ronny.ListFiles());
            Assert.NotEqual(FaStoreStatus.Ok, ronny.Open("OLD:XAT", false, out _));
        }

        [Fact]
        public void TheListingWalksTheReservedUsersFolder_AndAnswersThatUser()
        {
            XmsgServerHost host = BuildHost();
            host.Route(FaTestClient.BuildConnectLetter());
            host.Route(FaTestClient.BuildReserve("RONNY"));

            IReadOnlyList<XmsgFrame> walk = host.Route(FaTestClient.BuildSessionFrame(
                FaTestClient.BuildListingRequest(1, FaListFilesCodec.FirstEntryCursor), 0x0002));
            string all = Hex(walk);
            Assert.Contains(Convert.ToHexString(System.Text.Encoding.ASCII.GetBytes("LETTER")), all);
            Assert.DoesNotContain(Convert.ToHexString(System.Text.Encoding.ASCII.GetBytes("SYSFILE")), all);

            IReadOnlyList<XmsgFrame> userEntry = host.Route(FaTestClient.BuildSessionFrame(
                FaTestClient.BuildFunctionRequest(2, FaSpecialFunction.UserEntry), 0x0004));
            Assert.Contains(Convert.ToHexString(System.Text.Encoding.ASCII.GetBytes("RONNY'")), Hex(userEntry));
        }

        [Fact]
        public void AnUnknownUser_IsRefusedWithError39_OnTheOpen()
        {
            XmsgServerHost host = BuildHost();
            host.Route(FaTestClient.BuildConnectLetter());
            host.Route(FaTestClient.BuildReserve("NOUSR"));

            IReadOnlyList<XmsgFrame> open = host.Route(FaTestClient.BuildSessionFrame(
                FaTestClient.BuildRequestEnvelope(FaOperation.OpenFile, 1, FaReadRequests.OpenFile("LETTER:SYMB")), 0x0002));

            // F2 0001 A2 0027: selector 1 carrying SINTRAN error 39, as D100 answered (NOUSR)A:T.
            Assert.Contains("F20001A20027", Hex(open));
        }

        [Fact]
        public void AFileNameNamingAnotherUser_UsesThatUsersFolder()
        {
            XmsgServerHost host = BuildHost();
            host.Route(FaTestClient.BuildConnectLetter());
            host.Route(FaTestClient.BuildReserve("SYSTEM"));

            IReadOnlyList<XmsgFrame> other = host.Route(FaTestClient.BuildSessionFrame(
                FaTestClient.BuildRequestEnvelope(FaOperation.OpenFile, 1, FaReadRequests.OpenFile("(RONNY)LETTER:SYMB")), 0x0002));
            Assert.DoesNotContain("F20001A2", Hex(other));

            IReadOnlyList<XmsgFrame> missing = host.Route(FaTestClient.BuildSessionFrame(
                FaTestClient.BuildRequestEnvelope(FaOperation.OpenFile, 2, FaReadRequests.OpenFile("(NOUSR)A:T")), 0x0004));
            Assert.Contains("F20001A20027", Hex(missing));
        }

        [Fact]
        public void AFileNameNamingAPack_UsesThatPack_AndAnUnknownPackIsRefusedWithError39()
        {
            XmsgServerHost host = BuildHost();
            host.Route(FaTestClient.BuildConnectLetter());
            host.Route(FaTestClient.BuildReserve("SYSTEM"));

            IReadOnlyList<XmsgFrame> known = host.Route(FaTestClient.BuildSessionFrame(
                FaTestClient.BuildRequestEnvelope(FaOperation.OpenFile, 1, FaReadRequests.OpenFile("(PACK-ONE:RONNY)LETTER:SYMB")), 0x0002));
            Assert.DoesNotContain("F20001A2", Hex(known));

            IReadOnlyList<XmsgFrame> unknown = host.Route(FaTestClient.BuildSessionFrame(
                FaTestClient.BuildRequestEnvelope(FaOperation.OpenFile, 2, FaReadRequests.OpenFile("(PACK-TWO:RONNY)LETTER:SYMB")), 0x0004));
            Assert.Contains("F20001A20027", Hex(unknown));
        }

        [Fact]
        public void TheSameFileNameOnTwoPacks_LandsInTwoPlaces_AndTheUserIsTheSameUserOnBoth()
        {
            string second = Path.Combine(_root, "second-pack");
            Directory.CreateDirectory(Path.Combine(second, "RONNY"));
            File.WriteAllText(Path.Combine(second, "RONNY", "LETTER.SYMB"), "the other letter");
            string first = Path.Combine(_root, "first-pack");
            Directory.CreateDirectory(Path.Combine(first, "RONNY"));
            File.WriteAllText(Path.Combine(first, "RONNY", "LETTER.SYMB"), "first");

            FaPackSet packs = new FaPackSet();
            packs.Add(new FaPack("PACK-ONE", new FaUserFolders(first), false, false));
            packs.Add(new FaPack("pack-two", new FaUserFolders(second), false, false));

            IFaFileStore? one = packs.ForUser("PACK-ONE", "RONNY", out FaPack? onePack);
            IFaFileStore? two = packs.ForUser("PACK-TWO", "ronny", out FaPack? twoPack);
            IFaFileStore? byDefault = packs.ForUser(null, "RONNY", out FaPack? defaultPack);
            Assert.NotNull(one);
            Assert.NotNull(two);
            Assert.Equal("PACK-TWO", twoPack!.Name);
            Assert.Equal("PACK-ONE", defaultPack!.Name);
            Assert.Same(one, byDefault);
            Assert.NotEqual(one!.Location, two!.Location);
            Assert.Null(packs.ForUser("PACK-THREE", "RONNY", out FaPack? none));
            Assert.Null(none);

            // Over the wire: the same name reads from the pack it names.
            XmsgServerHost host = BuildHost(packs);
            host.Route(FaTestClient.BuildConnectLetter());
            host.Route(FaTestClient.BuildReserve("SYSTEM"));
            IReadOnlyList<XmsgFrame> openTwo = host.Route(FaTestClient.BuildSessionFrame(
                FaTestClient.BuildRequestEnvelope(FaOperation.OpenFile, 1, FaReadRequests.OpenFile("(PACK-TWO:RONNY)LETTER:SYMB")), 0x0002));
            Assert.DoesNotContain("F20001A2", Hex(openTwo));
            IReadOnlyList<XmsgFrame> openThree = host.Route(FaTestClient.BuildSessionFrame(
                FaTestClient.BuildRequestEnvelope(FaOperation.OpenFile, 2, FaReadRequests.OpenFile("(PACK-THREE:RONNY)LETTER:SYMB")), 0x0004));
            Assert.Contains("F20001A20027", Hex(openThree));
        }

        [Fact]
        public void AListing_ReportsTheRealNameOfThePackTheUserIsOn()
        {
            FaPackSet packs = new FaPackSet();
            packs.Add(new FaPack("PACK-ONE", new FaUserFolders(_root), false, false));
            packs.Add(new FaPack("P2", new FaUserFolders(_root), false, false));

            XmsgServerHost host = BuildHost(packs);
            host.Route(FaTestClient.BuildConnectLetter());
            // The test client fits at most eight letters in the reserve, so the pack has a short name.
            host.Route(FaTestClient.BuildReserve("P2:RONNY"));
            IReadOnlyList<XmsgFrame> directory = host.Route(FaTestClient.BuildSessionFrame(
                FaTestClient.BuildFunctionRequest(1, FaSpecialFunction.DirectoryEntry), 0x0002));

            Assert.Contains(Convert.ToHexString(System.Text.Encoding.ASCII.GetBytes("P2")), Hex(directory));
            Assert.DoesNotContain(Convert.ToHexString(System.Text.Encoding.ASCII.GetBytes("PACK-ONE")), Hex(directory));
        }

        [Fact]
        public void AReadOnlyPack_RefusesAWrite_AndNothingChangesOnDisk()
        {
            FaPackSet packs = new FaPackSet();
            packs.Add(new FaPack("PACK-ONE", new FaUserFolders(_root), true, false));
            IFaFileStore store = packs.ForUser(null, "RONNY", out _)!;

            Assert.NotEqual(FaStoreStatus.Ok, store.Create("NEW:SYMB", out _));
            Assert.NotEqual(FaStoreStatus.Ok, store.Delete("LETTER:SYMB"));
            Assert.NotEqual(FaStoreStatus.Ok, store.Open("LETTER:SYMB", true, out _));
            Assert.Equal(FaStoreStatus.Ok, store.Open("LETTER:SYMB", false, out ushort handle));
            store.Close(handle);

            Assert.False(File.Exists(Path.Combine(_root, "Ronny", "NEW.SYMB")));
            Assert.Equal("dear ronny", File.ReadAllText(Path.Combine(_root, "Ronny", "LETTER.SYMB")));
        }

        /// <summary>
        /// A create on a read-only pack is refused on the open with SINTRAN error 97, TRANSFER ERROR, the number D100's
        /// <c>*FA-SERVER</c> sent for a create on a write-protected pack.
        /// </summary>
        /// <remarks>
        /// MEASURED 2026-12-12 on a private D100 copy: the open of <c>"(RO-PACK:SYSTEM)RW211933:TXT"</c> for write was
        /// answered <c>07F0 0002 8100 9081 9200 0592 0002 F200 01A2 0061 F200 FF</c>, selector 1 carrying 0x61.
        /// </remarks>
        [Fact]
        public void AReadOnlyPack_RefusesACreate_WithError97_AsD100DoesForAWriteProtectedPack()
        {
            FaPackSet packs = new FaPackSet();
            packs.Add(new FaPack("PACK-ONE", new FaUserFolders(_root), true, false));
            XmsgServerHost host = BuildHost(packs);
            host.Route(FaTestClient.BuildConnectLetter());
            host.Route(FaTestClient.BuildReserve("SYSTEM"));

            IReadOnlyList<XmsgFrame> open = host.Route(FaTestClient.BuildSessionFrame(
                FaTestClient.BuildRequestEnvelope(FaOperation.OpenFile, 1, FaWriteRequests.OpenFile("\"(PACK-ONE:RONNY)NEW:SYMB\"", 'W')), 0x0002));

            Assert.Contains("F20001A20061", Hex(open));
            Assert.False(File.Exists(Path.Combine(_root, "Ronny", "NEW.SYMB")));
        }

        [Fact]
        public void SecurityOn_LetsInOnlyUsersTheUserStoreKnows_SecurityOffLetsEveryoneIn()
        {
            FaPackSet packs = new FaPackSet(name => name.Equals("RONNY", StringComparison.OrdinalIgnoreCase));
            packs.Add(new FaPack("OPEN", new FaUserFolders(_root), false, false));
            packs.Add(new FaPack("SECURE", new FaUserFolders(_root), false, true));

            Assert.NotNull(packs.ForUser("SECURE", "ronny", out _));
            Assert.Null(packs.ForUser("SECURE", "SYSTEM", out _));
            Assert.NotNull(packs.ForUser("OPEN", "SYSTEM", out _));
        }

        /// <summary>
        /// A reserve for RONNY with the given password word, as a COSMOS client sends it after folding
        /// the typed password.
        /// </summary>
        private static XmsgFrame ReserveWithWord(string user, ushort word)
        {
            return FaTestClient.BuildSessionFrame(
                FaTestClient.BuildRequestEnvelope(FaOperation.ReserveFileEntry, 0, FaWriteRequests.ReserveFileEntry("BAK04", "SYSTEM", user, word)),
                FaTestClient.ReserveFlags1);
        }

        /// <summary>
        /// A secure pack whose user store knows RONNY with the word for "secret" (0x6D2A) and BOB with
        /// no stored word, and an open pack beside it.
        /// </summary>
        private XmsgServerHost SecureHost()
        {
            FaPackSet packs = new FaPackSet(name => name.Equals("RONNY", StringComparison.OrdinalIgnoreCase) || name.Equals("BOB", StringComparison.OrdinalIgnoreCase));
            packs.PasswordWordOf = name => name.Equals("RONNY", StringComparison.OrdinalIgnoreCase) ? (ushort)0x6D2A : null;
            packs.Add(new FaPack("SECURE", new FaUserFolders(_root), false, true));
            packs.Add(new FaPack("OPEN", new FaUserFolders(_root), false, false));
            return BuildHost(packs);
        }

        [Fact]
        public void ASecurePack_TakesTheStoredPasswordWord()
        {
            XmsgServerHost host = SecureHost();
            host.Route(FaTestClient.BuildConnectLetter());
            IReadOnlyList<XmsgFrame> reserve = host.Route(ReserveWithWord("RONNY", 0x6D2A));
            Assert.DoesNotContain("F20001A2", Hex(reserve));

            IReadOnlyList<XmsgFrame> walk = host.Route(FaTestClient.BuildSessionFrame(
                FaTestClient.BuildListingRequest(1, FaListFilesCodec.FirstEntryCursor), 0x0002));
            Assert.Contains(Convert.ToHexString(System.Text.Encoding.ASCII.GetBytes("LETTER")), Hex(walk));
        }

        /// <summary>
        /// Ronny, 2026-12-08: a secured pack also needs the file server right; an open pack does not.
        /// </summary>
        [Fact]
        public void ASecurePack_RefusesTheRightPassword_WithoutTheFileServerRight_ButAnOpenPackLetsIn()
        {
            FaPackSet packs = new FaPackSet(name => true);
            packs.PasswordWordOf = name => (ushort)0x6D2A;
            packs.MayUseFileServer = name => false;
            FaPack secure = new FaPack("SECURE", new FaUserFolders(_root), false, true);
            FaPack open = new FaPack("OPEN", new FaUserFolders(_root), false, false);

            Assert.False(packs.PasswordAccepted(secure, "RONNY", 0x6D2A), "No right");
            Assert.True(packs.PasswordAccepted(open, "RONNY", 0));
            packs.MayUseFileServer = name => true;
            Assert.True(packs.PasswordAccepted(secure, "RONNY", 0x6D2A), "Right granted");
        }

        [Fact]
        public void ASecurePack_RefusesAWrongPasswordWord_WithError48_AndTheConversationGetsNoFiles()
        {
            XmsgServerHost host = SecureHost();
            host.Route(FaTestClient.BuildConnectLetter());

            // 0x382A is the word for ORANGE, the wrong password in the measured capture.
            IReadOnlyList<XmsgFrame> reserve = host.Route(ReserveWithWord("RONNY", 0x382A));

            // F2 0001 A2 0030: selector 1 carrying SINTRAN error 48, WRONG PASSWORD, as D100 answered.
            Assert.Contains("F20001A20030", Hex(reserve));

            IReadOnlyList<XmsgFrame> open = host.Route(FaTestClient.BuildSessionFrame(
                FaTestClient.BuildRequestEnvelope(FaOperation.OpenFile, 1, FaReadRequests.OpenFile("LETTER:SYMB")), 0x0002));
            Assert.Contains("F20001A2", Hex(open));
        }

        [Fact]
        public void ASecurePack_RefusesAUserWithNoStoredWord_EvenWithNoPasswordSent()
        {
            XmsgServerHost host = SecureHost();
            host.Route(FaTestClient.BuildConnectLetter());
            IReadOnlyList<XmsgFrame> reserve = host.Route(ReserveWithWord("BOB", 0));
            Assert.Contains("F20001A20030", Hex(reserve));
        }

        /// <summary>
        /// Opens <paramref name="name"/> on a conversation reserved as <paramref name="user"/> with
        /// <paramref name="word"/>, and gives the hex of the open's reply.
        /// </summary>
        private static string OpenAs(XmsgServerHost host, string user, ushort word, string name)
        {
            host.Route(FaTestClient.BuildConnectLetter());
            IReadOnlyList<XmsgFrame> reserve = host.Route(ReserveWithWord(user, word));
            Assert.DoesNotContain("F20001A2", Hex(reserve));
            IReadOnlyList<XmsgFrame> open = host.Route(FaTestClient.BuildSessionFrame(
                FaTestClient.BuildRequestEnvelope(FaOperation.OpenFile, 1, FaReadRequests.OpenFile(name)), 0x0002));

            // Close it again, so the folder can be removed when the test ends. A close carries no
            // parameters, only the end of the list.
            byte[] fields = new byte[3];
            QformWriter writer = new QformWriter(fields);
            writer.WriteEndOfList();
            writer.EnsureComplete("Close request");
            host.Route(FaTestClient.BuildSessionFrame(
                FaTestClient.BuildRequestEnvelope(FaOperation.CloseFile, 2, fields), 0x0003));
            return Hex(open);
        }

        [Fact]
        public void AFileNameNamingASecurePack_IsRefusedWithError48_WhenTheLoginWasOnAnOpenPack()
        {
            // Logged in on the open pack with no password, then a name reaching RONNY on the secure pack.
            string open = OpenAs(SecureHost(), "OPEN:SYSTEM", 0, "(SECURE:RONNY)LETTER:SYMB");
            Assert.Contains("F20001A20030", open);
        }

        [Fact]
        public void AFileNameNamingASecurePack_IsRefused_WhenTheWordSentWithThatUserIsWrong()
        {
            // An open pack takes the wrong word at the reserve; the secure pack must not.
            string open = OpenAs(SecureHost(), "OPEN:RONNY", 0x382A, "(SECURE:RONNY)LETTER:SYMB");
            Assert.Contains("F20001A20030", open);
        }

        [Fact]
        public void AFileNameNamingASecurePack_Opens_WhenThatUsersPasswordWasProved()
        {
            string open = OpenAs(SecureHost(), "OPEN:RONNY", 0x6D2A, "(SECURE:RONNY)LETTER:SYMB");
            Assert.DoesNotContain("F20001A2", open);
        }

        [Fact]
        public void AFileNameNamingAnotherUserOnAnOpenPack_StillOpens()
        {
            string open = OpenAs(SecureHost(), "OPEN:SYSTEM", 0, "(OPEN:RONNY)LETTER:SYMB");
            Assert.DoesNotContain("F20001A2", open);
        }

        [Fact]
        public void AnOpenPack_DoesNotCheckThePasswordWord()
        {
            FaPackSet packs = new FaPackSet();
            packs.PasswordWordOf = name => (ushort)0x6D2A;
            packs.Add(new FaPack("OPEN", new FaUserFolders(_root), false, false));
            XmsgServerHost host = BuildHost(packs);
            host.Route(FaTestClient.BuildConnectLetter());
            IReadOnlyList<XmsgFrame> reserve = host.Route(ReserveWithWord("RONNY", 0x382A));
            Assert.DoesNotContain("F20001A2", Hex(reserve));
        }

        [Fact]
        public void TwoPacksWithOneName_AreRefused()
        {
            FaPackSet packs = new FaPackSet();
            packs.Add(new FaPack("PACK-ONE", new FaUserFolders(_root), false, false));
            Assert.Throws<InvalidOperationException>(() => packs.Add(new FaPack("pack-one", new FaUserFolders(_root), false, false)));
        }

        /// <summary>
        /// The FA body D102 sent for its second listing on one conversation, frame 90 of
        /// <c>DOC/captures/2026-11-22-fa-two-listings-change-user-d102.pcap</c>: operation 4 naming
        /// <c>SYSTEM</c>.
        /// </summary>
        private const string CapturedChangeToSystem =
            "07F000828500D77E"
            + "920004920006F200018C38B01053595354454D27000000000000000000E180"
            + "B01000000000000000000000000000000000B01000000000000000000000000000000000F200FF";

        [Fact]
        public void TheCapturedChangeOfUser_MovesTheConversation_SoTheSecondListingShowsTheNewUser()
        {
            XmsgServerHost host = BuildHost();
            host.Route(FaTestClient.BuildConnectLetter());
            host.Route(FaTestClient.BuildReserve("RONNY"));

            IReadOnlyList<XmsgFrame> change = host.Route(FaTestClient.BuildSessionFrame(
                Convert.FromHexString(CapturedChangeToSystem), 0x0002));
            Assert.DoesNotContain("F20001A2", Hex(change));

            IReadOnlyList<XmsgFrame> walk = host.Route(FaTestClient.BuildSessionFrame(
                FaTestClient.BuildListingRequest(7, FaListFilesCodec.FirstEntryCursor), 0x0004));
            string all = Hex(walk);
            Assert.Contains(Convert.ToHexString(System.Text.Encoding.ASCII.GetBytes("SYSFILE")), all);
            Assert.DoesNotContain(Convert.ToHexString(System.Text.Encoding.ASCII.GetBytes("LETTER")), all);
        }

        private XmsgServerHost BuildHost()
        {
            return BuildHost(FaPackSet.Single(new FaUserFolders(_root)));
        }

        private XmsgServerHost BuildHost(FaPackSet packs)
        {
            FaServer server = new FaServer(packs);
            server.Log += line => _output.WriteLine(line);
            XmsgServerHost host = new XmsgServerHost(FaTestClient.ServerNode);
            host.Register(server);
            return host;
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
    }
}
