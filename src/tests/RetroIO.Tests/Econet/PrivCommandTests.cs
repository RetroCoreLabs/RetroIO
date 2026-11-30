//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using NUnit.Framework;
using RetroIO.Protocols.Econet.Protocol.FileServer;
using RetroIO.Protocols.Econet.Server;

namespace RetroIO.Tests.Econet;

/// <summary>
/// Covers <c>*PRIV</c> — a System user granting/revoking another user's System privilege. The effect is
/// proved through the login gate: a granted user reaches an admin-gated command's logic (past the
/// 0xBA gate); a revoked user is blocked again.
/// </summary>
[TestFixture]
[Category("Unit")]
public sealed class PrivCommandTests
{
    private EconetFsTestHarness _harness = null!;

    [SetUp]
    public void SetUp()
    {
        _harness = new EconetFsTestHarness();
    }

    private static byte Status(EconetMessage reply) => reply.Payload[1];

    // An admin-gated probe: non-admins get 0xBA before Execute; admins reach the logic and (for a
    // non-existent directory) get 0xD6 "Not found".
    private byte SetHomeProbeAsUser()
    {
        _harness.HandleOsCli("I AM USER \r");
        return Status(_harness.HandleOsCli("SETHOME $.NOSUCHDIR\r"));
    }

    [Test]
    public void Priv_WhenNotLoggedIn_ReturnsWhoAreYou()
    {
        Assert.That(Status(_harness.HandleOsCli("PRIV USER S\r")), Is.EqualTo(FileServerErrors.WhoAreYou));
    }

    [Test]
    public void Priv_AsNonAdmin_ReturnsInsufficientAccess()
    {
        _harness.LoginAsUser();

        Assert.That(Status(_harness.HandleOsCli("PRIV USER S\r")), Is.EqualTo(FileServerErrors.InsufficientPrivilege));
    }

    [Test]
    public void Priv_GrantSystem_TargetReachesAdminGatedLogic()
    {
        _harness.LoginAsSyst();
        Assert.That(Status(_harness.HandleOsCli("PRIV USER S\r")), Is.EqualTo(0), "granting System should succeed");

        // USER is now admin: SETHOME passes the System gate and fails only on the missing directory.
        Assert.That(SetHomeProbeAsUser(), Is.EqualTo(FileServerErrors.NotFound));
    }

    [Test]
    public void Priv_GrantThenNoLetter_TargetBlockedAgain()
    {
        _harness.LoginAsSyst();
        _harness.HandleOsCli("PRIV USER S\r");
        Assert.That(Status(_harness.HandleOsCli("PRIV USER\r")), Is.EqualTo(0), "no letter makes a normal user (Level 3 STPRIV)");

        // Back to non-admin: SETHOME is refused at the gate with Level 3's 0xBA.
        Assert.That(SetHomeProbeAsUser(), Is.EqualTo(FileServerErrors.InsufficientPrivilege));
    }

    [Test]
    public void Priv_UnknownUser_ReturnsUserNotKnown()
    {
        _harness.LoginAsSyst();

        Assert.That(Status(_harness.HandleOsCli("PRIV GHOST S\r")), Is.EqualTo((byte)0xBC));
    }

    [Test]
    public void Priv_L_DoesNotLockTheAccount()
    {
        _harness.LoginAsSyst();
        Assert.That(Status(_harness.HandleOsCli("PRIV USER L\r")), Is.EqualTo(0));

        // L is Level 3's low privilege, not a lock-out: the user still logs in.
        Assert.That(Status(_harness.HandleOsCli("I AM USER \r")), Is.EqualTo(0));
    }

    [Test]
    public void Priv_N_IsABadPrivilegeLetter()
    {
        _harness.LoginAsSyst();

        Assert.That(Status(_harness.HandleOsCli("PRIV USER N\r")), Is.EqualTo(FileServerErrors.BadPrivilegeLetter));
    }
}