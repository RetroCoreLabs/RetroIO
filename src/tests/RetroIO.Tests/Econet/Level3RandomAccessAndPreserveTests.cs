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
using RetroIO.Protocols.Econet.Common;
using RetroIO.Protocols.Econet.FileServer.Configuration;
using RetroIO.Protocols.Econet.FileServer.Handlers;
using RetroIO.Protocols.Econet.FileServer.Handles;
using RetroIO.Protocols.Econet.FileServer.Metadata;
using RetroIO.Protocols.Econet.FileServer.Users;
using RetroIO.Protocols.Econet.Protocol.Aun;
using RetroIO.Protocols.Econet.Protocol.FileServer;
using RetroIO.Protocols.Econet.Server;
using RetroIO.Storage.Core;

namespace RetroIO.Tests.Econet;

/// <summary>
/// Random access writes and settings (functions 11 and 13), a save over an old file, the size limits
/// of function 27, and a folder that grows, each as Acorn's Level 3 file server 1.33 source does it.
/// </summary>
/// <remarks>
/// Level 3 1.33 source: PBYTES and CPSTAR (Uade19); RDSUBO (Rman03); RDPBTS (Rman04); RDSTAR (Rman02);
/// RDCHSZ (Rman02A); SAVE (Uade16); CDIRFN (Uade17A); RETAIN and CHZSZE (Uade0EA); FORMAT (Uade0E);
/// LOOKER (Uade20) for an error number with no text.
/// </remarks>
[TestFixture]
[Category("Unit")]
public sealed class Level3RandomAccessAndPreserveTests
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

    private uint ReadSpace()
    {
        EconetMessage reply = _harness.Send(FileServerOpcodes.UserFreeSpace, Encoding.ASCII.GetBytes("USER\r"));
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

    private byte Open(string name, bool mustExist, bool readOnly)
    {
        byte[] p = new byte[2 + name.Length + 1];
        p[0] = mustExist ? (byte)1 : (byte)0;
        p[1] = readOnly ? (byte)1 : (byte)0;
        Encoding.ASCII.GetBytes(name, 0, name.Length, p, 2);
        p[p.Length - 1] = 0x0D;
        EconetMessage reply = _harness.Send(FileServerOpcodes.Open, p);
        Assert.That(reply.Payload[1], Is.EqualTo(0), "open");
        return reply.Payload[2];
    }

    // Function 13 as Level 3 CPSTAR reads it: the handle, what to set (0 the pointer, 1 the extent),
    // then a 3-byte value, low byte first, and a fourth byte.
    private EconetMessage SetArgs(byte handle, byte what, int value) =>
        _harness.Send(FileServerOpcodes.SetRandomAccessInfo, [handle, what, (byte)value, (byte)(value >> 8), (byte)(value >> 16), 0]);

    private int GetArgs(byte handle, byte what)
    {
        EconetMessage reply = _harness.Send(FileServerOpcodes.GetRandomAccessInfo, [handle, what]);
        Assert.That(reply.Payload[1], Is.EqualTo(0), "function 12");
        return reply.Payload[2] | (reply.Payload[3] << 8) | (reply.Payload[4] << 16);
    }

    private EconetMessage Close(byte handle) => _harness.Send(FileServerOpcodes.Close, [handle]);

    private EconetMessage PutBytes(byte handle, int count, int offset) =>
        _harness.HandleLoggedIn(
            FileServerOpcodes.PutBytes,
            [handle, 0, (byte)count, (byte)(count >> 8), (byte)(count >> 16), (byte)offset, (byte)(offset >> 8), (byte)(offset >> 16)],
            urd: RandomAccessPort);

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

    private byte[] ReadFile(string path)
    {
        using FileStream stream = _harness.Context.FileSystem.OpenFile(SystemSecurityContext.Instance, path, FileMode.Open, FileAccess.Read);
        using MemoryStream copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    // The content of a file open for update, read through its handle. The test storage does not write
    // a file open for update back when it is closed, so the content is read before the close.
    private byte[] ReadThroughHandle(byte handle)
    {
        OpenFileHandle open = _harness.Context.Handles.Get(1, 1, AcornFileHandles.DivHandle(handle, _harness.Configuration.ManyHandles))!;
        long position = open.Stream.Position;
        byte[] bytes = new byte[open.Stream.Length];
        open.Stream.Position = 0;
        open.Stream.ReadExactly(bytes);
        open.Stream.Position = position;
        return bytes;
    }

    private static byte[] Filled(int length, byte value)
    {
        byte[] bytes = new byte[length];
        bytes.AsSpan().Fill(value);
        return bytes;
    }

    // ---- Function 11, PBYTES ----

    [Test]
    public void PutBytes_MovesThePointerPastTheData()
    {
        // RDPBTS writes at the pointer and moves it on (RDPBT1-3 add the bytes to RTCSFP).
        _harness.LoginAsUser();
        _harness.FileSystem.AddFile(UserDirectory + "/F", new byte[10]);
        byte handle = Open("F", mustExist: true, readOnly: false);

        Assert.That(PutBytes(handle, 300, 0).Payload[1], Is.EqualTo(0));
        Assert.That(Data(RandomAccessPort, new byte[300])!.Payload[1], Is.EqualTo(0));

        Assert.That(GetArgs(handle, 0), Is.EqualTo(300));
    }

    [Test]
    public void PutBytes_FinalReply_IsReturnCode0AndTheCount()
    {
        // PBYTES #70: command code 0, return code 0, then MIDTX+1..+3 the count and MIDTX+4 zero, five
        // bytes after the header (TXHDR+5).
        _harness.LoginAsUser();
        _harness.FileSystem.AddFile(UserDirectory + "/F", new byte[10]);
        byte handle = Open("F", mustExist: true, readOnly: false);

        PutBytes(handle, 300, 0);
        EconetMessage final = Data(RandomAccessPort, new byte[300])!;

        Assert.That(final.Payload.Length, Is.EqualTo(7));
        Assert.That(final.Payload[0], Is.EqualTo(0));
        Assert.That(final.Payload[1], Is.EqualTo(0));
        Assert.That(final.Payload[3], Is.EqualTo(0x2C));
        Assert.That(final.Payload[4], Is.EqualTo(0x01));
        Assert.That(final.Payload[5], Is.EqualTo(0));
        Assert.That(final.Payload[6], Is.EqualTo(0));
    }

    [Test]
    public void PutBytes_LeavesTheLoadAndExecAddressesAndTheOwner()
    {
        // PBYTES writes data only; nothing in it touches the directory entry.
        _harness.LoginAsUser();
        string path = UserDirectory + "/F";
        _harness.FileSystem.AddFile(path, new byte[10]);
        AcornAttributeStore.WriteAttributes(_harness.Context.FileSystem, SystemSecurityContext.Instance, path, 0x1900, 0x8023, 0x0C, 7);
        byte handle = Open("F", mustExist: true, readOnly: false);

        PutBytes(handle, 4, 0);
        Data(RandomAccessPort, new byte[4]);

        Assert.That(AcornAttributeStore.TryReadAttributes(_harness.Context.FileSystem, SystemSecurityContext.Instance, path, out uint load, out uint exec, out _, out _), Is.True);
        Assert.That(load, Is.EqualTo(0x1900u));
        Assert.That(exec, Is.EqualTo(0x8023u));
        AcornAttributeStore.ReadOwnership(_harness.Context.FileSystem, SystemSecurityContext.Instance, path, out ushort owner, out _);
        Assert.That(owner, Is.EqualTo((ushort)7));
    }

    [Test]
    public void PutBytes_OfNoBytes_SendsTheFirstReplyAndThenTheFinalReply()
    {
        // PBYTES: "Test specially for transfer of zero bytes ... Jump straight to final reply."
        _harness.LoginAsUser();
        _harness.FileSystem.AddFile(UserDirectory + "/F", new byte[10]);
        byte handle = Open("F", mustExist: true, readOnly: false);

        EconetMessage first = PutBytes(handle, 0, 0);

        Assert.That(first.Payload[1], Is.EqualTo(0));
        Assert.That(first.FollowUp, Is.Not.Null, "the final reply follows at once");
        Assert.That(first.FollowUp!.Payload.Length, Is.EqualTo(7));
        Assert.That(first.FollowUp.Payload[3] | first.FollowUp.Payload[4] | first.FollowUp.Payload[5], Is.EqualTo(0));
    }

    // ---- Function 13, CPSTAR and RDSTAR ----

    [Test]
    public void SetArgs_Extent_CutsTheFile_AndTheSpaceBecomesTheExtent()
    {
        // RDSTAR #50: arg 1 sets the extent; RDCHSZ makes the space exactly the new value and the
        // high water mark becomes it.
        UserWithSpace(5000);
        _harness.FileSystem.AddFile(UserDirectory + "/F", new byte[100]);
        byte handle = Open("F", mustExist: true, readOnly: false);

        Assert.That(SetArgs(handle, 1, 40).Payload[1], Is.EqualTo(0));

        Assert.That(GetArgs(handle, 1), Is.EqualTo(40));
        Assert.That(ReadSpace(), Is.EqualTo(5000u + 60u), "the 60 bytes cut off go back");
        Assert.That(ReadThroughHandle(handle).Length, Is.EqualTo(40));
        Close(handle);
    }

    [Test]
    public void SetArgs_Extent_GrowsTheFileWithZeros_AndLeavesThePointer()
    {
        UserWithSpace(5000);
        _harness.FileSystem.AddFile(UserDirectory + "/F", Filled(10, 0x55));
        byte handle = Open("F", mustExist: true, readOnly: false);

        Assert.That(SetArgs(handle, 1, 1000).Payload[1], Is.EqualTo(0));

        Assert.That(GetArgs(handle, 0), Is.EqualTo(0), "RDSTAR #50 does not move the pointer");
        Assert.That(ReadSpace(), Is.EqualTo(5000u - 990u));
        byte[] content = ReadThroughHandle(handle);
        Assert.That(content.Length, Is.EqualTo(1000));
        Assert.That(content[9], Is.EqualTo(0x55));
        Assert.That(content[999], Is.EqualTo(0));
    }

    [Test]
    public void SetArgs_Extent_OfAFileOpenForReading_IsC1()
    {
        // RDSTAR #50: not open for update is RDERRN, 0xC1 "File read only" in ERRTAB.
        _harness.LoginAsUser();
        _harness.FileSystem.AddFile(UserDirectory + "/F", new byte[100]);
        byte handle = Open("F", mustExist: true, readOnly: true);

        EconetMessage reply = SetArgs(handle, 1, 40);

        Assert.That(reply.Payload[1], Is.EqualTo(0xC1));
        Assert.That(Encoding.ASCII.GetString(reply.Payload, 2, reply.Payload.Length - 3), Is.EqualTo("File read only"));
    }

    [Test]
    public void SetArgs_WithAnotherWhat_IsFSError6D()
    {
        // RDSTAR: LSRA, then anything but 0 or 1 is RDERRM, MODRND+&0D = 0x6D, which has no text in
        // ERRTAB, so LOOKER sends "F.S. Error 6D".
        _harness.LoginAsUser();
        _harness.FileSystem.AddFile(UserDirectory + "/F", new byte[100]);
        byte handle = Open("F", mustExist: true, readOnly: false);

        EconetMessage reply = SetArgs(handle, 2, 40);

        Assert.That(reply.Payload[1], Is.EqualTo(0x6D));
        Assert.That(Encoding.ASCII.GetString(reply.Payload, 2, reply.Payload.Length - 3), Is.EqualTo("F.S. Error 6D"));
    }

    [Test]
    public void SetArgs_PointerPastTheEnd_GrowsTheFileToThePointer()
    {
        // RDSTAR #30: open for update and the pointer at or past the size: RDCHSZ resizes the file to
        // the pointer (the new part zeroed, MAPMAN 13), and RDSHWM sets the high water mark.
        UserWithSpace(5000);
        _harness.FileSystem.AddFile(UserDirectory + "/F", new byte[100]);
        byte handle = Open("F", mustExist: true, readOnly: false);

        Assert.That(SetArgs(handle, 0, 3000).Payload[1], Is.EqualTo(0));

        Assert.That(GetArgs(handle, 0), Is.EqualTo(3000));
        Assert.That(GetArgs(handle, 1), Is.EqualTo(3000), "the high water mark is the pointer");
        Assert.That(ReadThroughHandle(handle).Length, Is.EqualTo(3000));
        Assert.That(Close(handle).Payload[1], Is.EqualTo(0));
        Assert.That(ReadSpace(), Is.EqualTo(5000u - 2900u), "the close keeps the 3000 bytes");
    }

    // ---- A save over an old file, SAVE and PRESERVE ----

    [Test]
    public void ASave_OverAnOldFile_KeepsTheOldOneUntilTheDataIsIn()
    {
        // SAVE writes into new space (MPCRSP) and only PRESERVE, after all the data, puts the new
        // file in the folder; OBJCLR then frees the old one, to the saver.
        UserWithSpace(1000);
        string path = UserDirectory + "/F";
        _harness.FileSystem.AddFile(path, Filled(100, 0x11));

        EconetMessage first = Save("F", 50);
        Assert.That(first.Payload[1], Is.EqualTo(0));
        Assert.That(ReadFile(path), Is.EqualTo(Filled(100, 0x11)), "the old file is there while the data comes");
        Assert.That(ReadSpace(), Is.EqualTo(950u), "the old file is still charged");

        EconetMessage? final = Data(first.Payload[2], Filled(50, 0x22));

        Assert.That(final!.Payload[1], Is.EqualTo(0));
        Assert.That(ReadFile(path), Is.EqualTo(Filled(50, 0x22)));
        Assert.That(ReadSpace(), Is.EqualTo(1050u), "OBJCLR gave the old 100 back");
    }

    [Test]
    public void AFailedSave_OverAnOldFile_LeavesTheOldFileAndItsCharge()
    {
        // SAVE #85 and #90: the error is sent and only the new space is freed; PRESERVE never ran.
        RecordingFileSystemBackend recording = new RecordingFileSystemBackend();
        _harness = new EconetFsTestHarness(recording);
        UserWithSpace(1000);
        string path = UserDirectory + "/F";
        recording.Inner.AddFile(path, Filled(100, 0x11));
        _streamPath = Path.Combine(Path.GetTempPath(), "retroio-l3save-" + Guid.NewGuid().ToString("N"));
        string streamPath = _streamPath;
        recording.OpenFileHandler = (openPath, mode, access) => new DiscFullStream(streamPath);

        EconetMessage first = Save("F", 50);
        recording.OpenFileHandler = null;
        EconetMessage? final = Data(first.Payload[2], Filled(50, 0x22));

        Assert.That(final!.Payload[1], Is.EqualTo(0xC6));
        Assert.That(ReadFile(path), Is.EqualTo(Filled(100, 0x11)));
        Assert.That(ReadSpace(), Is.EqualTo(1000u));
    }

    [Test]
    public void AnOpenThatMayCreate_OverAnOldFile_Takes1024_AndGivesTheOldBack()
    {
        // FIND calls FICRFL whenever the file need not exist and is opened for update: a new file of
        // FIFLSZ (1024) is made and preserved at once, and OBJCLR frees the old one to the caller.
        UserWithSpace(5000);
        _harness.FileSystem.AddFile(UserDirectory + "/F", new byte[100]);

        Open("F", mustExist: false, readOnly: false);

        Assert.That(ReadSpace(), Is.EqualTo(5000u - 1024u + 100u));
    }

    [Test]
    public void AnOpenForReading_ThatNeedNotExist_OpensTheOldFile_AndLeavesIt()
    {
        // FIND makes a file only when both request bytes are 0; this is a plain open.
        UserWithSpace(5000);
        _harness.FileSystem.AddFile(UserDirectory + "/F", Filled(100, 0x11));

        byte handle = Open("F", mustExist: false, readOnly: true);

        Assert.That(GetArgs(handle, 1), Is.EqualTo(100));
        Assert.That(ReadFile(UserDirectory + "/F"), Is.EqualTo(Filled(100, 0x11)));
        Assert.That(ReadSpace(), Is.EqualTo(5000u));
    }

    [Test]
    public void AnOpenForReading_OfAMissingFile_IsNotFound_AndMakesNone()
    {
        UserWithSpace(5000);

        EconetMessage reply = _harness.Send(FileServerOpcodes.Open, [0, 1, (byte)'F', 0x0D]);

        Assert.That(reply.Payload[1], Is.EqualTo(FileServerErrors.NotFound));
        Assert.That(_harness.FileSystem.FileExists(SystemSecurityContext.Instance, UserDirectory + "/F"), Is.False);
    }

    [Test]
    public void ARename_IntoAFullFolder_ChargesTheGrowth()
    {
        // RENAME preserves the new name first (Uade18), so a full folder grows (CHZSZE).
        UserWithSpace(5000);
        CdirWithEighteenEntries();
        _harness.FileSystem.AddFile(UserDirectory + "/X", new byte[1]);

        Assert.That(_harness.HandleOsCli("RENAME X D.X\r").Payload[1], Is.EqualTo(0));

        Assert.That(ReadSpace(), Is.EqualTo(5000u - 512u - 234u));
    }

    // ---- Function 27, CDIRFN ----

    [TestCase(0)]
    [TestCase(27)]
    [TestCase(255)]
    public void Function27_OfASizeLevel3Refuses_IsFSError41_AndNoFolderIsMade(int blocks)
    {
        // CDIRFN: 0 "is a silly number", and CMPIM (:MSB:MAXDIR)+1 = 27 refuses 27 and up, both with
        // DRERRP, MODDIR+1 = 0x41, which has no text in ERRTAB ("F.S. Error 41", also measured on 1.25).
        UserWithSpace(5000);

        EconetMessage reply = _harness.Send(FileServerOpcodes.CreateDir, [(byte)blocks, (byte)'A', 0x0D]);

        Assert.That(reply.Payload[1], Is.EqualTo(0x41));
        Assert.That(Encoding.ASCII.GetString(reply.Payload, 2, reply.Payload.Length - 3), Is.EqualTo("F.S. Error 41"));
        Assert.That(_harness.FileSystem.DirectoryExists(SystemSecurityContext.Instance, UserDirectory + "/A"), Is.False);
        Assert.That(ReadSpace(), Is.EqualTo(5000u));
    }

    // ---- A folder that grows, RETAIN, CHZSZE and FORMAT ----

    private void CdirWithEighteenEntries()
    {
        Assert.That(_harness.HandleOsCli("CDIR D\r").Payload[1], Is.EqualTo(0));
        for (int i = 0; i < 18; i++)
            _harness.FileSystem.AddFile(UserDirectory + "/D/F" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), new byte[1]);
    }

    [Test]
    public void ASave_IntoAFullFolder_ChargesTheGrowth()
    {
        // A 512-byte folder holds 18 entries besides the parent. The 19th makes CHZSZE grow it to
        // 768 (2 blocks + one) and FORMAT cut it to 512 + 9 * 26 = 746, both charged to the saver.
        UserWithSpace(5000);
        CdirWithEighteenEntries();
        Assert.That(ReadSpace(), Is.EqualTo(5000u - 512u));

        EconetMessage first = Save("D.NEW", 10);
        EconetMessage? final = Data(first.Payload[2], new byte[10]);

        Assert.That(final!.Payload[1], Is.EqualTo(0));
        Assert.That(ReadSpace(), Is.EqualTo(5000u - 512u - 10u - 234u));
        Assert.That(AcornAttributeStore.ReadFolderSize(_harness.Context.FileSystem, SystemSecurityContext.Instance, UserDirectory + "/D"), Is.EqualTo(746));
    }

    [Test]
    public void ASave_IntoAFullFolder_WhenTheGrowthDoesNotFit_Is5C_AndNothingIsKept()
    {
        // CHZSZE asks MAPMAN.CHANGESIZE for the whole 256 more; with 255 left that is 5C, PRESERVE
        // fails and SAVE frees the file's space (#85, #90).
        UserWithSpace(512 + 10 + 255);
        CdirWithEighteenEntries();

        EconetMessage first = Save("D.NEW", 10);
        EconetMessage? final = Data(first.Payload[2], new byte[10]);

        Assert.That(final!.Payload[1], Is.EqualTo(0x5C));
        Assert.That(_harness.FileSystem.FileExists(SystemSecurityContext.Instance, UserDirectory + "/D/NEW"), Is.False);
        Assert.That(ReadSpace(), Is.EqualTo(10u + 255u));
        Assert.That(AcornAttributeStore.ReadFolderSize(_harness.Context.FileSystem, SystemSecurityContext.Instance, UserDirectory + "/D"), Is.EqualTo(512));
    }

    [Test]
    public void TheGrownFolderSizes_AreCHZSZEandFORMATs()
    {
        Assert.That(FolderSpace.EntriesThatFit(512), Is.EqualTo(18));
        Assert.That(FolderSpace.EntriesThatFit(252), Is.EqualTo(8));
        Assert.That(FolderSpace.GrownSize(512), Is.EqualTo(746));
        Assert.That(FolderSpace.GrownSize(252), Is.EqualTo(252 + (10 * 26)));
        Assert.That(FolderSpace.EntriesThatFit(FolderSpace.GrownSize(512)), Is.EqualTo(27));

        // MAXDIR is 0x1A00: a folder of 26 blocks cannot grow (DRERRM 0xB3 "Dir. full").
        Assert.That(FolderSpace.GrownSize(FolderSpace.FormattedSize(26)), Is.EqualTo(-1));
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
