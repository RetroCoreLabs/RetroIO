//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.IO;
using System.Net;
using System.Text;
using NUnit.Framework;
using RetroIO.Protocols.Econet.FileServer.Configuration;
using RetroIO.Protocols.Econet.FileServer.Handlers;
using RetroIO.Protocols.Econet.FileServer.Users;
using RetroIO.Protocols.Econet.Protocol.Aun;
using RetroIO.Protocols.Econet.Protocol.FileServer;
using RetroIO.Protocols.Econet.Server;
using RetroIO.Storage.Core;

namespace RetroIO.Tests.Econet;

/// <summary>
/// What Acorn's Level 3 file server charges to a user's space besides a plain save: files open for
/// update, new folders, copies, deletes by another user, and a full disc.
/// </summary>
/// <remarks>
/// Level 3 1.33 source: FICRFL (Uade18) and FIFLSZ (Uade02) for a file made by an open; RDEXSZ
/// (Rman04), RDSTAR (Rman02) and RDSFSZ (Rman01) for its growth and its close; MPCHSZ (Uade10A) for
/// every size change; MAKDIR and FORMAT (Uade0E) and CDIR (Uade17A) for folders; DELB (Uade0EA) for a
/// delete; MPCRSP (Uade10) and SAVE (Uade16) for a full disc.
/// </remarks>
[TestFixture]
[Category("Unit")]
public sealed class Level3SpaceChargingTests
{
    private const string UserDirectory = "/econet-root/0RetroFS/USER";
    private const byte RandomAccessPort = 0x77;
    private EconetFsTestHarness _harness = null!;
    private string? _streamPath;

    [SetUp]
    public void SetUp()
    {
        _harness = new EconetFsTestHarness();
    }

    [TearDown]
    public void TearDown()
    {
        // NUnit keeps one fixture object for all its tests, so the path is cleared before the delete:
        // a later test must not try again for this one.
        string? path = _streamPath;
        _streamPath = null;
        if (path != null && File.Exists(path))
            File.Delete(path);
    }

    private static byte[] NameAndSpace(string name, uint space)
    {
        byte[] p = new byte[4 + name.Length + 1];
        p[0] = (byte)space;
        p[1] = (byte)(space >> 8);
        p[2] = (byte)(space >> 16);
        p[3] = (byte)(space >> 24);
        Encoding.ASCII.GetBytes(name, 0, name.Length, p, 4);
        p[p.Length - 1] = 0x0D;
        return p;
    }

    private uint ReadSpace(string name)
    {
        EconetMessage reply = _harness.Send(FileServerOpcodes.UserFreeSpace, Encoding.ASCII.GetBytes(name + "\r"));
        Assert.That(reply.Payload[1], Is.EqualTo(0), "read free space");
        return (uint)(reply.Payload[2] | (reply.Payload[3] << 8) | (reply.Payload[4] << 16) | (reply.Payload[5] << 24));
    }

    private void UserWithSpace(uint space)
    {
        _harness.LoginAsSyst();
        Assert.That(_harness.Send(FileServerOpcodes.SetUserFreeSpace, NameAndSpace("USER", space)).Payload[1], Is.EqualTo(0), "function 31 as SYST");
        _harness.HandleOsCli("BYE\r");
        _harness.LoginAsUser();
    }

    private EconetMessage Open(string name, bool mustExist)
    {
        byte[] p = new byte[2 + name.Length + 1];
        p[0] = mustExist ? (byte)1 : (byte)0;
        p[1] = 0;
        Encoding.ASCII.GetBytes(name, 0, name.Length, p, 2);
        p[p.Length - 1] = 0x0D;
        return _harness.Send(FileServerOpcodes.Open, p);
    }

    private byte OpenForUpdate(string name, bool mustExist)
    {
        EconetMessage reply = Open(name, mustExist);
        Assert.That(reply.Payload[1], Is.EqualTo(0), "open for update");
        return reply.Payload[2];
    }

    private EconetMessage PutByte(byte handle, byte value) =>
        _harness.HandleLoggedIn(FileServerOpcodes.PutByte, [], urd: handle, cwd: value);

    // Function 13 as Level 3 CPSTAR reads it: the handle, 0 for the pointer, then the 3-byte value.
    private EconetMessage SetPointer(byte handle, int pointer) =>
        _harness.Send(FileServerOpcodes.SetRandomAccessInfo, [handle, 0, (byte)pointer, (byte)(pointer >> 8), (byte)(pointer >> 16), 0]);

    private EconetMessage Close(byte handle) => _harness.Send(FileServerOpcodes.Close, [handle]);

    private EconetMessage Save(string name, int length)
    {
        byte[] text = Encoding.ASCII.GetBytes(name + "\r");
        byte[] payload = new byte[FileServerBulkPacketLayout.SaveFilenameOffset + text.Length];
        payload[0] = 0x80;
        payload[1] = FileServerOpcodes.Save;
        payload[2] = 0x40;
        payload[13] = (byte)length;
        payload[14] = (byte)(length >> 8);
        payload[15] = (byte)(length >> 16);
        text.CopyTo(payload, FileServerBulkPacketLayout.SaveFilenameOffset);
        return _harness.Handler.Handle(EconetFsTestHarness.CreateMessage(payload))!;
    }

    private EconetMessage? Data(byte port, byte[] bytes)
    {
        EconetMessage data = new EconetMessage
        {
            PacketType = AunPacketType.Unicast,
            EconetPort = port,
            Control = 0x80,
            Sequence = 2,
            Payload = bytes,
            ClientAddress = IPAddress.Loopback,
            ClientPort = 50000,
            ClientNet = 1,
            ClientStation = 1,
        };
        return new BulkTransferHandler(_harness.Context).HandleData(data);
    }

    private EconetMessage PutBytes(byte handle, int count, int offset) =>
        _harness.HandleLoggedIn(
            FileServerOpcodes.PutBytes,
            [handle, 0, (byte)count, (byte)(count >> 8), (byte)(count >> 16), (byte)offset, (byte)(offset >> 8), (byte)(offset >> 16)],
            urd: RandomAccessPort);

    [Test]
    public void AByteWrittenAtTheEnd_TakesTheGrownSize_AndCloseKeepsOnlyTheLength()
    {
        // RDEXSZ: end 101 rounded up to 256, plus 1024, is 1280, so 1180 more than the 100 held.
        UserWithSpace(10000);
        _harness.FileSystem.AddFile(UserDirectory + "/F", new byte[100]);
        byte handle = OpenForUpdate("F", mustExist: true);
        Assert.That(SetPointer(handle, 100).Payload[1], Is.EqualTo(0));

        Assert.That(PutByte(handle, 0x41).Payload[1], Is.EqualTo(0));
        Assert.That(ReadSpace("USER"), Is.EqualTo(10000u - 1180u), "the grown size is taken while the file is open");

        Assert.That(Close(handle).Payload[1], Is.EqualTo(0));
        Assert.That(ReadSpace("USER"), Is.EqualTo(10000u - 1u), "RDSFSZ: the close keeps the one byte written");
    }

    [Test]
    public void AByteAtTheEnd_ThatDoesNotFit_Is5C_AndNothingIsWritten()
    {
        UserWithSpace(500);
        _harness.FileSystem.AddFile(UserDirectory + "/F", new byte[100]);
        byte handle = OpenForUpdate("F", mustExist: true);
        Assert.That(SetPointer(handle, 100).Payload[1], Is.EqualTo(0));

        EconetMessage reply = PutByte(handle, 0x41);

        Assert.That(reply.Payload[1], Is.EqualTo(0x5C));
        Assert.That(ReadSpace("USER"), Is.EqualTo(500u));
        Close(handle);
        Assert.That(ReadSpace("USER"), Is.EqualTo(500u), "nothing written, nothing taken");
    }

    [Test]
    public void AFileMadeByAnOpen_Takes1024_UntilItIsClosed()
    {
        // FICRFL: MAPMAN.CREATESPACE of FIFLSZ, 0x400 bytes.
        UserWithSpace(5000);

        byte handle = OpenForUpdate("NEW", mustExist: false);
        Assert.That(ReadSpace("USER"), Is.EqualTo(5000u - 1024u));

        Close(handle);
        Assert.That(ReadSpace("USER"), Is.EqualTo(5000u), "closed empty, so it holds nothing");
    }

    [Test]
    public void AFileMadeByAnOpen_WhenLessThan1024IsLeft_Is5C()
    {
        UserWithSpace(1000);

        Assert.That(Open("NEW", mustExist: false).Payload[1], Is.EqualTo(0x5C));
        Assert.That(ReadSpace("USER"), Is.EqualTo(1000u));
        Assert.That(_harness.FileSystem.FileExists(SystemSecurityContext.Instance, UserDirectory + "/NEW"), Is.False, "no file made");
    }

    [Test]
    public void APointerPastTheEnd_TakesUpToThePointer()
    {
        // RDSTAR: a file open for update is resized to exactly the new pointer.
        UserWithSpace(5000);
        _harness.FileSystem.AddFile(UserDirectory + "/F", new byte[100]);
        byte handle = OpenForUpdate("F", mustExist: true);

        Assert.That(SetPointer(handle, 3000).Payload[1], Is.EqualTo(0));
        Assert.That(ReadSpace("USER"), Is.EqualTo(5000u - 2900u));

        Assert.That(SetPointer(handle, 9000).Payload[1], Is.EqualTo(0x5C), "8900 more does not fit in 2100");
        Assert.That(ReadSpace("USER"), Is.EqualTo(2100u));
    }

    [Test]
    public void ABlockOfPutBytesPastTheEnd_ThatDoesNotFit_Is5C_AsTheFinalReply()
    {
        // The new file holds 1024. 300 bytes at 0 fit inside it; 1000 bytes at 300 end at 1300, which
        // RDEXSZ grows to 1536 + 1024 = 2560, 1536 more than the 1024 held, and only 976 are left.
        UserWithSpace(2000);
        byte handle = OpenForUpdate("NEW", mustExist: false);

        Assert.That(PutBytes(handle, 300, 0).Payload[1], Is.EqualTo(0));
        EconetMessage? first = Data(RandomAccessPort, new byte[300]);
        Assert.That(first, Is.Not.Null);
        Assert.That(first!.Payload[1], Is.EqualTo(0));
        Assert.That(ReadSpace("USER"), Is.EqualTo(2000u - 1024u), "inside the size held, nothing more is taken");

        Assert.That(PutBytes(handle, 1000, 300).Payload[1], Is.EqualTo(0));
        EconetMessage? second = Data(RandomAccessPort, new byte[1000]);
        Assert.That(second, Is.Not.Null);
        Assert.That(second!.Payload[1], Is.EqualTo(0x5C), "PBYTES sends the kept error after the data");
        Assert.That(ReadSpace("USER"), Is.EqualTo(2000u - 1024u));

        Assert.That(Close(handle).Payload[1], Is.EqualTo(0), "the handle is still open after the transfer");
        Assert.That(ReadSpace("USER"), Is.EqualTo(2000u - 300u), "the close keeps the 300 bytes written");
    }

    [Test]
    public void Cdir_Takes512_AndADeleteGivesThemBack()
    {
        // *CDIR asks for 2 blocks; FORMAT keeps 17 + 19 * 26 + 1 = 512 bytes.
        UserWithSpace(1000);

        Assert.That(_harness.HandleOsCli("CDIR D\r").Payload[1], Is.EqualTo(0));
        Assert.That(ReadSpace("USER"), Is.EqualTo(1000u - 512u));

        // A new folder is locked (MAKDIR), so the lock comes off first.
        Assert.That(_harness.HandleOsCli("ACCESS D\r").Payload[1], Is.EqualTo(0));
        Assert.That(_harness.Send(FileServerOpcodes.Delete, Encoding.ASCII.GetBytes("D\r")).Payload[1], Is.EqualTo(0));
        Assert.That(ReadSpace("USER"), Is.EqualTo(1000u));
    }

    [Test]
    public void Cdir_WhenTwoBlocksDoNotFit_Is5C_AndNoFolderIsMade()
    {
        UserWithSpace(511);

        Assert.That(_harness.HandleOsCli("CDIR D\r").Payload[1], Is.EqualTo(0x5C));
        Assert.That(_harness.FileSystem.DirectoryExists(SystemSecurityContext.Instance, UserDirectory + "/D"), Is.False);
        Assert.That(ReadSpace("USER"), Is.EqualTo(511u));
    }

    [Test]
    public void Function27_OfOneBlock_NeedsTheWholeBlock_AndKeeps252()
    {
        // MPCRSP needs all 256 bytes, then FORMAT cuts the folder to 17 + 9 * 26 + 1 = 252.
        UserWithSpace(255);
        Assert.That(_harness.Send(FileServerOpcodes.CreateDir, [1, (byte)'A', 0x0D]).Payload[1], Is.EqualTo(0x5C), "252 would fit, 256 does not");

        _harness.HandleOsCli("BYE\r");
        UserWithSpace(300);
        Assert.That(_harness.Send(FileServerOpcodes.CreateDir, [1, (byte)'A', 0x0D]).Payload[1], Is.EqualTo(0));
        Assert.That(ReadSpace("USER"), Is.EqualTo(300u - 252u));
    }

    [Test]
    public void TheFolderSizes_AreLevel3s()
    {
        Assert.That(FolderSpace.FormattedSize(1), Is.EqualTo(252));
        Assert.That(FolderSpace.FormattedSize(2), Is.EqualTo(512));
        Assert.That(FolderSpace.FormattedSize(26), Is.EqualTo(17 + (255 * 26) + 1));
    }

    [Test]
    public void TheGrownSize_IsRDEXSZs()
    {
        Assert.That(RandomAccessSpace.GrownSize(100, 1), Is.EqualTo(256 + 1024));
        Assert.That(RandomAccessSpace.GrownSize(0, 256), Is.EqualTo(256 + 1024));
        Assert.That(RandomAccessSpace.GrownSize(256, 1), Is.EqualTo(512 + 1024));
        Assert.That(RandomAccessSpace.GrownSize(0xFF0000, 1), Is.EqualTo(0xFFFFFF));
    }

    [Test]
    public void ADelete_GivesTheSpaceToTheUserWhoDeletes_NotToTheOneWhoSaved()
    {
        // DELB passes the call's user info (JUSING), so the deleter gets the length back.
        UserWithSpace(1000);
        _harness.FileSystem.AddFile(UserDirectory + "/F", new byte[100]);
        _harness.HandleOsCli("BYE\r");

        _harness.LoginAsSyst();
        Assert.That(_harness.Send(FileServerOpcodes.SetUserFreeSpace, NameAndSpace("SYST", 50)).Payload[1], Is.EqualTo(0));
        Assert.That(_harness.Send(FileServerOpcodes.Delete, Encoding.ASCII.GetBytes("$.USER.F\r")).Payload[1], Is.EqualTo(0));

        Assert.That(ReadSpace("SYST"), Is.EqualTo(150u));
        Assert.That(ReadSpace("USER"), Is.EqualTo(1000u));
    }

    [Test]
    public void ACopy_TakesItsLengthFromTheUserWhoCopies()
    {
        UserWithSpace(200);
        _harness.FileSystem.AddFile(UserDirectory + "/SRC", new byte[150]);

        Assert.That(_harness.HandleOsCli("COPY SRC DST\r").Payload[1], Is.EqualTo(0));
        Assert.That(ReadSpace("USER"), Is.EqualTo(50u));

        Assert.That(_harness.HandleOsCli("COPY SRC DST2\r").Payload[1], Is.EqualTo(0x5C));
        Assert.That(_harness.FileSystem.FileExists(SystemSecurityContext.Instance, UserDirectory + "/DST2"), Is.False);
    }

    [Test]
    public void InThePiEconetBridgeDialect_FoldersAndOpensTakeNothing()
    {
        // Set and read in the Level 3 dialect; the Pi Econet Bridge one stores and reports no space.
        UserWithSpace(100);
        uint before = ReadSpace("USER");
        _harness.Configuration.Dialect = FileServerDialect.PiEconetBridge;

        Assert.That(_harness.HandleOsCli("CDIR D\r").Payload[1], Is.EqualTo(0));
        byte handle = OpenForUpdate("NEW", mustExist: false);
        Assert.That(PutByte(handle, 1).Payload[1], Is.EqualTo(0));
        Close(handle);

        _harness.Configuration.Dialect = FileServerDialect.Level3;
        Assert.That(ReadSpace("USER"), Is.EqualTo(before));
    }

    [Test]
    public void ASaveBiggerThanTheDisc_IsC6_AtTheStart()
    {
        // MPCRSP takes the whole length from the disc before the first reply: MPERRB 0xC6.
        RecordingFileSystemBackend recording = new RecordingFileSystemBackend();
        _harness = new EconetFsTestHarness(recording);
        UserWithSpace(1000);
        recording.FreeBytes = 50;

        EconetMessage reply = Save("BIG", 100);

        Assert.That(reply.Payload[1], Is.EqualTo(0xC6));
        Assert.That(Encoding.ASCII.GetString(reply.Payload, 2, reply.Payload.Length - 3), Is.EqualTo("Disc full"));
        Assert.That(ReadSpace("USER"), Is.EqualTo(1000u), "nothing charged");
        Assert.That(recording.Inner.FileExists(SystemSecurityContext.Instance, UserDirectory + "/BIG"), Is.False);
    }

    [Test]
    public void ADiscThatFillsDuringTheData_IsC6_AsTheFinalReply()
    {
        // SAVE keeps a failed disc write in DSCERR and sends it after all the data; the space goes back.
        RecordingFileSystemBackend recording = new RecordingFileSystemBackend();
        _harness = new EconetFsTestHarness(recording);
        UserWithSpace(1000);
        _streamPath = Path.Combine(Path.GetTempPath(), "retroio-l3space-" + Guid.NewGuid().ToString("N"));
        string streamPath = _streamPath;
        recording.OpenFileHandler = (path, mode, access) => new DiscFullStream(streamPath);

        EconetMessage first = Save("BIG", 100);
        Assert.That(first.Payload[1], Is.EqualTo(0), "the disc's room is not known, so the save starts");
        Assert.That(ReadSpace("USER"), Is.EqualTo(900u));

        EconetMessage? final = Data(first.Payload[2], new byte[100]);

        Assert.That(final, Is.Not.Null);
        Assert.That(final!.Payload[1], Is.EqualTo(0xC6));
        Assert.That(ReadSpace("USER"), Is.EqualTo(1000u), "SAVE frees the space it took");
    }

    // A file on a disc with no room left: every write fails with Windows ERROR_DISK_FULL.
    private sealed class DiscFullStream : FileStream
    {
        public DiscFullStream(string path)
            : base(path, FileMode.Create, FileAccess.ReadWrite)
        {
        }

        public override void Write(byte[] buffer, int offset, int count) =>
            throw new IOException("There is not enough space on the disk.", unchecked((int)0x80070070));
    }
}
