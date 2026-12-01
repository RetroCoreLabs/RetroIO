//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Text;
using NUnit.Framework;
using RetroIO.Protocols.Econet.FileServer.Configuration;
using RetroIO.Protocols.Econet.Protocol.FileServer;

namespace RetroIO.Tests.Econet;

/// <summary>
/// Function 0x60, remote management, a RetroSrv extension behind the RemoteManagement setting
/// (Ronny, 2026-12-01): off by default, answered as Level 3 answers a function it does not have
/// (COERRA 0x85, checked against FCMAX before the login); on, every sub-code needs a system user.
/// </summary>
[TestFixture]
[Category("Unit")]
public sealed class RemoteManagementTests
{
    private EconetFsTestHarness _harness = null!;

    [SetUp]
    public void SetUp()
    {
        _harness = new EconetFsTestHarness();
    }

    private byte[] Call(params byte[] parameters) => _harness.Send(FileServerOpcodes.RemoteManagement, parameters).Payload;

    private static string Text(byte[] reply) => Encoding.ASCII.GetString(reply, 2, reply.Length - 3);

    [Test]
    public void TheSetting_IsOffByDefault()
    {
        Assert.That(new FileServerConfiguration().RemoteManagement, Is.False);
    }

    [Test]
    public void Off_EverySubCode_Is85_EvenForTheSystemUser()
    {
        _harness.LoginAsSyst();

        for (int sub = 0; sub < 32; sub++)
        {
            byte[] reply = Call((byte)sub);
            Assert.That(reply[1], Is.EqualTo(FileServerErrors.InvalidFunction), "sub-code " + sub);
            Assert.That(Text(reply), Is.EqualTo("F.S. Error 85"));
        }

        Assert.That(_harness.Sessions.GetActiveSessionCount(), Is.EqualTo(1), "sub-code 19 did not log anyone off");
    }

    [Test]
    public void Off_WithoutALogin_Is85_NotWhoAreYou()
    {
        Assert.That(Call(0)[1], Is.EqualTo(FileServerErrors.InvalidFunction));
    }

    [Test]
    public void On_WithoutALogin_IsWhoAreYou()
    {
        _harness.Configuration.RemoteManagement = true;

        Assert.That(Call(0)[1], Is.EqualTo(FileServerErrors.WhoAreYou));
    }

    [Test]
    public void On_EverySubCode_NeedsASystemUser_ZeroToFifteenToo()
    {
        _harness.Configuration.RemoteManagement = true;
        _harness.LoginAsUser();

        for (int sub = 0; sub < 32; sub++)
        {
            byte[] reply = Call((byte)sub);
            Assert.That(reply[1], Is.EqualTo(FileServerErrors.InsufficientPrivilege), "sub-code " + sub);
            Assert.That(Text(reply), Is.EqualTo("Insufficient privilege"));
        }
    }

    [Test]
    public void On_SubCode0_GivesTheRetroSrvVersion()
    {
        _harness.Configuration.RemoteManagement = true;
        _harness.LoginAsSyst();

        byte[] reply = Call(0);

        Assert.That(reply[1], Is.EqualTo(0));
        Assert.That(Text(reply), Is.EqualTo("RetroSrv 1.0"));
    }

    [Test]
    public void On_SubCode1_ShutDownThePi_DoesNothing()
    {
        _harness.Configuration.RemoteManagement = true;
        _harness.LoginAsSyst();

        Assert.That(Call(1), Is.EqualTo(new byte[] { 0, 0 }));
        Assert.That(_harness.Sessions.GetActiveSessionCount(), Is.EqualTo(1));
    }
}
