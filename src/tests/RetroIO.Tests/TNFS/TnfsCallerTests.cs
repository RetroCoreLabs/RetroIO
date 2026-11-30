//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using RetroIO.Protocols.Tnfs.Protocol;
using RetroIO.Protocols.Tnfs.Server;
using RetroIO.Protocols.Tnfs.Server.Handlers;
using RetroIO.Storage.Core;
using RetroIO.Tests.Econet;

namespace RetroIO.Tests.TNFS;

/// <summary>
/// Tests that the TNFS server passes the user of the session with every call to the storage: the
/// mounted user with its ID, name and groups, or the anonymous context when the client gave no user.
/// </summary>
[TestFixture]
[Category("TNFS")]
public class TnfsCallerTests
{
    private RecordingFileSystemBackend _backend = null!;
    private SessionManager _sessions = null!;
    private SessionCommandHandler _mount = null!;
    private DirectoryCommandHandler _dirs = null!;

    [SetUp]
    public void SetUp()
    {
        MockFileSystemBackend inner = new MockFileSystemBackend();
        inner.AddDirectory("/srv");
        inner.AddDirectory("/srv/games");
        _backend = new RecordingFileSystemBackend(inner);
        _sessions = new SessionManager(NullLogger<SessionManager>.Instance, TimeSpan.FromMinutes(10), maxSessionsPerIP: 8);
        _mount = new SessionCommandHandler(_sessions, NullLogger<SessionCommandHandler>.Instance, "/srv", _backend);
        _dirs = new DirectoryCommandHandler(_sessions, NullLogger<DirectoryCommandHandler>.Instance, _backend);
    }

    [TearDown]
    public void TearDown()
    {
        _sessions.Dispose();
    }

    [Test]
    public void MountedUser_IsPassedWithEveryStorageCall()
    {
        Guid userId = Guid.NewGuid();
        string group = Guid.NewGuid().ToString("D");
        _mount.OnAuthenticationRequest += request =>
            TnfsAuthenticationResponse.Success(userId, "bob", false, new[] { group });

        TnfsMessage mounted = _mount.HandleMount(TnfsTestPackets.Mount("bob", "secret"));
        Assert.That(mounted.Header.Status, Is.EqualTo((byte)TnfsReturnCode.SUCCESS));
        TnfsMessage opened = _dirs.HandleOpenDir(TnfsTestPackets.OpenDir(mounted.Header.SessionId, "/games"));
        Assert.That(opened.Header.Status, Is.EqualTo((byte)TnfsReturnCode.SUCCESS));

        Assert.That(_backend.Callers.Count, Is.GreaterThan(1), "the mount and the open both reach the storage");
        for (int i = 0; i < _backend.Callers.Count; i++)
        {
            ISecurityContext caller = _backend.Callers[i];
            Assert.That(caller.UserId, Is.EqualTo(userId.ToString("D")), "call " + i);
            Assert.That(caller.UserDisplayName, Is.EqualTo("bob"), "call " + i);
            Assert.That(caller.Groups, Is.EqualTo(new[] { group }), "call " + i);
        }

        // One context per session: the same object every time.
        Assert.That(_backend.Callers[_backend.Callers.Count - 1], Is.SameAs(_sessions.FindSession(mounted.Header.SessionId)!.Caller));
    }

    [Test]
    public void NoUser_IsPassedAsTheAnonymousContext()
    {
        TnfsMessage mounted = _mount.HandleMount(TnfsTestPackets.Mount(string.Empty, string.Empty));
        Assert.That(mounted.Header.Status, Is.EqualTo((byte)TnfsReturnCode.SUCCESS));
        _dirs.HandleOpenDir(TnfsTestPackets.OpenDir(mounted.Header.SessionId, "/games"));

        Assert.That(_backend.Callers.Count, Is.GreaterThan(1));
        for (int i = 0; i < _backend.Callers.Count; i++)
        {
            Assert.That(_backend.Callers[i], Is.SameAs(AnonymousSecurityContext.Instance), "call " + i);
        }
    }
}

/// <summary>
/// Builds TNFS request packets for tests.
/// </summary>
internal static class TnfsTestPackets
{
    /// <summary>
    /// Builds a MOUNT request.
    /// </summary>
    /// <param name="user">
    /// The user name, or empty for none.
    /// </param>
    /// <param name="password">
    /// The password, or empty for none.
    /// </param>
    /// <param name="mountPoint">
    /// The mount point.
    /// </param>
    /// <returns>
    /// The parsed request.
    /// </returns>
    public static TnfsMessage Mount(string user, string password, string mountPoint = "/")
    {
        List<byte> packet = new List<byte> { 0, 0, 0, TnfsConstants.TNFS_MOUNT };
        packet.Add((byte)TnfsConstants.PROTOVERSION_LSB);
        packet.Add((byte)TnfsConstants.PROTOVERSION_MSB);
        AddText(packet, mountPoint);
        AddText(packet, user);
        AddText(packet, password);
        return TnfsMessage.ParseRequest(packet.ToArray(), IPAddress.Loopback, 0);
    }

    /// <summary>
    /// Builds a request that carries one path: OPENDIR, STAT, MKDIR and the like.
    /// </summary>
    /// <param name="sessionId">
    /// The session.
    /// </param>
    /// <param name="command">
    /// The command byte.
    /// </param>
    /// <param name="path">
    /// The path.
    /// </param>
    /// <returns>
    /// The parsed request.
    /// </returns>
    public static TnfsMessage PathCommand(ushort sessionId, byte command, string path)
    {
        List<byte> packet = new List<byte>();
        packet.AddRange(BitConverter.GetBytes(sessionId));
        packet.Add(0x00);
        packet.Add(command);
        AddText(packet, path);
        return TnfsMessage.ParseRequest(packet.ToArray(), IPAddress.Loopback, 0);
    }

    /// <summary>
    /// Builds an OPENDIR request.
    /// </summary>
    /// <param name="sessionId">
    /// The session.
    /// </param>
    /// <param name="path">
    /// The folder to open.
    /// </param>
    /// <returns>
    /// The parsed request.
    /// </returns>
    public static TnfsMessage OpenDir(ushort sessionId, string path)
    {
        return PathCommand(sessionId, TnfsConstants.TNFS_OPENDIR, path);
    }

    /// <summary>
    /// Builds a READDIR request.
    /// </summary>
    /// <param name="sessionId">
    /// The session.
    /// </param>
    /// <param name="handle">
    /// The folder handle.
    /// </param>
    /// <returns>
    /// The parsed request.
    /// </returns>
    public static TnfsMessage ReadDir(ushort sessionId, byte handle)
    {
        List<byte> packet = new List<byte>();
        packet.AddRange(BitConverter.GetBytes(sessionId));
        packet.Add(0x00);
        packet.Add(TnfsConstants.TNFS_READDIR);
        packet.Add(handle);
        return TnfsMessage.ParseRequest(packet.ToArray(), IPAddress.Loopback, 0);
    }

    private static void AddText(List<byte> packet, string text)
    {
        packet.AddRange(Encoding.ASCII.GetBytes(text));
        packet.Add(0);
    }
}
