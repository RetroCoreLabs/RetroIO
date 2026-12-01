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
using RetroIO.Security;
using RetroIO.Storage.Core;

namespace RetroIO.Tests.Econet;

/// <summary>
/// *NEWUSER, *REMUSER and *PRIV as Acorn's Level 3 file server has them.
/// </summary>
/// <remarks>
/// Level 3 1.33 source: NEWUSE, REMUSE, STPRIV and SETPW in Uade17A; ATNWUS, ATDLUS, ATSPRV and
/// CHKPRV in Uade0F/Uade0FA; CPSOPT in Uade17. Error numbers in Uade01, texts in ERRTAB (Uade20A).
/// </remarks>
[TestFixture]
[Category("Unit")]
public sealed class Level3UserCommandsTests
{
    private EconetFsTestHarness _harness = null!;

    [SetUp]
    public void SetUp()
    {
        _harness = new EconetFsTestHarness();
    }

    private static byte Status(EconetMessage reply) => reply.Payload[1];

    private static void AssertError(EconetMessage reply, byte code, string text)
    {
        Assert.That(reply.Payload[1], Is.EqualTo(code), "error number");
        Assert.That(Encoding.ASCII.GetString(reply.Payload, 2, reply.Payload.Length - 3), Is.EqualTo(text), "error text");
    }

    private RetroUser? Find(string name) =>
        _harness.IdentityProvider.GetUserByUsernameAsync(name).AsTask().GetAwaiter().GetResult();

    private void Relogin(string who)
    {
        _harness.HandleOsCli("BYE\r");
        Assert.That(Status(_harness.HandleOsCli("I AM " + who + " \r")), Is.EqualTo(0), "login as " + who);
    }

    [Test]
    public void NewUser_AddsAUserWithAnEmptyPassword_ToTheUserStore()
    {
        _harness.LoginAsSyst();

        Assert.That(Status(_harness.HandleOsCli("NEWUSER NEWBIE\r")), Is.EqualTo(0));

        RetroUser? user = Find("NEWBIE");
        Assert.That(user, Is.Not.Null, "the user is in the shared user store");
        Assert.That(user!.EffectiveAllowEconet, Is.True);
        Relogin("NEWBIE");
    }

    [Test]
    public void NewUser_MakesNoHomeFolder()
    {
        _harness.LoginAsSyst();

        _harness.HandleOsCli("NEWUSER NEWBIE\r");

        Assert.That(_harness.FileSystem.DirectoryExists(SystemSecurityContext.Instance, "/econet-root/0RetroFS/NEWBIE"), Is.False);
    }

    [Test]
    public void NewUser_ForANameThatExists_IsB1_AlreadyAUser()
    {
        _harness.LoginAsSyst();

        AssertError(_harness.HandleOsCli("NEWUSER USER\r"), 0xB1, "Already a user");
    }

    [Test]
    public void NewUser_WithANameLevel3DoesNotAllow_IsAC_BadUserName()
    {
        _harness.LoginAsSyst();

        // ATNWUS: the first character a letter, then letters and digits, at most 10, one "." between two parts.
        AssertError(_harness.HandleOsCli("NEWUSER 1BAD\r"), 0xAC, "Bad user name");
        AssertError(_harness.HandleOsCli("NEWUSER ELEVENCHARS\r"), 0xAC, "Bad user name");
        AssertError(_harness.HandleOsCli("NEWUSER A.B.C\r"), 0xAC, "Bad user name");
        Assert.That(Status(_harness.HandleOsCli("NEWUSER GROUP.MEMBER\r")), Is.EqualTo(0), "a group name is allowed");
    }

    [Test]
    public void NewUser_ByANonSystemUser_IsBA_InsufficientPrivilege()
    {
        _harness.LoginAsUser();

        AssertError(_harness.HandleOsCli("NEWUSER NEWBIE\r"), 0xBA, "Insufficient privilege");
        Assert.That(Find("NEWBIE"), Is.Null);
    }

    [Test]
    public void RemUser_RemovesTheUser_FromTheUserStore()
    {
        _harness.LoginAsSyst();
        _harness.HandleOsCli("NEWUSER NEWBIE\r");

        Assert.That(Status(_harness.HandleOsCli("REMUSER NEWBIE\r")), Is.EqualTo(0));

        Assert.That(Find("NEWBIE"), Is.Null);
        _harness.HandleOsCli("BYE\r");
        AssertError(_harness.HandleOsCli("I AM NEWBIE \r"), 0xBC, "User not known");
    }

    [Test]
    public void RemUser_OfAnUnknownUser_IsBC_UserNotKnown()
    {
        _harness.LoginAsSyst();

        AssertError(_harness.HandleOsCli("REMUSER NOBODY\r"), 0xBC, "User not known");
    }

    [Test]
    public void RemUser_ByANonSystemUser_IsBA()
    {
        _harness.LoginAsUser();

        AssertError(_harness.HandleOsCli("REMUSER SYST\r"), 0xBA, "Insufficient privilege");
    }

    [Test]
    public void Priv_L_IsLowPrivilege_TheUserLogsInButMayNotChangeThePasswordOrBootOption()
    {
        _harness.LoginAsSyst();
        Assert.That(Status(_harness.HandleOsCli("PRIV USER L\r")), Is.EqualTo(0));

        Relogin("USER");

        AssertError(_harness.HandleOsCli("PASS \"\" NEW\r"), 0xBA, "Insufficient privilege");
        AssertError(_harness.Send(FileServerOpcodes.SetBootOpt, new byte[] { 2 }), 0xBA, "Insufficient privilege");
    }

    [Test]
    public void Priv_WithNoLetter_MakesANormalUser_WhoMayChangeThePasswordAgain()
    {
        _harness.LoginAsSyst();
        _harness.HandleOsCli("PRIV USER L\r");
        Assert.That(Status(_harness.HandleOsCli("PRIV USER\r")), Is.EqualTo(0));

        Relogin("USER");

        Assert.That(Status(_harness.Send(FileServerOpcodes.SetBootOpt, new byte[] { 2 })), Is.EqualTo(0));
    }

    [Test]
    public void Priv_S_MakesASystemUser()
    {
        _harness.LoginAsSyst();
        Assert.That(Status(_harness.HandleOsCli("PRIV USER S\r")), Is.EqualTo(0));

        Relogin("USER");

        Assert.That(Status(_harness.HandleOsCli("NEWUSER NEWBIE\r")), Is.EqualTo(0));
    }

    [Test]
    public void Priv_WithAnotherLetter_Is8C_BadPrivilegeLetter()
    {
        _harness.LoginAsSyst();

        AssertError(_harness.HandleOsCli("PRIV USER X\r"), 0x8C, "Bad privilege letter");
        // U, +S, +L, -S and -L are RetroSrv extension letters (Level3PrivAndExtensionTests).
        AssertError(_harness.HandleOsCli("PRIV USER N\r"), 0x8C, "Bad privilege letter");
    }

    [Test]
    public void Priv_ByANonSystemUser_IsBA()
    {
        _harness.LoginAsUser();

        AssertError(_harness.HandleOsCli("PRIV USER S\r"), 0xBA, "Insufficient privilege");
    }

    [Test]
    public void Priv_LeavesTheAccountLockAlone()
    {
        // Level 3 has no account lock, so its *PRIV neither sets nor clears it. The lock is the Pi
        // Econet Bridge dialect's *PRIV L, or the management API's EconetLocked field.
        RetroUser user = Find("USER")!;
        user.Metadata[EconetMetadataKeys.Locked] = "true";
        _harness.IdentityProvider.UpdateUserAsync(user).AsTask().GetAwaiter().GetResult();
        _harness.LoginAsSyst();

        Assert.That(Status(_harness.HandleOsCli("PRIV USER\r")), Is.EqualTo(0));

        Assert.That(Find("USER")!.Metadata[EconetMetadataKeys.Locked], Is.EqualTo("true"));
    }
}
