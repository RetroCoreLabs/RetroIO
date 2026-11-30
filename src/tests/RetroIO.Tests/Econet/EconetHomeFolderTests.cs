//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using NUnit.Framework;
using RetroIO.Identity;
using RetroIO.Protocols.Econet.FileServer.Discs;
using RetroIO.Protocols.Econet.FileServer.Sessions;
using RetroIO.Protocols.Econet.FileServer.Users;
using RetroIO.Storage.Core;
using RetroIO.Tests.TNFS;

namespace RetroIO.Tests.Econet;

/// <summary>
/// Tests that the storage's home folder pattern gives an Econet user's home (the URD), and that a user
/// whose folder is not there, or a storage with no pattern, keeps the home from before.
/// </summary>
[TestFixture]
[Category("Unit")]
public sealed class EconetHomeFolderTests
{
    private MockFileSystemBackend _fileSystem = null!;
    private DiscCatalog _discs = null!;
    private EconetUserDirectory _users = null!;

    [SetUp]
    public void SetUp()
    {
        _fileSystem = new MockFileSystemBackend();
        EconetSampleCatalogFixture.Seed(_fileSystem);
        _users = EconetTestUsers.CreateDirectory(out IRetroIDP _);
        _discs = new DiscCatalog(_fileSystem, "/econet-root", "RetroFS");
    }

    private FileServerSession Login(StorageFolderSettings? folders)
    {
        FileServerSessionManager sessions = new FileServerSessionManager(_fileSystem, _users, _discs, "/econet-root", folders);
        bool ok = sessions.TryLogin(1, 1, "USER", string.Empty, out FileServerSession? session, out _, out _);
        Assert.That(ok, Is.True, "login failed");
        return session!;
    }

    [Test]
    public void HomePattern_GivesTheUsersHome_WhenTheFolderIsThere()
    {
        string disc = _discs.GetDiscDirectoryPath(0);
        _fileSystem.AddDirectory(disc + "/home");
        _fileSystem.AddDirectory(disc + "/home/USER");

        FileServerSession session = Login(new StorageFolderSettings { HomeFolderPattern = "home/{user}" });

        Assert.That(session.HomeDirectoryUnix, Is.EqualTo(_fileSystem.CombinePath(disc, "home/USER")));
        Assert.That(session.CurrentDirectoryUnix, Is.EqualTo(session.HomeDirectoryUnix));
        Assert.That(session.AcornHomePath, Does.EndWith(".home.USER"));
    }

    [Test]
    public void HomePattern_WithoutTheFolder_KeepsTheHomeFromBefore()
    {
        string before = Login(null).HomeDirectoryUnix;

        FileServerSession session = Login(new StorageFolderSettings { HomeFolderPattern = "home/{user}" });

        Assert.That(session.HomeDirectoryUnix, Is.EqualTo(before));
    }

    [Test]
    public void EmptySettings_KeepTheHomeFromBefore()
    {
        string disc = _discs.GetDiscDirectoryPath(0);
        _fileSystem.AddDirectory(disc + "/home");
        _fileSystem.AddDirectory(disc + "/home/USER");
        FileServerSession before = Login(null);

        FileServerSession session = Login(new StorageFolderSettings());

        Assert.That(session.HomeDirectoryUnix, Is.EqualTo(before.HomeDirectoryUnix));
        Assert.That(session.AcornHomePath, Is.EqualTo(before.AcornHomePath));
    }
}
