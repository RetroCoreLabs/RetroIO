//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Text;
using NUnit.Framework;
using RetroIO.Identity;
using RetroIO.Protocols.Econet.FileServer.Users;
using RetroIO.Protocols.Econet.Protocol.FileServer;
using RetroIO.Protocols.Econet.Server;

namespace RetroIO.Tests.Econet;

/// <summary>
/// The per-user space limit of Acorn's Level 3 file server.
/// </summary>
/// <remarks>
/// Level 3 1.33 source: each password file entry has 4 bytes of free space (PWFREE, Uade02); a
/// save is refused with MPERRN 0x5C "Insufficient space" when it does not fit (MPCRSP, Uade10);
/// function 30 reads it (RDFREE) and function 31 writes it, for a system user only (WRFREE in
/// Uade18, ATWRIT in Uade0FA); a new user gets 04 04 04 00 = 263,172 bytes (ATNWUS, Uade0F).
/// </remarks>
[TestFixture]
[Category("Unit")]
public sealed class Level3UserSpaceTests
{
    private const string UserDirectory = "/econet-root/0RetroFS/USER";
    private EconetFsTestHarness _harness = null!;

    [SetUp]
    public void SetUp()
    {
        _harness = new EconetFsTestHarness();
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

    private EconetMessage SetSpace(string name, uint space) =>
        _harness.Send(FileServerOpcodes.SetUserFreeSpace, NameAndSpace(name, space));

    private uint ReadSpace(string name)
    {
        EconetMessage reply = _harness.Send(FileServerOpcodes.UserFreeSpace, Encoding.ASCII.GetBytes(name + "\r"));
        Assert.That(reply.Payload[1], Is.EqualTo(0), "read free space");
        Assert.That(reply.Payload.Length, Is.EqualTo(6), "two header bytes and 4 bytes of space (RDFREE)");
        return (uint)(reply.Payload[2] | (reply.Payload[3] << 8) | (reply.Payload[4] << 16) | (reply.Payload[5] << 24));
    }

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

    private void UserWithSpace(uint space)
    {
        _harness.LoginAsSyst();
        Assert.That(SetSpace("USER", space).Payload[1], Is.EqualTo(0), "function 31 as SYST");
        _harness.HandleOsCli("BYE\r");
        _harness.LoginAsUser();
    }

    [Test]
    public void Function31_StoresTheSpace_InTheUserStore()
    {
        _harness.LoginAsSyst();

        Assert.That(SetSpace("USER", 5000).Payload[1], Is.EqualTo(0));

        RetroUser user = _harness.IdentityProvider.GetUserByUsernameAsync("USER").AsTask().GetAwaiter().GetResult()!;
        Assert.That(user.Metadata[EconetMetadataKeys.FreeSpace], Is.EqualTo("5000"));
        Assert.That(ReadSpace("USER"), Is.EqualTo(5000u));
    }

    [Test]
    public void Function31_ForAnUnknownUser_IsBC()
    {
        _harness.LoginAsSyst();

        Assert.That(SetSpace("NOBODY", 5000).Payload[1], Is.EqualTo(0xBC));
    }

    [Test]
    public void ASaveBiggerThanTheSpace_Is5C_InsufficientSpace()
    {
        UserWithSpace(50);

        EconetMessage reply = Save("BIG", 100);

        Assert.That(reply.Payload[1], Is.EqualTo(0x5C));
        Assert.That(Encoding.ASCII.GetString(reply.Payload, 2, reply.Payload.Length - 3), Is.EqualTo("Insufficient space"));
        Assert.That(ReadSpace("USER"), Is.EqualTo(50u), "nothing charged");
    }

    [Test]
    public void ASaveThatFits_TakesItsLength_AndADeleteGivesItBack()
    {
        UserWithSpace(200);

        Assert.That(Save("SMALL", 100).Payload[1], Is.EqualTo(0));
        Assert.That(ReadSpace("USER"), Is.EqualTo(100u));

        _harness.FileSystem.AddFile(UserDirectory + "/OLD", new byte[30]);
        Assert.That(_harness.Send(FileServerOpcodes.Delete, Encoding.ASCII.GetBytes("OLD\r")).Payload[1], Is.EqualTo(0));
        Assert.That(ReadSpace("USER"), Is.EqualTo(130u));
    }

    [Test]
    public void SavingOverAFile_NeedsRoomForTheNewOne_AndGivesBackTheOld()
    {
        // MPCRSP checks the new length against the free space before RETAIN frees the old file.
        UserWithSpace(60);
        _harness.FileSystem.AddFile(UserDirectory + "/F", new byte[50]);

        Assert.That(Save("F", 70).Payload[1], Is.EqualTo(0x5C), "70 does not fit in 60, the old 50 is not counted first");
        EconetMessage first = Save("F", 40);
        Assert.That(first.Payload[1], Is.EqualTo(0));

        // OBJCLR gives the old file back only after PRESERVE, at the end of the data (SAVE in Uade16).
        Assert.That(ReadSpace("USER"), Is.EqualTo(20u), "60 - 40, the old file still there");
        EconetMessage data = new EconetMessage
        {
            PacketType = RetroIO.Protocols.Econet.Protocol.Aun.AunPacketType.Unicast,
            EconetPort = first.Payload[2],
            Control = 0x80,
            Sequence = 2,
            Payload = new byte[40],
            ClientAddress = System.Net.IPAddress.Loopback,
            ClientPort = 50000,
            ClientNet = 1,
            ClientStation = 1,
        };
        Assert.That(new RetroIO.Protocols.Econet.FileServer.Handlers.BulkTransferHandler(_harness.Context).HandleData(data)!.Payload[1], Is.EqualTo(0));
        Assert.That(ReadSpace("USER"), Is.EqualTo(70u), "60 - 40 + 50");
    }

    [Test]
    public void ANewUser_GetsLevel3sSpace()
    {
        _harness.LoginAsSyst();
        _harness.HandleOsCli("NEWUSER NEWBIE\r");

        Assert.That(ReadSpace("NEWBIE"), Is.EqualTo(0x040404u));
    }
}
