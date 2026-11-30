//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Text;
using NUnit.Framework;
using RetroIO.Identity;
using RetroIO.Protocols.Econet.FileServer.Configuration;
using RetroIO.Protocols.Econet.FileServer.Users;
using RetroIO.Protocols.Econet.Protocol.FileServer;
using RetroIO.Protocols.Econet.Server;

namespace RetroIO.Tests.Econet;

/// <summary>
/// The Pi Econet Bridge dialect of the file server (<see cref="FileServerDialect.PiEconetBridge"/>),
/// and the account lock that works in both dialects.
/// </summary>
/// <remarks>
/// Source of the Pi Econet Bridge behaviour: its user manual, docs/README-v2.1 in the
/// PiEconetBridge repository: the *PRIV entry (S, U, L, + and -), and "One function not
/// implemented is user quotas. READFREE will return something, but it will be erroneous. SETFREE
/// will appear to complete but achieve nothing." The 0xA8 number and the fixed free space answer
/// are what RetroIO sent before 2026-11-30, when it followed that server.
/// </remarks>
[TestFixture]
[Category("Unit")]
public sealed class PiEconetBridgeDialectTests
{
    private const string UserDirectory = "/econet-root/0RetroFS/USER";
    private EconetFsTestHarness _harness = null!;

    [SetUp]
    public void SetUp()
    {
        _harness = new EconetFsTestHarness();
    }

    private void UsePiDialect() => _harness.Configuration.Dialect = FileServerDialect.PiEconetBridge;

    private static byte Status(EconetMessage reply) => reply.Payload[1];

    private byte Priv(string argument) => Status(_harness.HandleOsCli("PRIV " + argument + "\r"));

    private RetroUser User() => _harness.IdentityProvider.GetUserByUsernameAsync("USER").AsTask().GetAwaiter().GetResult()!;

    // Logs USER in and reports the status byte, then logs out again so SYST can be used next.
    private byte UserLoginStatus()
    {
        _harness.HandleOsCli("BYE\r");
        byte status = Status(_harness.LoginAsUser());
        _harness.HandleOsCli("BYE\r");
        _harness.LoginAsSyst();
        return status;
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

    [Test]
    public void TheDefaultDialect_IsLevel3()
    {
        Assert.That(new FileServerConfiguration().Dialect, Is.EqualTo(FileServerDialect.Level3));
    }

    [Test]
    public void Level3_URefusedWith8C_AndAPlusSignIsNotALetter()
    {
        _harness.LoginAsSyst();

        Assert.That(Priv("USER U"), Is.EqualTo(FileServerErrors.BadPrivilegeLetter));
        Assert.That(Priv("USER +S"), Is.EqualTo(FileServerErrors.BadPrivilegeLetter));
    }

    [Test]
    public void Pi_SAndPlusS_MakeASystemUser_UAndMinusS_ANormalUser()
    {
        UsePiDialect();
        _harness.LoginAsSyst();

        Assert.That(Priv("USER S"), Is.EqualTo(0));
        Assert.That(User().IsAdmin, Is.True);
        Assert.That(Priv("USER U"), Is.EqualTo(0));
        Assert.That(User().IsAdmin, Is.False);
        Assert.That(Priv("USER +S"), Is.EqualTo(0));
        Assert.That(User().IsAdmin, Is.True);
        Assert.That(Priv("USER -S"), Is.EqualTo(0));
        Assert.That(User().IsAdmin, Is.False);
    }

    [Test]
    public void Pi_L_LocksTheUserOut_AndMinusLLetsThemBackIn()
    {
        UsePiDialect();
        _harness.LoginAsSyst();

        Assert.That(Priv("USER L"), Is.EqualTo(0));
        Assert.That(UserLoginStatus(), Is.EqualTo(FileServerErrors.WrongPassword), "a locked user cannot log in");
        Assert.That(User().Metadata[EconetMetadataKeys.Locked], Is.EqualTo("true"));

        Assert.That(Priv("USER -L"), Is.EqualTo(0));
        Assert.That(UserLoginStatus(), Is.EqualTo(0));
    }

    [Test]
    public void Pi_PlusL_Locks_AndULetsTheUserBackIn()
    {
        UsePiDialect();
        _harness.LoginAsSyst();

        Assert.That(Priv("USER +L"), Is.EqualTo(0));
        Assert.That(UserLoginStatus(), Is.EqualTo(FileServerErrors.WrongPassword));
        Assert.That(Priv("USER U"), Is.EqualTo(0));
        Assert.That(UserLoginStatus(), Is.EqualTo(0));
    }

    [Test]
    public void Pi_ALetterNotModelled_IsFF_AndNoLetterIsBadCommand()
    {
        UsePiDialect();
        _harness.LoginAsSyst();

        Assert.That(Priv("USER N"), Is.EqualTo(FileServerErrors.Unsupported));
        Assert.That(Priv("USER"), Is.EqualTo(FileServerErrors.BadCommand));
        Assert.That(Priv("USER +"), Is.EqualTo(FileServerErrors.BadCommand));
    }

    [Test]
    public void ALockSetInTheUserStore_RefusesLogin_InTheLevel3DialectToo_AndLevel3PrivKeepsIt()
    {
        RetroUser user = User();
        user.Metadata[EconetMetadataKeys.Locked] = "true";
        _harness.IdentityProvider.UpdateUserAsync(user).AsTask().GetAwaiter().GetResult();
        _harness.LoginAsSyst();

        Assert.That(UserLoginStatus(), Is.EqualTo(FileServerErrors.WrongPassword));
        Assert.That(Priv("USER S"), Is.EqualTo(0));
        Assert.That(UserLoginStatus(), Is.EqualTo(FileServerErrors.WrongPassword), "Level 3 has no lock, so its *PRIV does not touch it");
    }

    [Test]
    public void Pi_Function30_GivesTheOldFixedAnswer()
    {
        UsePiDialect();
        _harness.LoginAsSyst();

        EconetMessage reply = _harness.Send(FileServerOpcodes.UserFreeSpace, Encoding.ASCII.GetBytes("USER\r"));

        Assert.That(reply.Payload, Is.EqualTo(new byte[] { 0, 0, 0, 0, 0, 0x10 }));
    }

    [Test]
    public void Pi_Function31_SucceedsAndStoresNothing_AndASaveIsNotCharged()
    {
        UsePiDialect();
        _harness.LoginAsSyst();

        Assert.That(Status(_harness.Send(FileServerOpcodes.SetUserFreeSpace, [10, 0, 0, 0, (byte)'U', (byte)'S', (byte)'E', (byte)'R', 0x0D])), Is.EqualTo(0));
        Assert.That(User().Metadata.ContainsKey(EconetMetadataKeys.FreeSpace), Is.False);

        RetroUser user = User();
        user.Metadata[EconetMetadataKeys.FreeSpace] = "10";
        _harness.IdentityProvider.UpdateUserAsync(user).AsTask().GetAwaiter().GetResult();
        _harness.HandleOsCli("BYE\r");
        _harness.LoginAsUser();

        Assert.That(Status(Save("BIG", 100)), Is.EqualTo(0), "no quota in this dialect");
        Assert.That(User().Metadata[EconetMetadataKeys.FreeSpace], Is.EqualTo("10"));
    }

    [Test]
    public void Pi_SetHomeAndSetLib_ToAMissingFolder_AreA8()
    {
        UsePiDialect();
        _harness.LoginAsSyst();

        EconetMessage home = _harness.HandleOsCli("SETHOME USER $.NOSUCH\r");
        EconetMessage lib = _harness.HandleOsCli("SETLIB USER $.NOSUCH\r");

        Assert.That(Status(home), Is.EqualTo(0xA8));
        Assert.That(Encoding.ASCII.GetString(home.Payload, 2, home.Payload.Length - 3), Is.EqualTo("Bad directory"));
        Assert.That(Status(lib), Is.EqualTo(0xA8));
        Assert.That(Encoding.ASCII.GetString(lib.Payload, 2, lib.Payload.Length - 3), Is.EqualTo("Bad library"));
    }

    [Test]
    public void Level3_SetHome_ToAMissingFolder_StaysD6()
    {
        _harness.LoginAsSyst();

        Assert.That(Status(_harness.HandleOsCli("SETHOME USER $.NOSUCH\r")), Is.EqualTo(FileServerErrors.NotFound));
    }
}
