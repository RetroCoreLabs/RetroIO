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
/// The server answers as Acorn's Level 3 file server wherever Level 3 has a rule (Ronny,
/// 2026-12-01: no dialect switch). <c>*PRIV</c> takes the Level 3 letters, and the RetroSrv
/// extension letters U, + and - keep the Level 3 meanings.
/// </summary>
/// <remarks>
/// Level 3 rules: STPRIV in Uade17A and ATSPRV in Uade0F of the 1.33 source (S system, L low
/// privilege, no letter normal, other letters 0x8C), RDFREE and WRFREE in Uade18 (functions 30 and
/// 31), and DRERRC 0xD6 "Not found" for a missing folder.
/// </remarks>
[TestFixture]
[Category("Unit")]
public sealed class Level3PrivAndExtensionTests
{
    private EconetFsTestHarness _harness = null!;

    [SetUp]
    public void SetUp()
    {
        _harness = new EconetFsTestHarness();
    }

    private static byte Status(EconetMessage reply) => reply.Payload[1];

    private byte Priv(string argument) => Status(_harness.HandleOsCli("PRIV " + argument + "\r"));

    private RetroUser User() => _harness.IdentityProvider.GetUserByUsernameAsync("USER").AsTask().GetAwaiter().GetResult()!;

    private bool IsLowPrivilege()
    {
        RetroUser user = User();
        return user.Metadata.TryGetValue(EconetMetadataKeys.LowPrivilege, out string? value) && value == "true";
    }

    // Logs USER in and reports the status byte, then logs out again so SYST can be used next.
    private byte UserLoginStatus()
    {
        _harness.HandleOsCli("BYE\r");
        byte status = Status(_harness.LoginAsUser());
        _harness.HandleOsCli("BYE\r");
        _harness.LoginAsSyst();
        return status;
    }

    [Test]
    public void PrivL_IsLowPrivilege_AndNeverLocksTheUserOut()
    {
        _harness.LoginAsSyst();

        Assert.That(Priv("USER L"), Is.EqualTo(0));
        Assert.That(IsLowPrivilege(), Is.True);
        Assert.That(User().IsAdmin, Is.False);
        Assert.That(UserLoginStatus(), Is.EqualTo(0), "L is Level 3 low privilege, not a lock");
    }

    [Test]
    public void ExtensionLetters_KeepTheLevel3Meanings()
    {
        _harness.LoginAsSyst();

        Assert.That(Priv("USER +S"), Is.EqualTo(0));
        Assert.That(User().IsAdmin, Is.True);
        Assert.That(Priv("USER -S"), Is.EqualTo(0));
        Assert.That(User().IsAdmin, Is.False);

        Assert.That(Priv("USER +L"), Is.EqualTo(0));
        Assert.That(IsLowPrivilege(), Is.True);
        Assert.That(UserLoginStatus(), Is.EqualTo(0), "+L is low privilege, not a lock");
        Assert.That(Priv("USER -L"), Is.EqualTo(0));
        Assert.That(IsLowPrivilege(), Is.False);

        Assert.That(Priv("USER S"), Is.EqualTo(0));
        Assert.That(Priv("USER U"), Is.EqualTo(0));
        Assert.That(User().IsAdmin, Is.False);
        Assert.That(IsLowPrivilege(), Is.False);
    }

    [Test]
    public void OtherLetters_Are8C_AndNoLetterIsANormalUser()
    {
        _harness.LoginAsSyst();

        Assert.That(Priv("USER N"), Is.EqualTo(FileServerErrors.BadPrivilegeLetter));
        Assert.That(Priv("USER +"), Is.EqualTo(FileServerErrors.BadPrivilegeLetter));
        Assert.That(Priv("USER SX"), Is.EqualTo(FileServerErrors.BadCommand));
        Assert.That(Priv("USER S"), Is.EqualTo(0));
        Assert.That(Priv("USER"), Is.EqualTo(0));
        Assert.That(User().IsAdmin, Is.False);
    }

    [Test]
    public void ALockSetInTheUserStore_RefusesLogin_AndPrivLeavesIt()
    {
        RetroUser user = User();
        user.Metadata[EconetMetadataKeys.Locked] = "true";
        _harness.IdentityProvider.UpdateUserAsync(user).AsTask().GetAwaiter().GetResult();
        _harness.LoginAsSyst();

        Assert.That(UserLoginStatus(), Is.EqualTo(FileServerErrors.WrongPassword));
        Assert.That(Priv("USER U"), Is.EqualTo(0));
        Assert.That(UserLoginStatus(), Is.EqualTo(FileServerErrors.WrongPassword), "Level 3 has no lock, so *PRIV does not touch it");
    }

    [Test]
    public void Function31ThenFunction30_StoreAndReadTheRealSpace()
    {
        _harness.LoginAsSyst();

        Assert.That(Status(_harness.Send(FileServerOpcodes.SetUserFreeSpace, [10, 0, 0, 0, (byte)'U', (byte)'S', (byte)'E', (byte)'R', 0x0D])), Is.EqualTo(0));
        EconetMessage reply = _harness.Send(FileServerOpcodes.UserFreeSpace, Encoding.ASCII.GetBytes("USER\r"));

        Assert.That(reply.Payload, Is.EqualTo(new byte[] { 0, 0, 10, 0, 0, 0 }));
    }

    [Test]
    public void SetHomeAndSetLib_ToAMissingFolder_AreD6()
    {
        _harness.LoginAsSyst();

        Assert.That(Status(_harness.HandleOsCli("SETHOME USER $.NOSUCH\r")), Is.EqualTo(FileServerErrors.NotFound));
        Assert.That(Status(_harness.HandleOsCli("SETLIB USER $.NOSUCH\r")), Is.EqualTo(FileServerErrors.NotFound));
    }
}
