//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Collections.Generic;
using System.IO;
using System.Text;
using NUnit.Framework;
using RetroIO.Protocols.Econet.FileServer.Bulk;
using RetroIO.Protocols.Econet.FileServer.Handles;
using RetroIO.Protocols.Econet.Protocol.FileServer;

namespace RetroIO.Tests.Econet;

/// <summary>
/// A log-off ends more than the session: the station's open files are closed and its bulk
/// transfers released, the same teardown as *BYE. *FLOG and function 0x60 sub-code 20 both go
/// through EconetLogOff, and each is checked here (the admin tool's endpoint is checked in the
/// Management.Api tests).
/// </summary>
[TestFixture]
[Category("Unit")]
public sealed class EconetLogOffTeardownTests
{
    private const byte TargetNet = 1;
    private const byte TargetStation = 20;

    private EconetFsTestHarness _harness = null!;
    private string _file = string.Empty;
    private FileStream _stream = null!;
    private byte _handle;

    [SetUp]
    public void SetUp()
    {
        _harness = new EconetFsTestHarness();
        _harness.LoginAsSyst();

        // A second station, logged in, with one open file and one load in progress.
        Assert.That(_harness.Sessions.TryLogin(TargetNet, TargetStation, "USER", string.Empty, out _, out _, out _), Is.True);
        _file = Path.Combine(Path.GetTempPath(), "retroio-econet-logoff-" + System.Guid.NewGuid().ToString("N"));
        _stream = new FileStream(_file, FileMode.Create, FileAccess.ReadWrite);
        _handle = _harness.Context.Handles.AllocateHandle(TargetNet, TargetStation, manyHandles: false);
        Assert.That(_harness.Context.Handles.TryOpen(_handle, "/econet-root/x", _stream, false, TargetNet, TargetStation, out OpenFileHandle _), Is.True);
        _harness.Context.BulkTransfers.RegisterLoadTransfer(new OutboundLoadTransfer
        {
            ClientNet = TargetNet,
            ClientStation = TargetStation,
            DataPort = 0x91,
            ReplyPort = 0x90,
            TriggerSequence = 0,
            Queue = new Queue<BulkPacket>(),
        });
    }

    [TearDown]
    public void TearDown()
    {
        _stream.Dispose();
        File.Delete(_file);
    }

    private void AssertTornDown()
    {
        Assert.That(_harness.Sessions.IsLoggedIn(TargetNet, TargetStation), Is.False, "session");
        Assert.That(_harness.Context.Handles.Get(TargetNet, TargetStation, _handle), Is.Null, "open file still listed");
        Assert.That(_stream.CanRead, Is.False, "open file stream still open");
        Assert.That(_harness.Context.BulkTransfers.GetLoadTransfer(TargetNet, TargetStation), Is.Null, "load transfer");
        Assert.That(_harness.Sessions.IsLoggedIn(1, 1), Is.True, "the caller stays logged in");
    }

    [Test]
    public void Flog_ClosesTheStationsFiles_AndReleasesItsTransfers()
    {
        byte[] reply = _harness.HandleOsCli("FLOG 1.20\r").Payload;

        Assert.That(reply[1], Is.EqualTo(0));
        AssertTornDown();
    }

    [Test]
    public void RemoteManagementSubCode20_ClosesTheStationsFiles_AndReleasesItsTransfers()
    {
        _harness.Configuration.RemoteManagement = true;

        byte[] reply = _harness.Send(FileServerOpcodes.RemoteManagement, [20, 2, TargetNet, TargetStation]).Payload;

        Assert.That(reply[1], Is.EqualTo(0), Encoding.ASCII.GetString(reply));
        AssertTornDown();
    }
}
