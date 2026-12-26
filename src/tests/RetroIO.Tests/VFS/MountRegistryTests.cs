//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using RetroIO.Protocols.Econet.Server;
using RetroIO.Server.Hosting;
using RetroIO.Server.Hosting.Configuration;
using RetroIO.Storage.Core;
using RetroIO.Storage.Providers;

namespace RetroIO.Tests.VFS;

/// <summary>
/// The list of mounted volumes while RetroServer runs (<see cref="MountRegistry"/>): a change reaches a running Econet
/// disc made from the volume at once, and a volume something uses cannot be removed (Ronny, 2026-12-26).
/// </summary>
[TestFixture]
[Category("Unit")]
public sealed class MountRegistryTests
{
    private const string Root = "/econet-root";

    private string _data = null!;
    private string _first = null!;
    private string _second = null!;
    private ServedSources? _sources;

    [SetUp]
    public void SetUp()
    {
        _data = Path.Combine(Path.GetTempPath(), "retroio-mountregistry-" + Guid.NewGuid().ToString("N"));
        _first = Path.Combine(_data, "first");
        _second = Path.Combine(_data, "second");
        Directory.CreateDirectory(_first);
        Directory.CreateDirectory(_second);
        File.WriteAllText(Path.Combine(_first, "ONE"), "1");
        File.WriteAllText(Path.Combine(_second, "TWO"), "2");
    }

    [TearDown]
    public void TearDown()
    {
        _sources?.Dispose();
        try
        {
            Directory.Delete(_data, true);
        }
        catch (IOException)
        {
            // Left for the system's temp clean-up; the test result does not depend on it.
        }
    }

    /// <summary>
    /// A volume an Econet disc is made from is moved to other storage: the running disc serves the new folder at its
    /// next call, the old folder's file is gone from it, and the served storages name the new opening.
    /// </summary>
    [Test]
    public void Save_ChangedVolume_TheRunningEconetDiscServesTheNewStorage()
    {
        MountRegistry registry = new MountRegistry(Path.Combine(_data, "mounts.json"));
        Assert.That(registry.Save(Volumes(_first)), Is.Null);

        EconetServerConfiguration config = DiscOnWork();
        ServedStorages served = new ServedStorages();
        List<OpenedDisc> opened = new List<OpenedDisc>();
        (CompositeVfsFileSystemBackend composite, ServedSources sources) = EconetVfsDiscs.BuildComposite(
            config, Path.Combine(_data, "cache"), registry.Load().Mounts, null, null, served, opened);
        _sources = sources;
        EconetDiscFolders folders = EconetVfsDiscs.BuildDiscFolders(config, registry.Load().Mounts, new StorageFolderRegistry());
        registry.AddUser(new EconetDiscMountUser(composite, sources, opened, folders, served, null, Path.Combine(_data, "cache")));

        Assert.That(composite.FileExists(SystemSecurityContext.Instance, Root + "/0GAMES/ONE"), Is.True, "before the change");
        Assert.That(registry.ServedNow("work"), Is.EqualTo(new[] { "Econet disc 0 (GAMES)" }));
        served.TryGet(StorageFolderRegistry.MountId("work"), out RetroIO.Server.Core.FileSystem.RightsCheckingFileSystemBackend? before, out _);

        Assert.That(registry.Save(Volumes(_second)), Is.Null);

        Assert.That(composite.FileExists(SystemSecurityContext.Instance, Root + "/0GAMES/TWO"), Is.True, "the new folder's file");
        Assert.That(composite.FileExists(SystemSecurityContext.Instance, Root + "/0GAMES/ONE"), Is.False, "the old folder's file");
        served.TryGet(StorageFolderRegistry.MountId("work"), out RetroIO.Server.Core.FileSystem.RightsCheckingFileSystemBackend? after, out _);
        Assert.That(after, Is.Not.Null.And.Not.SameAs(before), "the rights pages find the new opening");
        Assert.That(sources.Count, Is.EqualTo(1), "the old source is closed, only the new one is open");
    }

    /// <summary>
    /// New storage that cannot be opened leaves everything as it was: the file, the disc, and the open source.
    /// </summary>
    [Test]
    public void Save_ChangedVolumeThatCannotBeOpened_IsRefused_AndNothingChanges()
    {
        MountRegistry registry = new MountRegistry(Path.Combine(_data, "mounts.json"));
        Assert.That(registry.Save(Volumes(_first)), Is.Null);
        EconetServerConfiguration config = DiscOnWork();
        List<OpenedDisc> opened = new List<OpenedDisc>();
        (CompositeVfsFileSystemBackend composite, ServedSources sources) = EconetVfsDiscs.BuildComposite(
            config, Path.Combine(_data, "cache"), registry.Load().Mounts, null, null, new ServedStorages(), opened);
        _sources = sources;
        registry.AddUser(new EconetDiscMountUser(
            composite, sources, opened, EconetVfsDiscs.BuildDiscFolders(config, registry.Load().Mounts, new StorageFolderRegistry()),
            new ServedStorages(), null, Path.Combine(_data, "cache")));

        UnifiedMountConfig bad = Volumes(_first);
        bad.Mounts[0].ProviderType = "nosuchkind";
        string? refused = registry.Save(bad);

        Assert.That(refused, Does.Contain("Econet disc 0 (GAMES) cannot use the new storage"));
        Assert.That(registry.Load().Mounts[0].ProviderType, Is.EqualTo("native"), "the file is not changed");
        Assert.That(composite.FileExists(SystemSecurityContext.Instance, Root + "/0GAMES/ONE"), Is.True, "the disc is not changed");
    }

    /// <summary>
    /// A volume that the Econet settings name cannot be removed, even with Econet not running: the reason names the
    /// disc, and the volume stays.
    /// </summary>
    [Test]
    public void Save_RemovesAVolumeAnEconetDiscNames_IsRefusedWithTheDisc()
    {
        MountRegistry registry = new MountRegistry(Path.Combine(_data, "mounts.json"));
        Assert.That(registry.Save(Volumes(_first)), Is.Null);
        ProtocolConfigurationLoader.SaveSettingsFile(_data, ProtocolConfigurationLoader.EconetConfigurationFileName, DiscOnWork());

        string? refused = registry.Save(new UnifiedMountConfig());

        Assert.That(refused, Is.EqualTo(
            "The volume 'work' cannot be removed: Econet disc 0 (GAMES) uses it. Point it at other storage first, then remove the volume."));
        Assert.That(registry.Load().Mounts.Count, Is.EqualTo(1), "the volume stays");
        Assert.That(registry.NamedBy("work"), Is.EqualTo(new[] { "Econet disc 0 (GAMES)" }));
    }

    /// <summary>
    /// A volume nothing names is removed at once.
    /// </summary>
    [Test]
    public void Save_RemovesAnUnusedVolume_IsSaved()
    {
        MountRegistry registry = new MountRegistry(Path.Combine(_data, "mounts.json"));
        Assert.That(registry.Save(Volumes(_first)), Is.Null);

        Assert.That(registry.Save(new UnifiedMountConfig()), Is.Null);
        Assert.That(registry.Load().Mounts.Count, Is.EqualTo(0));
    }

    private static UnifiedMountConfig Volumes(string folder)
    {
        UnifiedMountConfig config = new UnifiedMountConfig();
        config.Mounts.Add(new UnifiedMountEntry { VolumeId = "work", ProviderType = "native", SourceUri = folder });
        return config;
    }

    private static EconetServerConfiguration DiscOnWork()
    {
        return new EconetServerConfiguration
        {
            RootDirectory = Root,
            Discs = new List<EconetDiscConfiguration>
            {
                new EconetDiscConfiguration { Index = 0, AcornName = "GAMES", MountRef = "work" },
            },
        };
    }
}
