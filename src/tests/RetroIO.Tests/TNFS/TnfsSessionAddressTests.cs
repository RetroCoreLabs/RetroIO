//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using RetroIO.Protocols.Tnfs.Protocol;
using RetroIO.Protocols.Tnfs.Server;
using RetroIO.Protocols.Tnfs.Server.Handlers;

namespace RetroIO.Tests.TNFS;

/// <summary>
/// A session is tied to the IP address that mounted it, and not to the UDP port. The reference daemon tnfsd does
/// the same (datagram.c compares only the address), and the FujiNet client opens a new socket for every request,
/// so its source port can change between requests.
/// </summary>
[TestFixture]
[Category("TNFS")]
public class TnfsSessionAddressTests
{
    private MockFileSystemBackend _mockFS = null!;

    [SetUp]
    public void Setup()
    {
        _mockFS = new MockFileSystemBackend();
        _mockFS.AddDirectory("/tmp/tnfs");
        _mockFS.AddFile("/tmp/tnfs/a.bin", new byte[10]);
    }

    /// <summary>
    /// A request with a valid session number from another IP address gets the bad-session error.
    /// </summary>
    [Test]
    public void ValidSessionNumber_FromAnotherAddress_GetsBadSession()
    {
        using SessionManager manager = new SessionManager(NullLogger<SessionManager>.Instance);
        FileCommandHandler files = new FileCommandHandler(manager, NullLogger<FileCommandHandler>.Instance, _mockFS);
        TnfsSession session = manager.CreateSession(IPAddress.Parse("10.0.0.1"), "/tmp/tnfs");

        TnfsMessage reply = files.HandleStat(BuildStat(session.SessionId, IPAddress.Parse("10.0.0.2"), 5000));

        Assert.That((TnfsReturnCode)reply.Header.Status, Is.EqualTo(TnfsReturnCode.EBADSESSION));
    }

    /// <summary>
    /// The same address from another UDP port is the same client and is served.
    /// </summary>
    [Test]
    public void ValidSessionNumber_FromSameAddressOtherPort_IsServed()
    {
        using SessionManager manager = new SessionManager(NullLogger<SessionManager>.Instance);
        FileCommandHandler files = new FileCommandHandler(manager, NullLogger<FileCommandHandler>.Instance, _mockFS);
        TnfsSession session = manager.CreateSession(IPAddress.Parse("10.0.0.1"), "/tmp/tnfs");

        TnfsMessage first = files.HandleStat(BuildStat(session.SessionId, IPAddress.Parse("10.0.0.1"), 5000));
        TnfsMessage second = files.HandleStat(BuildStat(session.SessionId, IPAddress.Parse("10.0.0.1"), 5001));

        Assert.That((TnfsReturnCode)first.Header.Status, Is.EqualTo(TnfsReturnCode.SUCCESS), "first port");
        Assert.That((TnfsReturnCode)second.Header.Status, Is.EqualTo(TnfsReturnCode.SUCCESS), "second port");
    }

    private static TnfsMessage BuildStat(ushort sessionId, IPAddress from, int port)
    {
        byte[] name = Encoding.ASCII.GetBytes("/a.bin");
        byte[] packet = new byte[4 + name.Length + 1];
        BitConverter.GetBytes(sessionId).CopyTo(packet, 0);
        packet[2] = 0x00;
        packet[3] = TnfsConstants.TNFS_STAT;
        name.CopyTo(packet, 4);
        return TnfsMessage.ParseRequest(packet, from, port);
    }
}
