//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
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
/// Tests the folders a storage shows at the top of a TNFS session: each user's home as <c>home</c>, the
/// public folder as <c>public</c>, the mapped folders, and the default user for a client without a user.
/// </summary>
[TestFixture]
[Category("TNFS")]
public class TnfsFolderTests
{
    private const string Root = "/srv";

    private MockFileSystemBackend _storage = null!;
    private RecordingFileSystemBackend _backend = null!;
    private SessionManager _sessions = null!;
    private DirectoryCommandHandler _dirs = null!;
    private FileCommandHandler _files = null!;

    [SetUp]
    public void SetUp()
    {
        _storage = new MockFileSystemBackend();
        _storage.AddDirectory(Root);
        _storage.AddDirectory(Root + "/users");
        _storage.AddDirectory(Root + "/users/alice");
        _storage.AddFile(Root + "/users/alice/alice.txt", Encoding.ASCII.GetBytes("a"));
        _storage.AddDirectory(Root + "/users/bob");
        _storage.AddFile(Root + "/users/bob/bob.txt", Encoding.ASCII.GetBytes("b"));
        _storage.AddDirectory(Root + "/users/guest");
        _storage.AddFile(Root + "/users/guest/guest.txt", Encoding.ASCII.GetBytes("g"));
        _storage.AddDirectory(Root + "/public");
        _storage.AddFile(Root + "/public/readme.txt", Encoding.ASCII.GetBytes("r"));
        _storage.AddDirectory(Root + "/shared");
        _storage.AddDirectory(Root + "/shared/games");
        _storage.AddFile(Root + "/shared/games/elite.dsk", Encoding.ASCII.GetBytes("e"));
        _storage.AddFile(Root + "/top.txt", Encoding.ASCII.GetBytes("t"));
        _backend = new RecordingFileSystemBackend(_storage);
        _sessions = new SessionManager(NullLogger<SessionManager>.Instance, TimeSpan.FromMinutes(10), maxSessionsPerIP: 8);
        _dirs = new DirectoryCommandHandler(_sessions, NullLogger<DirectoryCommandHandler>.Instance, _backend);
        _files = new FileCommandHandler(_sessions, NullLogger<FileCommandHandler>.Instance, _backend);
    }

    [TearDown]
    public void TearDown()
    {
        _sessions.Dispose();
    }

    private static StorageFolderSettings HomeAndPublic()
    {
        return new StorageFolderSettings { HomeFolderPattern = "users/{user}", PublicFolder = "public" };
    }

    private ushort Mount(StorageFolderSettings? folders, string user, string password = "secret", string mountPoint = "/")
    {
        SessionCommandHandler mount = new SessionCommandHandler(_sessions, NullLogger<SessionCommandHandler>.Instance, Root, _backend, folders);
        mount.OnAuthenticationRequest += request =>
            TnfsAuthenticationResponse.Success(Guid.NewGuid(), request.Username, false);
        TnfsMessage reply = mount.HandleMount(TnfsTestPackets.Mount(user, user.Length == 0 ? string.Empty : password, mountPoint));
        Assert.That(reply.Header.Status, Is.EqualTo((byte)TnfsReturnCode.SUCCESS), "mount");
        return reply.Header.SessionId;
    }

    private List<string> List(ushort session, string path)
    {
        TnfsMessage opened = _dirs.HandleOpenDir(TnfsTestPackets.OpenDir(session, path));
        Assert.That(opened.Header.Status, Is.EqualTo((byte)TnfsReturnCode.SUCCESS), "OPENDIR " + path);
        byte handle = opened.Data.Span[0];
        List<string> names = new List<string>();
        while (true)
        {
            TnfsMessage entry = _dirs.HandleReadDir(TnfsTestPackets.ReadDir(session, handle));
            if (entry.Header.Status != (byte)TnfsReturnCode.SUCCESS)
            {
                break;
            }

            ReadOnlySpan<byte> data = entry.Data.Span;
            names.Add(Encoding.ASCII.GetString(data.Slice(0, data.Length - 1)));
        }

        names.Sort(StringComparer.Ordinal);
        return names;
    }

    private byte Stat(ushort session, string path)
    {
        return _files.HandleStat(TnfsTestPackets.PathCommand(session, TnfsConstants.TNFS_STAT, path)).Header.Status;
    }

    [Test]
    public void TwoUsers_EachSeeTheirOwnHome_AndNotTheOther()
    {
        ushort alice = Mount(HomeAndPublic(), "alice");
        ushort bob = Mount(HomeAndPublic(), "bob");

        Assert.That(List(alice, "/"), Is.EqualTo(new[] { "home", "public" }));
        Assert.That(List(bob, "/"), Is.EqualTo(new[] { "home", "public" }));
        Assert.That(List(alice, "/home"), Is.EqualTo(new[] { "alice.txt" }));
        Assert.That(List(bob, "/home"), Is.EqualTo(new[] { "bob.txt" }));
        Assert.That(Stat(bob, "/home/alice.txt"), Is.EqualTo((byte)TnfsReturnCode.ENOENT), "bob does not see alice's file");
        Assert.That(List(alice, "/public"), Is.EqualTo(new[] { "readme.txt" }));
    }

    [Test]
    public void NoUser_GetsTheDefaultUsersHome_AndThePublicFolder()
    {
        StorageFolderSettings folders = HomeAndPublic();
        folders.DefaultUser = "guest";
        folders.DefaultUserGroups = new List<string> { "visitors" };

        ushort session = Mount(folders, string.Empty);

        Assert.That(List(session, "/"), Is.EqualTo(new[] { "home", "public" }));
        Assert.That(List(session, "/home"), Is.EqualTo(new[] { "guest.txt" }));
        Assert.That(List(session, "/public"), Is.EqualTo(new[] { "readme.txt" }));

        ISecurityContext caller = _backend.Callers[_backend.Callers.Count - 1];
        Assert.That(caller.UserDisplayName, Is.EqualTo("guest"));
        Assert.That(caller.Groups, Is.EqualTo(new[] { "visitors" }));
    }

    [Test]
    public void NoUser_WithoutADefaultUser_SeesNoHome()
    {
        ushort session = Mount(HomeAndPublic(), string.Empty);

        Assert.That(List(session, "/"), Is.EqualTo(new[] { "public" }));
        Assert.That(_sessions.FindSession(session)!.Caller, Is.SameAs(AnonymousSecurityContext.Instance));
    }

    [Test]
    public void MappedFolders_AreShownUnderTheirNames_AndPathsBelowMapToTheRealPlace()
    {
        StorageFolderSettings folders = HomeAndPublic();
        folders.MappedFolders = new List<StorageMappedFolder> { new StorageMappedFolder { Name = "games", Path = "shared/games" } };

        ushort session = Mount(folders, "alice");

        Assert.That(List(session, "/"), Is.EqualTo(new[] { "games", "home", "public" }));
        Assert.That(List(session, "/games"), Is.EqualTo(new[] { "elite.dsk" }));
        Assert.That(Stat(session, "/games/elite.dsk"), Is.EqualTo((byte)TnfsReturnCode.SUCCESS));
        Assert.That(Stat(session, "/"), Is.EqualTo((byte)TnfsReturnCode.SUCCESS), "the top folder is a folder");
        Assert.That(Stat(session, "/top.txt"), Is.EqualTo((byte)TnfsReturnCode.ENOENT), "the served folder itself is not shown");
    }

    [Test]
    public void MountPoint_IsAPathInTheFolders()
    {
        ushort session = Mount(HomeAndPublic(), "alice", "secret", "/public");

        Assert.That(List(session, "/"), Is.EqualTo(new[] { "readme.txt" }));
    }

    [Test]
    public void ClimbingOutOfAShownFolder_IsRefused()
    {
        // On a real disk, where ".." is resolved (the test storage keeps it as text).
        string root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "tnfs-folders-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(System.IO.Path.Combine(root, "users", "alice"));
        System.IO.Directory.CreateDirectory(System.IO.Path.Combine(root, "users", "bob"));
        System.IO.Directory.CreateDirectory(System.IO.Path.Combine(root, "public"));
        System.IO.File.WriteAllText(System.IO.Path.Combine(root, "users", "alice", "alice.txt"), "a");
        try
        {
            RetroIO.Server.Core.FileSystem.LocalFileSystemBackend disk = new RetroIO.Server.Core.FileSystem.LocalFileSystemBackend();
            SessionCommandHandler mount = new SessionCommandHandler(_sessions, NullLogger<SessionCommandHandler>.Instance, root, disk, HomeAndPublic());
            mount.OnAuthenticationRequest += request => TnfsAuthenticationResponse.Success(Guid.NewGuid(), request.Username, false);
            ushort bob = mount.HandleMount(TnfsTestPackets.Mount("bob", "secret")).Header.SessionId;
            FileCommandHandler files = new FileCommandHandler(_sessions, NullLogger<FileCommandHandler>.Instance, disk);

            byte status = files.HandleStat(TnfsTestPackets.PathCommand(bob, TnfsConstants.TNFS_STAT, "/public/../users/alice/alice.txt")).Header.Status;

            Assert.That(status, Is.EqualTo((byte)TnfsReturnCode.EACCES));
        }
        finally
        {
            System.IO.Directory.Delete(root, true);
        }
    }

    [Test]
    public void EmptyConfiguration_GivesTodaysListing()
    {
        ushort before = Mount(null, "alice");
        ushort empty = Mount(new StorageFolderSettings(), "alice");

        List<string> today = List(before, "/");
        Assert.That(today, Is.EqualTo(new[] { "public", "shared", "top.txt", "users" }));
        Assert.That(List(empty, "/"), Is.EqualTo(today));
        Assert.That(List(empty, "/users"), Is.EqualTo(new[] { "alice", "bob", "guest" }));
    }
}
