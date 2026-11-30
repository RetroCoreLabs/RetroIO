//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Text;
using NUnit.Framework;
using RetroIO.Protocols.Econet.Protocol.FileServer;
using RetroIO.Protocols.Econet.Server;
using RetroIO.Security;
using RetroIO.Storage.Core;

namespace RetroIO.Tests.Econet;

/// <summary>
/// A locked object refuses delete, rename and save over with 0xC3 "Entry locked", and a new folder
/// is made locked, as Acorn's Level 3 file server does.
/// </summary>
/// <remarks>
/// Level 3 1.33 source: DELCHK (Uade0DA) refuses a delete and a save over a locked entry (RETAIN in
/// Uade0EA calls it); RNAMLK (Uade18) refuses a rename of or onto one; MAKDIR (Uade0E) gives a new
/// folder TYPDIR+LOCKED. Measured on Level 3 1.25: a new folder has access 30h (fixture
/// level3-1.25-examine-root.bin).
/// </remarks>
[TestFixture]
[Category("Unit")]
public sealed class Level3LockTests
{
    private const string UserDirectory = "/econet-root/0RetroFS/USER";
    private EconetFsTestHarness _harness = null!;

    [SetUp]
    public void SetUp()
    {
        _harness = new EconetFsTestHarness();
        _harness.LoginAsSyst();
    }

    private string InUser(string name) => _harness.FileSystem.CombinePath(UserDirectory, name);

    private bool FileThere(string name) => _harness.FileSystem.FileExists(SystemSecurityContext.Instance, InUser(name));

    private bool FolderThere(string name) => _harness.FileSystem.DirectoryExists(SystemSecurityContext.Instance, InUser(name));

    private EconetMessage Delete(string name) =>
        _harness.Send(FileServerOpcodes.Delete, Encoding.ASCII.GetBytes(name + "\r"));

    private static void AssertLocked(EconetMessage reply)
    {
        Assert.That(reply.Payload[1], Is.EqualTo(0xC3), "error number");
        Assert.That(Encoding.ASCII.GetString(reply.Payload, 2, reply.Payload.Length - 3), Is.EqualTo("Entry locked"));
    }

    private void LockedFile(string name)
    {
        _harness.FileSystem.AddFile(InUser(name), new byte[] { 1, 2, 3 });
        Assert.That(_harness.HandleOsCli("ACCESS " + name + " WRL/R\r").Payload[1], Is.EqualTo(0), "lock it");
    }

    private EconetMessage Save(string name, byte function)
    {
        byte[] text = Encoding.ASCII.GetBytes(name + "\r");
        byte[] payload = new byte[FileServerBulkPacketLayout.SaveFilenameOffset + text.Length];
        payload[0] = 0x80;
        payload[1] = function;
        payload[2] = 0x40;
        payload[13] = 4;
        text.CopyTo(payload, FileServerBulkPacketLayout.SaveFilenameOffset);
        return _harness.Handler.Handle(EconetFsTestHarness.CreateMessage(payload))!;
    }

    [Test]
    public void DeleteOfALockedFile_IsRefused()
    {
        LockedFile("KEEP");

        AssertLocked(Delete("KEEP"));
        Assert.That(FileThere("KEEP"), Is.True);
    }

    [Test]
    public void DeleteOfAnUnlockedFile_StillWorks()
    {
        LockedFile("KEEP");
        _harness.HandleOsCli("ACCESS KEEP WR/R\r");

        Assert.That(Delete("KEEP").Payload[1], Is.EqualTo(0));
        Assert.That(FileThere("KEEP"), Is.False);
    }

    [Test]
    public void RenameOfALockedFile_IsRefused()
    {
        LockedFile("KEEP");

        AssertLocked(_harness.HandleOsCli("RENAME KEEP OTHER\r"));
        Assert.That(FileThere("KEEP"), Is.True);
    }

    [Test]
    public void RenameOntoALockedFile_IsRefused()
    {
        LockedFile("KEEP");
        _harness.FileSystem.AddFile(InUser("NEW"), new byte[] { 9 });

        AssertLocked(_harness.HandleOsCli("RENAME NEW KEEP\r"));
    }

    [Test]
    public void SaveOverALockedFile_IsRefused()
    {
        LockedFile("KEEP");

        AssertLocked(Save("KEEP", FileServerOpcodes.Save));
        Assert.That(_harness.FileSystem.GetFileInfo(SystemSecurityContext.Instance, InUser("KEEP"))!.Length, Is.EqualTo(3), "the old file is kept");
    }

    [Test]
    public void CreateOverALockedFile_IsRefused()
    {
        LockedFile("KEEP");

        AssertLocked(Save("KEEP", FileServerOpcodes.CreateFile));
    }

    [Test]
    public void ANewFolder_IsLocked_AndRefusesDeleteUntilUnlocked()
    {
        Assert.That(_harness.HandleOsCli("CDIR NEWDIR\r").Payload[1], Is.EqualTo(0));

        AssertLocked(Delete("NEWDIR"));
        Assert.That(FolderThere("NEWDIR"), Is.True);

        Assert.That(_harness.HandleOsCli("ACCESS NEWDIR\r").Payload[1], Is.EqualTo(0), "unlock it");
        Assert.That(Delete("NEWDIR").Payload[1], Is.EqualTo(0));
        Assert.That(FolderThere("NEWDIR"), Is.False);
    }

    [Test]
    public void AFolderMadeByFunction27_IsLocked()
    {
        byte[] p = Encoding.ASCII.GetBytes("\u0002FN27\r");
        Assert.That(_harness.Send(FileServerOpcodes.CreateDir, p).Payload[1], Is.EqualTo(0));

        AssertLocked(Delete("FN27"));
    }
}
