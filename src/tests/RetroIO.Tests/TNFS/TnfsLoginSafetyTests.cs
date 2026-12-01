//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using RetroIO.Identity;
using RetroIO.Protocols.Tnfs.Protocol;
using RetroIO.Protocols.Tnfs.Server;
using RetroIO.Protocols.Tnfs.Server.Handlers;
using RetroIO.Server.Core.FileSystem;

namespace RetroIO.Tests.TNFS;

/// <summary>
/// The safer TNFS logins Ronny decided on 2026-12-01 (PLAN item 3b). TNFS sends the user name and
/// password as plain text, so a login by name is checked only against the user's own TNFS password,
/// never the main one. The server and each user can be limited to address ranges, and a mount with no
/// user name is read-only, or refused when the server says so. Every refusal is EACCES (0x09,
/// "Permission denied" in the return code table of tnfs-protocol.md).
/// </summary>
/// <remarks>
/// The handler is connected to a real user store (JsonRetroIDP) the same way the server connects it
/// (TnfsServerExtensions.UseUserStore). The passwords here are made-up test words.
/// </remarks>
[TestFixture]
[Category("TNFS")]
[Category("Authentication")]
public class TnfsLoginSafetyTests
{
    private const string MainWord = "main-test-word";
    private const string TnfsWord = "tnfs-test-word";

    private static readonly IPAddress HomeAddress = IPAddress.Parse("192.168.1.20");
    private static readonly IPAddress FarAddress = IPAddress.Parse("203.0.113.9");

    private string _root = string.Empty;
    private string _store = string.Empty;
    private JsonRetroIDP? _idp;
    private SessionManager? _sessions;
    private SessionCommandHandler? _mount;
    private FileCommandHandler? _files;
    private DirectoryCommandHandler? _folders;

    [SetUp]
    public void SetUp()
    {
        string baseFolder = Path.Combine(Path.GetTempPath(), "tnfs-login-" + Guid.NewGuid().ToString("N"));
        _root = Path.Combine(baseFolder, "root");
        _store = Path.Combine(baseFolder, "store");
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_store);
        File.WriteAllText(Path.Combine(_root, "readme.txt"), "hello");

        _idp = new JsonRetroIDP(Path.Combine(_store, "users.json"), Path.Combine(_store, "groups.json"));
        _sessions = new SessionManager(NullLogger<SessionManager>.Instance, TimeSpan.FromMinutes(10), maxSessionsPerIP: 8);
        LocalFileSystemBackend backend = new LocalFileSystemBackend();
        _mount = new SessionCommandHandler(_sessions, NullLogger<SessionCommandHandler>.Instance, _root, backend);
        _files = new FileCommandHandler(_sessions, NullLogger<FileCommandHandler>.Instance, backend);
        _folders = new DirectoryCommandHandler(_sessions, NullLogger<DirectoryCommandHandler>.Instance, backend);
        TnfsServerExtensions.UseUserStore(_mount, new RetroIDPAuthenticationProvider(_idp));
    }

    [TearDown]
    public void TearDown()
    {
        _sessions?.Dispose();
        _idp?.Dispose();
        string baseFolder = Path.GetDirectoryName(_root)!;
        if (Directory.Exists(baseFolder))
        {
            Directory.Delete(baseFolder, true);
        }
    }

    /// <summary>
    /// The TNFS password logs in, and the main password of the same user is refused over TNFS.
    /// </summary>
    [Test]
    public void TheTnfsPassword_LogsIn_AndTheMainPasswordIsRefused()
    {
        Guid id = MakeUser("alice", TnfsWord, null);

        TnfsMessage good = _mount!.HandleMount(Mount("alice", TnfsWord, HomeAddress));
        Assert.That(good.Header.Status, Is.EqualTo((byte)TnfsReturnCode.SUCCESS));
        TnfsSession? session = _sessions!.FindSession(good.Header.SessionId);
        Assert.That(session, Is.Not.Null);
        Assert.That(session!.UserId, Is.EqualTo(id));
        Assert.That(session.IsReadOnly, Is.False);

        TnfsMessage main = _mount.HandleMount(Mount("alice", MainWord, HomeAddress));
        Assert.That(main.Header.Status, Is.EqualTo((byte)TnfsReturnCode.EACCES));
    }

    /// <summary>
    /// A user with no TNFS password cannot log in over TNFS by name, not even with the main password.
    /// </summary>
    [Test]
    public void AUserWithNoTnfsPassword_IsRefused()
    {
        MakeUser("bob", null, null);

        TnfsMessage reply = _mount!.HandleMount(Mount("bob", MainWord, HomeAddress));

        Assert.That(reply.Header.Status, Is.EqualTo((byte)TnfsReturnCode.EACCES));
    }

    /// <summary>
    /// A name with no password is refused, rather than let in as anonymous as before.
    /// </summary>
    [Test]
    public void ANameWithNoPassword_IsRefused()
    {
        MakeUser("carol", TnfsWord, null);

        TnfsMessage reply = _mount!.HandleMount(Mount("carol", string.Empty, HomeAddress));

        Assert.That(reply.Header.Status, Is.EqualTo((byte)TnfsReturnCode.EACCES));
    }

    /// <summary>
    /// An address outside the server's ranges is refused, for a user and for anonymous; one inside is let in.
    /// </summary>
    [Test]
    public void AnAddressOutsideTheServersRanges_IsRefused()
    {
        MakeUser("dave", TnfsWord, null);
        _mount!.AllowedAddresses = new[] { "192.168.1.0/24", "fd00::/8" };

        Assert.That(_mount.HandleMount(Mount("dave", TnfsWord, FarAddress)).Header.Status, Is.EqualTo((byte)TnfsReturnCode.EACCES));
        Assert.That(_mount.HandleMount(Mount(string.Empty, string.Empty, FarAddress)).Header.Status, Is.EqualTo((byte)TnfsReturnCode.EACCES));
        Assert.That(_mount.HandleMount(Mount("dave", TnfsWord, HomeAddress)).Header.Status, Is.EqualTo((byte)TnfsReturnCode.SUCCESS));
        // An IPv4 client seen through an IPv6 socket is checked as its IPv4 address.
        Assert.That(_mount.HandleMount(Mount("dave", TnfsWord, HomeAddress.MapToIPv6())).Header.Status, Is.EqualTo((byte)TnfsReturnCode.SUCCESS));
        Assert.That(_mount.HandleMount(Mount("dave", TnfsWord, IPAddress.Parse("fd00::5"))).Header.Status, Is.EqualTo((byte)TnfsReturnCode.SUCCESS));
    }

    /// <summary>
    /// An address outside the user's own ranges is refused even with the right TNFS password.
    /// </summary>
    [Test]
    public void AnAddressOutsideTheUsersRanges_IsRefused()
    {
        MakeUser("erin", TnfsWord, new List<string> { "192.168.1.0/24" });

        Assert.That(_mount!.HandleMount(Mount("erin", TnfsWord, FarAddress)).Header.Status, Is.EqualTo((byte)TnfsReturnCode.EACCES));
        Assert.That(_mount.HandleMount(Mount("erin", TnfsWord, HomeAddress)).Header.Status, Is.EqualTo((byte)TnfsReturnCode.SUCCESS));
    }

    /// <summary>
    /// With anonymous mounts switched off, a mount with no user name is refused.
    /// </summary>
    [Test]
    public void Anonymous_IsRefused_WhenSwitchedOff()
    {
        _mount!.AllowAnonymous = false;

        TnfsMessage reply = _mount.HandleMount(Mount(string.Empty, string.Empty, HomeAddress));

        Assert.That(reply.Header.Status, Is.EqualTo((byte)TnfsReturnCode.EACCES));
    }

    /// <summary>
    /// An anonymous session may list and read, and every change is refused with EACCES.
    /// </summary>
    [Test]
    public void Anonymous_MayRead_AndEveryWriteIsRefused()
    {
        Assert.That(_mount!.AllowAnonymous, Is.True, "anonymous mounts are allowed by default");
        TnfsMessage mounted = _mount.HandleMount(Mount(string.Empty, string.Empty, HomeAddress));
        Assert.That(mounted.Header.Status, Is.EqualTo((byte)TnfsReturnCode.SUCCESS));
        ushort session = mounted.Header.SessionId;

        // Reading works.
        Assert.That(_files!.HandleOpen(Open(session, TnfsConstants.TNFS_O_RDONLY, "/readme.txt")).Header.Status, Is.EqualTo((byte)TnfsReturnCode.SUCCESS));
        Assert.That(_folders!.HandleOpenDir(Command(session, TnfsConstants.TNFS_OPENDIR, Names("/"))).Header.Status, Is.EqualTo((byte)TnfsReturnCode.SUCCESS));

        // Every change is refused.
        byte eacces = (byte)TnfsReturnCode.EACCES;
        Assert.That(_files.HandleOpen(Open(session, TnfsConstants.TNFS_O_WRONLY | TnfsConstants.TNFS_O_CREAT, "/new.txt")).Header.Status, Is.EqualTo(eacces));
        Assert.That(_files.HandleOpen(Open(session, TnfsConstants.TNFS_O_RDWR, "/readme.txt")).Header.Status, Is.EqualTo(eacces));
        Assert.That(_files.HandleOpen(Open(session, TnfsConstants.TNFS_O_RDONLY | TnfsConstants.TNFS_O_TRUNC, "/readme.txt")).Header.Status, Is.EqualTo(eacces));
        Assert.That(_files.HandleWrite(Command(session, TnfsConstants.TNFS_WRITE, new byte[] { 0, 1, 0, 0x41 })).Header.Status, Is.EqualTo(eacces));
        Assert.That(_files.HandleUnlink(Command(session, TnfsConstants.TNFS_UNLINK, Names("/readme.txt"))).Header.Status, Is.EqualTo(eacces));
        Assert.That(_files.HandleRename(Command(session, TnfsConstants.TNFS_RENAME, Names("/readme.txt", "/moved.txt"))).Header.Status, Is.EqualTo(eacces));
        Assert.That(_folders.HandleMkDir(Command(session, TnfsConstants.TNFS_MKDIR, Names("/newdir"))).Header.Status, Is.EqualTo(eacces));
        Assert.That(_folders.HandleRmDir(Command(session, TnfsConstants.TNFS_RMDIR, Names("/"))).Header.Status, Is.EqualTo(eacces));

        // Close the session's open file before looking at the folder.
        _sessions!.RemoveSession(session);
        Assert.That(File.Exists(Path.Combine(_root, "readme.txt")), Is.True);
        Assert.That(File.ReadAllText(Path.Combine(_root, "readme.txt")), Is.EqualTo("hello"));
        Assert.That(File.Exists(Path.Combine(_root, "new.txt")), Is.False);
        Assert.That(Directory.Exists(Path.Combine(_root, "newdir")), Is.False);
    }

    /// <summary>
    /// A logged-in user may still write.
    /// </summary>
    [Test]
    public void ALoggedInUser_MayWrite()
    {
        MakeUser("frank", TnfsWord, null);
        ushort session = _mount!.HandleMount(Mount("frank", TnfsWord, HomeAddress)).Header.SessionId;

        TnfsMessage reply = _folders!.HandleMkDir(Command(session, TnfsConstants.TNFS_MKDIR, Names("/newdir")));

        Assert.That(reply.Header.Status, Is.EqualTo((byte)TnfsReturnCode.SUCCESS));
        Assert.That(Directory.Exists(Path.Combine(_root, "newdir")), Is.True);
    }

    private Guid MakeUser(string name, string? tnfsPassword, List<string>? ranges)
    {
        Guid id = Guid.NewGuid();
        RetroUser user = new RetroUser { UserId = id, Username = name, DisplayName = name, IsActive = true, AllowTnfs = true };
        if (ranges != null)
        {
            user.TnfsAllowedAddresses = ranges;
        }

        _idp!.CreateUserAsync(user).GetAwaiter().GetResult();
        _idp.SetPasswordAsync(id, MainWord).GetAwaiter().GetResult();
        if (tnfsPassword != null)
        {
            _idp.SetTnfsPasswordAsync(id, tnfsPassword).GetAwaiter().GetResult();
        }

        return id;
    }

    private static TnfsMessage Mount(string user, string password, IPAddress from)
    {
        List<byte> data = new List<byte> { (byte)TnfsConstants.PROTOVERSION_LSB, (byte)TnfsConstants.PROTOVERSION_MSB };
        data.AddRange(Names("/", user, password));
        return Build(0, TnfsConstants.TNFS_MOUNT, data.ToArray(), from);
    }

    private static TnfsMessage Open(ushort session, int flags, string path)
    {
        List<byte> data = new List<byte> { (byte)(flags & 0xFF), (byte)(flags >> 8), 0xA4, 0x01 };
        data.AddRange(Names(path));
        return Build(session, TnfsConstants.TNFS_OPEN, data.ToArray(), HomeAddress);
    }

    private static TnfsMessage Command(ushort session, byte command, byte[] data)
    {
        return Build(session, command, data, HomeAddress);
    }

    private static byte[] Names(params string[] names)
    {
        List<byte> bytes = new List<byte>();
        for (int i = 0; i < names.Length; i++)
        {
            bytes.AddRange(Encoding.ASCII.GetBytes(names[i]));
            bytes.Add(0);
        }

        return bytes.ToArray();
    }

    private static TnfsMessage Build(ushort session, byte command, byte[] data, IPAddress from)
    {
        byte[] packet = new byte[4 + data.Length];
        packet[0] = (byte)(session & 0xFF);
        packet[1] = (byte)(session >> 8);
        packet[2] = 1;
        packet[3] = command;
        data.CopyTo(packet, 4);
        return TnfsMessage.ParseRequest(packet, from, 16384);
    }
}
