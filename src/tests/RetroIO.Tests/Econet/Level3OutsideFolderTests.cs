//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Globalization;
using System.Text;
using NUnit.Framework;
using RetroIO.Protocols.Econet.FileServer.Metadata;
using RetroIO.Protocols.Econet.Protocol.FileServer;
using RetroIO.Protocols.Econet.Server;
using RetroIO.Storage.Core;

namespace RetroIO.Tests.Econet;

/// <summary>
/// A folder made outside the Econet file server (on the host disk, by TNFS or by the admin tool), as
/// Ronny decided on 2026-12-01: it shows Level 3's folder access 30h, and a folder of more than 255
/// entries lists the first 255 in sorted order and takes no new entry.
/// </summary>
/// <remarks>
/// Level 3 1.33 source: MAKDIR (Uade0E) stores TYPDIR+LOCKED for every folder, measured on 1.25 as
/// Examine access 30h; MAXDIR (Uade02) is the end of a folder of 255 entries, and a folder that cannot
/// take another entry is DRERRM 0xB3 "Dir. full" (CHZSZE, Uade0EA).
/// </remarks>
[TestFixture]
[Category("Unit")]
public sealed class Level3OutsideFolderTests
{
    private const string UserDirectory = "/econet-root/0RetroFS/USER";
    private EconetFsTestHarness _harness = null!;

    [SetUp]
    public void SetUp()
    {
        _harness = new EconetFsTestHarness();
    }

    // Examine arg 0 of a folder: entries of 27 bytes from payload byte 4, the access byte at 18.
    private byte[] Examine(string path, byte start, byte count)
    {
        byte[] name = Encoding.ASCII.GetBytes(path + "\r");
        byte[] p = new byte[3 + name.Length];
        p[0] = 0;
        p[1] = start;
        p[2] = count;
        name.CopyTo(p, 3);
        return _harness.Send(FileServerOpcodes.Examine, p).Payload;
    }

    [Test]
    public void AFolderMadeOutside_IsExaminedWithAccess30h_AndAFileKeepsItsDefault()
    {
        _harness.FileSystem.AddDirectory(UserDirectory + "/T");
        _harness.FileSystem.AddDirectory(UserDirectory + "/T/OUT");
        _harness.FileSystem.AddFile(UserDirectory + "/T/PLAIN", new byte[1]);
        _harness.LoginAsUser();

        byte[] reply = Examine("T", 0, 2);

        Assert.That(reply[2], Is.EqualTo(2), "two entries");
        Assert.That(Encoding.ASCII.GetString(reply, 4, 10).TrimEnd(), Is.EqualTo("OUT"));
        Assert.That(reply[4 + 18], Is.EqualTo(0x30), "folder: D and L, as MAKDIR stores it");
        Assert.That(Encoding.ASCII.GetString(reply, 4 + 27, 10).TrimEnd(), Is.EqualTo("PLAIN"));
        Assert.That(reply[4 + 27 + 18], Is.EqualTo(FileServerReply.ToExamineAccess(AcornAttributeStore.DefaultAccess, false)), "file: the file default");
    }

    [Test]
    public void AFolderMadeOutside_IsLockedInFunction18_InTheStoredLayoutAFileGetsThere()
    {
        // Function 18 command 4 (type, access, owner) sends the access byte in the layout this server
        // stores it, as it does for a file: locked is 04h, which Examine sends as 30h with the folder bit.
        _harness.FileSystem.AddDirectory(UserDirectory + "/T");
        _harness.LoginAsUser();

        byte[] reply = _harness.Send(FileServerOpcodes.GetObjectInfo, [4, (byte)'T', 13]).Payload;

        Assert.That(reply[1], Is.EqualTo(0));
        Assert.That(reply[2], Is.EqualTo(2), "a folder");
        Assert.That(reply[3], Is.EqualTo((byte)EconetAccess.Locked));
        Assert.That(FileServerReply.ToExamineAccess(reply[3], true), Is.EqualTo(0x30));
    }

    [Test]
    public void AFolderAccessSetByAnAdministrator_WinsOverTheLevel3Default()
    {
        _harness.FileSystem.AddDirectory(UserDirectory + "/T");
        _harness.FileSystem.AddDirectory(UserDirectory + "/T/OUT");
        _harness.Configuration.DefaultDirPerm = 0x13;
        _harness.LoginAsUser();

        Assert.That(Examine("T", 0, 1)[4 + 18], Is.EqualTo(FileServerReply.ToExamineAccess(0x13, true)));
        Assert.That(_harness.Send(FileServerOpcodes.GetObjectInfo, [4, (byte)'T', 13]).Payload[3], Is.EqualTo(0x13));
    }

    private void FolderWithEntries(int count)
    {
        _harness.FileSystem.AddDirectory(UserDirectory + "/BIG");
        for (int i = 0; i < count; i++)
            _harness.FileSystem.AddFile(UserDirectory + "/BIG/F" + i.ToString("D3", CultureInfo.InvariantCulture), new byte[1]);
    }

    [Test]
    public void AFolderOfMoreThan255Entries_ListsTheFirst255InSortedOrder()
    {
        FolderWithEntries(300);
        _harness.LoginAsUser();

        byte[] reply = Examine("BIG", 250, 20);

        Assert.That(reply[2], Is.EqualTo(5), "entries 250 to 254 only");
        Assert.That(Encoding.ASCII.GetString(reply, 4, 10).TrimEnd(), Is.EqualTo("F250"));
        Assert.That(Encoding.ASCII.GetString(reply, 4 + (4 * 27), 10).TrimEnd(), Is.EqualTo("F254"));
    }

    [Test]
    public void AFolderOf255Entries_RefusesANewOne_WithDirFull()
    {
        FolderWithEntries(300);
        _harness.LoginAsUser();

        EconetMessage reply = _harness.HandleOsCli("CDIR BIG.NEW\r");

        Assert.That(reply.Payload[1], Is.EqualTo(0xB3));
        Assert.That(_harness.FileSystem.DirectoryExists(SystemSecurityContext.Instance, UserDirectory + "/BIG/NEW"), Is.False);
    }
}
