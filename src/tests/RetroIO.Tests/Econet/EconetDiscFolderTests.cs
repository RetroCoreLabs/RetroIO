//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Collections.Generic;
using NUnit.Framework;
using RetroIO.Identity;
using RetroIO.Protocols.Econet.FileServer.Discs;
using RetroIO.Protocols.Econet.FileServer.Sessions;
using RetroIO.Protocols.Econet.FileServer.Users;
using RetroIO.Protocols.Econet.Server;
using RetroIO.Server.Hosting;
using RetroIO.Server.Hosting.Configuration;
using RetroIO.Storage.Core;
using RetroIO.Tests.TNFS;

namespace RetroIO.Tests.Econet;

/// <summary>
/// Tests that each Econet disc of econet-config.json Discs uses its own folder settings, or those of the
/// mounts.json volume it is made from, at login; that a change reaches the next login; and that the
/// objects made at start are the ones the management API saves into.
/// </summary>
[TestFixture]
[Category("Unit")]
public sealed class EconetDiscFolderTests
{
    private MockFileSystemBackend _fileSystem = null!;
    private DiscCatalog _discs = null!;
    private EconetUserDirectory _users = null!;
    private IRetroIDP _idp = null!;

    [SetUp]
    public void SetUp()
    {
        _fileSystem = new MockFileSystemBackend();
        EconetSampleCatalogFixture.Seed(_fileSystem);
        _users = EconetTestUsers.CreateDirectory(out _idp);
        _discs = new DiscCatalog(_fileSystem, "/econet-root", "RetroFS");
    }

    // A user with no home of their own (no econet.home), so the disc's rule decides the home.
    private void PlainUser(string name)
    {
        RetroUser user = new RetroUser
        {
            UserId = System.Guid.NewGuid(),
            Username = name,
            DisplayName = name,
            IsActive = true,
            AllowEconet = true,
        };
        user.Metadata[EconetMetadataKeys.AllowEmptyPassword] = "true";
        user.Metadata[EconetMetadataKeys.DiscMask] = "65535";
        _idp.CreateUserAsync(user).AsTask().GetAwaiter().GetResult();
    }

    private FileServerSession Login(EconetDiscFolders discFolders)
    {
        FileServerSessionManager sessions = new FileServerSessionManager(_fileSystem, _users, _discs, "/econet-root", null, discFolders);
        bool ok = sessions.TryLogin(1, 1, "USER", string.Empty, out FileServerSession? session, out _, out _);
        Assert.That(ok, Is.True, "login failed");
        return session!;
    }

    [Test]
    public void FolderDisc_GivesEachUserTheirOwnHome_AndAnImageDiscKeepsItsLayout()
    {
        // Ronny, 2026-12-01: a disc of Discs that is a folder gets one home per user, as the layout does;
        // a disc image keeps its own native layout (the USER folder of the disc, or the disc root).
        string disc = _discs.GetDiscDirectoryPath(0);
        string name = _discs.GetByIndex(0)!.DirectoryName;

        EconetDiscFolders folder = new EconetDiscFolders();
        folder.Add(name, new StorageFolderSettings(), null, false);
        FileServerSessionManager sessions = new FileServerSessionManager(_fileSystem, _users, _discs, "/econet-root", null, folder);
        PlainUser("ANNA");
        PlainUser("BERT");
        Assert.That(sessions.TryLogin(1, 1, "ANNA", string.Empty, out FileServerSession? user, out _, out _), Is.True);
        Assert.That(sessions.TryLogin(1, 2, "BERT", string.Empty, out FileServerSession? syst, out _, out _), Is.True);
        Assert.That(user!.HomeDirectoryUnix, Is.EqualTo(_fileSystem.CombinePath(disc, "users/ANNA/econet")));
        Assert.That(syst!.HomeDirectoryUnix, Is.EqualTo(_fileSystem.CombinePath(disc, "users/BERT/econet")));

        EconetDiscFolders image = new EconetDiscFolders();
        image.Add(name, new StorageFolderSettings(), null, true);
        FileServerSessionManager imageSessions = new FileServerSessionManager(_fileSystem, _users, _discs, "/econet-root", null, image);
        Assert.That(imageSessions.TryLogin(1, 3, "ANNA", string.Empty, out FileServerSession? onImage, out _, out _), Is.True);
        Assert.That(onImage!.HomeDirectoryUnix, Is.EqualTo(_fileSystem.CombinePath(disc, "USER")));
    }

    [Test]
    public void DiscSettings_GiveTheHome_AndAChangeReachesTheNextLogin()
    {
        string disc = _discs.GetDiscDirectoryPath(0);
        _fileSystem.AddDirectory(disc + "/home");
        _fileSystem.AddDirectory(disc + "/home/USER");
        _fileSystem.AddDirectory(disc + "/users");
        _fileSystem.AddDirectory(disc + "/users/USER");

        StorageFolderSettings own = new StorageFolderSettings { HomeFolderPattern = "home/{user}" };
        EconetDiscFolders discFolders = new EconetDiscFolders();
        discFolders.Add(_discs.GetByIndex(0)!.DirectoryName, own, null);

        Assert.That(Login(discFolders).HomeDirectoryUnix, Is.EqualTo(_fileSystem.CombinePath(disc, "home/USER")));

        // What a save through the management API does to the object the server holds.
        StorageFolderRegistry.CopyInto(own, new StorageFolderSettings { HomeFolderPattern = "users/{user}" });

        Assert.That(Login(discFolders).HomeDirectoryUnix, Is.EqualTo(_fileSystem.CombinePath(disc, "users/USER")));
    }

    [Test]
    public void DiscWithoutSettings_UsesItsVolumes_AndWithNeitherKeepsTheHomeFromBefore()
    {
        string disc = _discs.GetDiscDirectoryPath(0);
        _fileSystem.AddDirectory(disc + "/home");
        _fileSystem.AddDirectory(disc + "/home/USER");
        string name = _discs.GetByIndex(0)!.DirectoryName;

        EconetDiscFolders none = new EconetDiscFolders();
        none.Add(name, new StorageFolderSettings(), new StorageFolderSettings());
        string before = Login(none).HomeDirectoryUnix;
        Assert.That(before, Is.Not.EqualTo(_fileSystem.CombinePath(disc, "home/USER")));

        EconetDiscFolders fromVolume = new EconetDiscFolders();
        fromVolume.Add(name, new StorageFolderSettings(), new StorageFolderSettings { HomeFolderPattern = "home/{user}" });
        Assert.That(Login(fromVolume).HomeDirectoryUnix, Is.EqualTo(_fileSystem.CombinePath(disc, "home/USER")));
    }

    [Test]
    public void Startup_KeepsEachDiscsAndVolumesSettings_InTheObjectsTheApiSavesInto()
    {
        EconetServerConfiguration config = EconetServerConfiguration.GetDefault();
        config.Discs = new List<EconetDiscConfiguration>
        {
            new EconetDiscConfiguration { Index = 0, AcornName = "Own", Provider = "native", Uri = "x", Folders = new StorageFolderSettings { HomeFolderPattern = "own/{user}" } },
            new EconetDiscConfiguration { Index = 1, AcornName = "Vol", MountRef = "work" },
            new EconetDiscConfiguration { Index = 2, AcornName = "None", Provider = "native", Uri = "y" },
            new EconetDiscConfiguration { Index = 3, AcornName = "Pack", Provider = "ndfs", Uri = "p.img" },
        };
        List<UnifiedMountEntry> mounts = new List<UnifiedMountEntry>
        {
            new UnifiedMountEntry { VolumeId = "work", ProviderType = "native", SourceUri = "z", Folders = new StorageFolderSettings { HomeFolderPattern = "vol/{user}" } },
        };
        StorageFolderRegistry registry = new StorageFolderRegistry();

        EconetDiscFolders folders = EconetVfsDiscs.BuildDiscFolders(config, mounts, registry);

        Assert.That(folders.For("0Own")!.HomeFolderPattern, Is.EqualTo("own/{user}"));
        Assert.That(folders.For("1Vol")!.HomeFolderPattern, Is.EqualTo("vol/{user}"));
        Assert.That(folders.IsImage("0Own"), Is.False, "a folder disc gets one home per user");
        Assert.That(folders.IsImage("3Pack"), Is.True, "a disk image keeps its own layout");
        Assert.That(folders.For("2None"), Is.Null);

        // A save into the registry's objects is what the disc then uses.
        StorageFolderRegistry.CopyInto(registry.Find("econet-disc:2")!, new StorageFolderSettings { HomeFolderPattern = "late/{user}" });
        StorageFolderRegistry.CopyInto(registry.Find("mount:work")!, new StorageFolderSettings { HomeFolderPattern = "vol2/{user}" });
        Assert.That(folders.For("2None")!.HomeFolderPattern, Is.EqualTo("late/{user}"));
        Assert.That(folders.For("1Vol")!.HomeFolderPattern, Is.EqualTo("vol2/{user}"));
    }
}
