//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Moq;
using RetroIO.Management.Api.Controllers;
using RetroIO.Management.Contracts;
using RetroIO.Protocols.Xmsg.Ndfs;
using RetroIO.Server.Hosting;
using RetroIO.Server.Hosting.Configuration;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;
using RetroIO.Storage.Providers;

namespace RetroIO.Management.Api.Tests.Controllers;

/// <summary>
/// The folder settings of the mounts.json volumes and the Econet discs: each is listed with its own id,
/// is saved with its own record (keeping the rest of the file), reaches the running servers at once, is
/// checked like the shared storage's, and survives a save of the volume list or the Econet settings.
/// </summary>
[TestFixture]
public class StorageFoldersEveryStorageTests
{
    private string _top = null!;
    private string _app = null!;
    private string _data = null!;
    private string _volumeFolder = null!;

    [SetUp]
    public void SetUp()
    {
        _top = Path.Combine(Path.GetTempPath(), "retroio-storage-folders-all-" + Guid.NewGuid().ToString("N"));
        _app = Path.Combine(_top, "app");
        _data = Path.Combine(_top, "data");
        _volumeFolder = Path.Combine(_top, "volume");
        Directory.CreateDirectory(_app);
        Directory.CreateDirectory(_data);
        Directory.CreateDirectory(_volumeFolder);

        UnifiedMountConfig mounts = new UnifiedMountConfig();
        mounts.Mounts.Add(new UnifiedMountEntry { VolumeId = "work", ProviderType = "native", SourceUri = _volumeFolder, Password = "secret" });
        UnifiedMountConfigStore.Save(mounts, Path.Combine(_data, "mounts.json"));

        EconetServerConfiguration econet = EconetServerConfiguration.GetDefault();
        econet.DiscName = "Games";
        econet.Discs = new List<EconetDiscConfiguration>
        {
            new EconetDiscConfiguration { Index = 0, AcornName = "Games", Provider = "tnfs", Uri = "tnfs://example/games" },
            new EconetDiscConfiguration { Index = 1, AcornName = "Work", MountRef = "work" },
        };
        ProtocolConfigurationLoader.SaveSettingsFile(_data, ProtocolConfigurationLoader.EconetConfigurationFileName, econet);
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_top))
        {
            Directory.Delete(_top, true);
        }
    }

    private StorageFoldersController Make(StorageFolderRegistry? registry = null)
    {
        return new StorageFoldersController(null, null, null, _app, _data, registry);
    }

    private static T Data<T>(ActionResult<ApiResponse<T>> result)
    {
        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>(), "the call was refused");
        return ((ApiResponse<T>)((OkObjectResult)result.Result!).Value!).Data!;
    }

    private static StorageFolderSettingsDto Home(string pattern)
    {
        return new StorageFolderSettingsDto { HomeFolderPattern = pattern };
    }

    /// <summary>
    /// The list has the shared storage, then each volume and each Econet disc, with ids and names.
    /// </summary>
    [Test]
    public void List_HasEveryVolumeAndEveryDisc()
    {
        List<StorageFolderStorageDto> list = Data(Make().GetStorages());

        Assert.That(list.Count, Is.EqualTo(4));
        Assert.That(list[0].Id, Is.EqualTo("shared"));
        Assert.That(list[1].Id, Is.EqualTo("mount:work"));
        Assert.That(list[1].Name, Does.Contain("work"));
        Assert.That(list[1].UsedBy, Does.Contain("Econet disc 1 (Work)"));
        Assert.That(list[2].Id, Is.EqualTo("econet-disc:0"));
        Assert.That(list[2].Name, Is.EqualTo("Econet disc 0 (Games)"));
        Assert.That(list[3].Id, Is.EqualTo("econet-disc:1"));
        Assert.That(list[3].Backend, Is.EqualTo("volume work (native)"));
    }

    /// <summary>
    /// A volume's settings are kept with the volume in mounts.json, keeping its other fields, are read back,
    /// and reach the object the running servers hold.
    /// </summary>
    [Test]
    public void PutVolume_IsKeptWithTheVolume_AndReachesTheRunningServers()
    {
        StorageFolderRegistry registry = new StorageFolderRegistry();
        StorageFolderSettings running = registry.GetOrAdd("mount:work", null);
        StorageFoldersController controller = Make(registry);

        Data(controller.PutSettings("mount:work", Home("home/{user}")));

        UnifiedMountEntry stored = UnifiedMountConfigStore.Load(Path.Combine(_data, "mounts.json")).Mounts[0];
        Assert.That(stored.Folders, Is.Not.Null);
        Assert.That(stored.Folders!.HomeFolderPattern, Is.EqualTo("home/{user}"));
        Assert.That(stored.Password, Is.EqualTo("secret"));
        Assert.That(running.HomeFolderPattern, Is.EqualTo("home/{user}"));
        Assert.That(Data(Make().GetSettings("mount:work")).HomeFolderPattern, Is.EqualTo("home/{user}"));
        Assert.That(Data(Make().GetStorages())[1].HasFolders, Is.True);
    }

    /// <summary>
    /// A disc's settings are kept with the disc in econet-config.json, keeping the other fields, and reach
    /// the running server; saving nothing writes no settings.
    /// </summary>
    [Test]
    public void PutDisc_IsKeptWithTheDisc_AndReachesTheRunningServer()
    {
        StorageFolderRegistry registry = new StorageFolderRegistry();
        StorageFolderSettings running = registry.GetOrAdd("econet-disc:0", null);

        Data(Make(registry).PutSettings("econet-disc:0", Home("users/{user}")));

        EconetServerConfiguration econet = ProtocolConfigurationLoader.ReadSettingsFile(
            _data, ProtocolConfigurationLoader.EconetConfigurationFileName, EconetServerConfiguration.GetDefault);
        Assert.That(econet.DiscName, Is.EqualTo("Games"));
        Assert.That(econet.Discs![0].Uri, Is.EqualTo("tnfs://example/games"));
        Assert.That(econet.Discs[0].Folders!.HomeFolderPattern, Is.EqualTo("users/{user}"));
        Assert.That(econet.Discs[1].Folders, Is.Null);
        Assert.That(running.HomeFolderPattern, Is.EqualTo("users/{user}"));

        Data(Make(registry).PutSettings("econet-disc:0", new StorageFolderSettingsDto()));
        econet = ProtocolConfigurationLoader.ReadSettingsFile(
            _data, ProtocolConfigurationLoader.EconetConfigurationFileName, EconetServerConfiguration.GetDefault);
        Assert.That(econet.Discs![0].Folders, Is.Null);
        Assert.That(running.HomeFolderPattern, Is.Null);
    }

    /// <summary>
    /// The checks of the shared storage apply to a volume and a disc: no {user}, a path out with '..', a full
    /// path, a name used twice; and an unknown volume or disc is not found.
    /// </summary>
    [Test]
    public void PutVolumeOrDisc_BadSettings_AreRefused()
    {
        StorageFoldersController controller = Make();
        Assert.That(controller.PutSettings("mount:work", Home("home")).Result, Is.InstanceOf<BadRequestObjectResult>());
        Assert.That(controller.PutSettings("mount:work", Home("../{user}")).Result, Is.InstanceOf<BadRequestObjectResult>());
        Assert.That(controller.PutSettings("econet-disc:0", Home("../{user}")).Result, Is.InstanceOf<BadRequestObjectResult>());
        Assert.That(controller.PutSettings("econet-disc:0", new StorageFolderSettingsDto { PublicFolder = "x:y" }).Result, Is.InstanceOf<BadRequestObjectResult>());

        StorageFolderSettingsDto twice = new StorageFolderSettingsDto { PublicFolder = "p" };
        twice.MappedFolders.Add(new StorageMappedFolderDto { Name = "public", Path = "q" });
        Assert.That(controller.PutSettings("econet-disc:1", twice).Result, Is.InstanceOf<BadRequestObjectResult>());

        Assert.That(controller.PutSettings("econet-disc:9", Home("home/{user}")).Result, Is.InstanceOf<NotFoundObjectResult>());
        Assert.That(controller.PutSettings("mount:nope", Home("home/{user}")).Result, Is.InstanceOf<NotFoundObjectResult>());
        Assert.That(UnifiedMountConfigStore.Load(Path.Combine(_data, "mounts.json")).Mounts[0].Folders, Is.Null);
    }

    /// <summary>
    /// Saving the volume list from the volumes page keeps each volume's folder settings.
    /// </summary>
    [Test]
    public void MountsPut_KeepsTheFolderSettingsOfEachVolume()
    {
        Data(Make().PutSettings("mount:work", Home("home/{user}")));

        MountsController mounts = new MountsController(null, _data);
        List<MountDto> list = Data(mounts.GetMounts());
        Data(mounts.PutMounts(list));

        UnifiedMountEntry stored = UnifiedMountConfigStore.Load(Path.Combine(_data, "mounts.json")).Mounts[0];
        Assert.That(stored.Folders, Is.Not.Null, "the volume list save dropped the folder settings");
        Assert.That(stored.Folders!.HomeFolderPattern, Is.EqualTo("home/{user}"));
    }

    /// <summary>
    /// Saving the Econet settings page keeps each disc's folder settings.
    /// </summary>
    /// <summary>
    /// The rights check is on by default (since 2026-12-01) and is switched off and on again through the API
    /// for every kind of storage: it is read back, kept in the storage's record, and a rights check the
    /// running server already built follows at once, with no restart.
    /// </summary>
    /// <param name="id">
    /// The storage id.
    /// </param>
    [TestCase("shared")]
    [TestCase("mount:work")]
    [TestCase("econet-disc:0")]
    public void PutCheckRights_IsReadBack_AndSwitchesTheRunningRightsCheck(string id)
    {
        StorageFolderRegistry registry = new StorageFolderRegistry();
        StorageFolderSettings running = id == "shared" ? new StorageFolderSettings() : registry.GetOrAdd(id, null);
        RetroIO.Server.Core.FileSystem.RightsCheckingFileSystemBackend serverCheck =
            new RetroIO.Server.Core.FileSystem.RightsCheckingFileSystemBackend(new RetroIO.Server.Core.FileSystem.LocalFileSystemBackend(), running, null);
        Assert.That(serverCheck.IsChecking, Is.True, "on by default");

        StorageFoldersController controller = new StorageFoldersController(null, running, null, _app, _data, registry);
        Data(controller.PutSettings(id, new StorageFolderSettingsDto { CheckRights = false }));
        Assert.That(Data(new StorageFoldersController(null, null, null, _app, _data, null).GetSettings(id)).CheckRights, Is.False, "off not kept in the record");
        Assert.That(serverCheck.IsChecking, Is.False, "switching off did not reach the running rights check");

        Data(controller.PutSettings(id, new StorageFolderSettingsDto { CheckRights = true }));

        Assert.That(Data(new StorageFoldersController(null, null, null, _app, _data, null).GetSettings(id)).CheckRights, Is.True, "not kept in the record");
        Assert.That(running.CheckRights, Is.True, "did not reach the running server's settings");
        Assert.That(serverCheck.IsChecking, Is.True, "the running rights check did not switch on");

        Data(controller.PutSettings(id, new StorageFolderSettingsDto { CheckRights = false }));
        Assert.That(serverCheck.IsChecking, Is.False, "switching off again did not reach the running rights check");
    }

    [Test]
    public void EconetSettingsPut_KeepsTheFolderSettingsOfEachDisc()
    {
        Data(Make().PutSettings("econet-disc:1", Home("home/{user}")));

        SettingsController settings = new SettingsController(new Mock<ILogger<SettingsController>>().Object, _data, _data);
        EconetSettingsDto econet = Data(settings.GetEconetSettings());
        Data(settings.UpdateEconetSettings(new UpdateEconetSettingsRequest { Discs = econet.Discs }));

        EconetServerConfiguration saved = ProtocolConfigurationLoader.ReadSettingsFile(
            _data, ProtocolConfigurationLoader.EconetConfigurationFileName, EconetServerConfiguration.GetDefault);
        Assert.That(saved.Discs![1].Folders, Is.Not.Null, "the Econet settings save dropped the folder settings");
        Assert.That(saved.Discs[1].Folders!.HomeFolderPattern, Is.EqualTo("home/{user}"));
    }

    /// <summary>
    /// A COSMOS pack is listed with the id the rights endpoints take (cosmos-pack: and its name), shows
    /// its one folder per user and its rights check, is found by its bare name too, and a save turns the
    /// rights check (the pack's security) off in the running file server and in xmsgnode-config.json;
    /// other folder settings are refused, because the file server fixes them.
    /// </summary>
    [Test]
    public void ACosmosPack_IsListed_AndItsRightsCheckIsItsSecurity()
    {
        string folder = Path.Combine(_top, "cosmos");
        Directory.CreateDirectory(Path.Combine(folder, "BOB"));
        XmsgPackSetting setting = new XmsgPackSetting { Folder = folder, NameOverride = "PACK-ONE", Security = true };
        ImageCache cache = new ImageCache(Path.Combine(_top, "image-cache"));
        XmsgFileServerStore.DisposeAll owned = new XmsgFileServerStore.DisposeAll();
        FaPack pack = XmsgFileServerStore.OpenPack(setting, 0, Path.Combine(_top, "fa-cache"), cache, null, null, owned, null);
        FaPackSet packs = new FaPackSet(name => true);
        packs.Add(pack);
        List<CosmosPackOrigin> origins = new List<CosmosPackOrigin> { new CosmosPackOrigin(pack.Name, setting, owned) };
        using CosmosPackHost host = new CosmosPackHost(packs, origins, Path.Combine(_top, "fa-cache"), cache, null);
        StorageFoldersController controller = new StorageFoldersController(null, null, null, _app, _data, null, CosmosPackHostSlot.Fixed(host));

        List<StorageFolderStorageDto> list = Data(controller.GetStorages());
        StorageFolderStorageDto? listed = null;
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Id == "cosmos-pack:PACK-ONE")
            {
                listed = list[i];
            }
        }

        Assert.That(listed, Is.Not.Null, "the pack is not in the storage list");
        StorageFolderSettingsDto settings = Data(controller.GetSettings("PACK-ONE"));
        Assert.That(settings.CheckRights, Is.True);
        Assert.That(settings.HomeFolderPattern, Does.EndWith("{user}"));

        StorageFolderSettingsDto wrong = Data(controller.GetSettings("cosmos-pack:PACK-ONE"));
        wrong.PublicFolder = "pub";
        Assert.That(controller.PutSettings("cosmos-pack:PACK-ONE", wrong).Result, Is.InstanceOf<BadRequestObjectResult>());

        settings.CheckRights = false;
        StorageFolderSettingsDto saved = Data(controller.PutSettings("cosmos-pack:PACK-ONE", settings));
        Assert.That(saved.CheckRights, Is.False);
        Assert.That(packs.Find("PACK-ONE")!.Security, Is.False, "the running file server still checks rights");
        XmsgNodeServerConfiguration file = ProtocolConfigurationLoader.ReadSettingsFile(
            _data, ProtocolConfigurationLoader.XmsgNodeConfigurationFileName, XmsgNodeServerConfiguration.GetDefault);
        Assert.That(file.Packs![0].Security, Is.False, "the change was not saved");
    }
}
