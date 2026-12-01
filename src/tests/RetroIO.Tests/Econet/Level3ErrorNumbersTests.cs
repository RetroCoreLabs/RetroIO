//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.IO;
using System.Text;
using NUnit.Framework;
using RetroIO.Protocols.Econet.Common;
using RetroIO.Protocols.Econet.Protocol.FileServer;
using RetroIO.Protocols.Econet.Server;
using RetroIO.Security;
using RetroIO.Storage.Core;

namespace RetroIO.Tests.Econet;

/// <summary>
/// The server sends Acorn's Level 3 error numbers and texts.
/// </summary>
/// <remarks>
/// The numbers are written out here, not taken from <see cref="FileServerErrors"/>, so a wrong
/// constant fails. They come from the Level 3 file server source 1.33: the return codes in Uade01
/// and the texts in ERRTAB, Uade20A.
/// </remarks>
[TestFixture]
[Category("Unit")]
public sealed class Level3ErrorNumbersTests
{
    private const string UserDirectory = "/econet-root/0RetroFS/USER";
    private EconetFsTestHarness _harness = null!;

    [SetUp]
    public void SetUp()
    {
        _harness = new EconetFsTestHarness();
    }

    private string InUser(string name) => _harness.FileSystem.CombinePath(UserDirectory, name);

    private static string Text(EconetMessage reply)
    {
        byte[] p = reply.Payload;
        int end = 2;
        while (end < p.Length && p[end] != 0x0D)
            end++;

        return Encoding.ASCII.GetString(p, 2, end - 2);
    }

    private static void AssertError(EconetMessage reply, byte code, string text)
    {
        Assert.That(reply.Payload[1], Is.EqualTo(code), "error number");
        Assert.That(Text(reply), Is.EqualTo(text), "error text");
    }

    private byte OpenHandle(string name, bool readOnly)
    {
        byte[] p = new byte[2 + name.Length + 1];
        p[0] = 1;
        p[1] = readOnly ? (byte)1 : (byte)0;
        Encoding.ASCII.GetBytes(name, 0, name.Length, p, 2);
        p[p.Length - 1] = 0x0D;
        EconetMessage reply = _harness.Send(FileServerOpcodes.Open, p);
        Assert.That(reply.Payload[1], Is.EqualTo(0), "open");
        return reply.Payload[2];
    }

    [Test]
    public void WrongPassword_IsBB_AndUnknownUser_IsBC()
    {
        _harness.HandleOsCli("I AM SYST \r");
        _harness.HandleOsCli("PASS \"\" SECRET\r");
        _harness.HandleOsCli("BYE\r");

        AssertError(_harness.HandleOsCli("I AM SYST WRONG\r"), 0xBB, "Wrong password");
        AssertError(_harness.HandleOsCli("I AM NOBODY\r"), 0xBC, "User not known");
    }

    [Test]
    public void NotLoggedOn_IsBF_WhoAreYou()
    {
        AssertError(_harness.HandleOsCli("CAT\r"), 0xBF, "Who are you?");
    }

    [Test]
    public void UnknownFunction_Is85_WithTheFsErrorText()
    {
        _harness.LoginAsSyst();

        AssertError(_harness.Send(35), 0x85, "F.S. Error 85");
    }

    [Test]
    public void BadCommand_IsFE_BadCommand()
    {
        _harness.LoginAsSyst();

        AssertError(_harness.HandleOsCli("RENAME\r"), 0xFE, "Bad Command");
    }

    [Test]
    public void ClosingAHandleThatIsNotOpen_IsDE_Channel()
    {
        _harness.LoginAsSyst();

        AssertError(_harness.Send(FileServerOpcodes.Close, new byte[] { 0x40 }), 0xDE, "Channel");
    }

    [Test]
    public void DeletingAFolderWithEntries_IsB4_DirNotEmpty()
    {
        _harness.LoginAsSyst();
        _harness.FileSystem.AddDirectory(InUser("FULL"));
        _harness.FileSystem.AddFile(_harness.FileSystem.CombinePath(InUser("FULL"), "F"), new byte[] { 1 });

        AssertError(_harness.Send(FileServerOpcodes.Delete, Encoding.ASCII.GetBytes("FULL\r")), 0xB4, "Dir. not empty");
        Assert.That(_harness.FileSystem.DirectoryExists(SystemSecurityContext.Instance, InUser("FULL")), Is.True, "the folder is still there");
    }

    [Test]
    public void RenamingOntoAnObjectThatExists_IsB0_BadRename()
    {
        _harness.LoginAsSyst();
        _harness.FileSystem.AddFile(InUser("ONE"), new byte[] { 1 });
        _harness.FileSystem.AddFile(InUser("TWO"), new byte[] { 2 });

        AssertError(_harness.HandleOsCli("RENAME ONE TWO\r"), 0xB0, "Bad Rename");
    }

    [Test]
    public void LoadingAFolder_IsB5_IsADirectory()
    {
        _harness.LoginAsSyst();
        _harness.FileSystem.AddDirectory(InUser("SUB"));
        byte[] name = Encoding.ASCII.GetBytes("SUB\r");
        byte[] payload = new byte[FileServerBulkPacketLayout.LoadFilenameOffset + name.Length];
        payload[0] = 0x80;
        payload[1] = FileServerOpcodes.Load;
        payload[2] = 0x40;
        payload[3] = AcornFileHandles.WireCwd;
        name.CopyTo(payload, FileServerBulkPacketLayout.LoadFilenameOffset);

        AssertError(_harness.Handler.Handle(EconetFsTestHarness.CreateMessage(payload))!, 0xB5, "Is a directory");
    }

    [Test]
    public void WritingToAFileOpenForReading_IsC1_FileReadOnly()
    {
        _harness.LoginAsSyst();
        _harness.FileSystem.AddFile(InUser("RO"), new byte[] { 1, 2 });
        byte handle = OpenHandle("RO", readOnly: true);

        AssertError(_harness.HandleLoggedIn(FileServerOpcodes.PutByte, [], urd: handle, cwd: 0x41), 0xC1, "File read only");
    }

    [Test]
    public void PointerPastTheEndOfAFileOpenForReading_IsB7_OutsideFile()
    {
        _harness.LoginAsSyst();
        _harness.FileSystem.AddFile(InUser("RO"), new byte[] { 1, 2 });
        byte handle = OpenHandle("RO", readOnly: true);

        // Function 13 as CPSTAR reads it: handle, 0 for the pointer, then the 3-byte value.
        EconetMessage atEnd = _harness.Send(FileServerOpcodes.SetRandomAccessInfo, new byte[] { handle, 0, 2, 0, 0 });
        Assert.That(atEnd.Payload[1], Is.EqualTo(0), "the pointer may be set to the size (RDSTAR)");
        AssertError(_harness.Send(FileServerOpcodes.SetRandomAccessInfo, new byte[] { handle, 0, 3, 0, 0 }), 0xB7, "Outside file");
    }

    [Test]
    public void DiscFullFromTheStorage_IsC6_DiscFull()
    {
        // A storage that is out of room: a new file cannot be made (Windows ERROR_DISK_FULL).
        RecordingFileSystemBackend recording = new RecordingFileSystemBackend();
        recording.OpenFileHandler = (path, mode, access) => throw new IOException("There is not enough space on the disk.", unchecked((int)0x80070070));
        EconetFsTestHarness harness = new EconetFsTestHarness(recording);
        harness.LoginAsSyst();
        recording.Inner.AddFile(UserDirectory + "/NEW", new byte[] { 1 });

        AssertError(harness.Send(FileServerOpcodes.Open, Encoding.ASCII.GetBytes("\0\0NEW\r")), 0xC6, "Disc full");
    }
    [Test]
    public void TheNumbers_AreLevel3s()
    {
        Assert.That(FileServerErrors.EntryLocked, Is.EqualTo(0xC3));
        Assert.That(FileServerErrors.TooManyOpenFiles, Is.EqualTo(0xC0));
        Assert.That(FileServerErrors.NotADirectory, Is.EqualTo(0xBE));
        Assert.That(FileServerErrors.InsufficientPrivilege, Is.EqualTo(0xBA));
        Assert.That(FileServerErrors.AlreadyAUser, Is.EqualTo(0xB1));
        Assert.That(FileServerErrors.BadPrivilegeLetter, Is.EqualTo(0x8C));
        Assert.That(FileServerErrors.InsufficientSpace, Is.EqualTo(0x5C));
        Assert.That(FileServerErrors.WriteOnly, Is.EqualTo(0xD4));
    }
}
