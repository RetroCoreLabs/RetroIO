//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using RetroIO.Management.Api.Controllers;
using RetroIO.Management.Contracts;
using RetroIO.Server.Hosting;
using RetroIO.Storage.Core;

namespace RetroIO.Management.Api.Tests.Controllers;

/// <summary>
/// The folder settings of the shared storage (FileSystem:Folders): what a save writes is what the host reads,
/// the running servers get it at once, and settings that would break a server are refused.
/// </summary>
[TestFixture]
public class StorageFoldersControllerTests
{
    private string _app = null!;
    private string _data = null!;
    private string _served = null!;

    [SetUp]
    public void SetUp()
    {
        string top = Path.Combine(Path.GetTempPath(), "retroio-storage-folders-" + Guid.NewGuid().ToString("N"));
        _app = Path.Combine(top, "app");
        _data = Path.Combine(top, "data");
        _served = Path.Combine(top, "served");
        Directory.CreateDirectory(_app);
        Directory.CreateDirectory(_data);
        Directory.CreateDirectory(_served);

        // The TNFS server serves _served; the folder settings are relative to it.
        File.WriteAllText(Path.Combine(_data, "tnfs-config.json"), "{ \"RootDirectory\": " + System.Text.Json.JsonSerializer.Serialize(_served) + " }");
    }

    [TearDown]
    public void TearDown()
    {
        string top = Path.GetDirectoryName(_app)!;
        if (Directory.Exists(top))
        {
            Directory.Delete(top, true);
        }
    }

    /// <summary>
    /// The list has the shared storage, and an unknown storage is not found.
    /// </summary>
    [Test]
    public void List_HasTheSharedStorage_AndAnUnknownIdIsNotFound()
    {
        StorageFoldersController controller = new StorageFoldersController(null, null, null, _app, _data);
        ActionResult<ApiResponse<List<StorageFolderStorageDto>>> list = controller.GetStorages();
        List<StorageFolderStorageDto> storages = ((ApiResponse<List<StorageFolderStorageDto>>)((OkObjectResult)list.Result!).Value!).Data!;
        Assert.That(storages.Count, Is.EqualTo(1));
        Assert.That(storages[0].Id, Is.EqualTo(StorageFoldersController.SharedStorageId));
        Assert.That(storages[0].Backend, Is.EqualTo("Local"));
        Assert.That(storages[0].HasFolders, Is.False);

        Assert.That(controller.GetSettings("nope").Result, Is.InstanceOf<NotFoundObjectResult>());
        Assert.That(controller.PutSettings("nope", new StorageFolderSettingsDto()).Result, Is.InstanceOf<NotFoundObjectResult>());
    }

    /// <summary>
    /// A save is written where the host reads it, keeps the other keys in the file, and is copied into the
    /// settings object the running servers hold.
    /// </summary>
    [Test]
    public void Put_IsWhatTheHostReads_KeepsOtherKeys_AndReachesTheRunningServers()
    {
        string file = Path.Combine(_app, "appsettings.json");
        File.WriteAllText(file, "{ \"FileSystem\": { \"Backend\": \"Local\" }, \"Other\": 7 }");
        StorageFolderSettings live = new StorageFolderSettings();
        StorageFoldersController controller = new StorageFoldersController(null, live, null, _app, _data);

        StorageFolderSettingsDto request = new StorageFolderSettingsDto
        {
            HomeFolderPattern = "\\home\\{user}\\",
            PublicFolder = "public",
            DefaultUser = " guest ",
        };
        request.MappedFolders.Add(new StorageMappedFolderDto { Name = "games", Path = "shared/games" });
        request.DefaultUserGroups.Add("guests");
        Assert.That(controller.PutSettings("shared", request).Result, Is.InstanceOf<OkObjectResult>());

        StorageFolderSettings read = RetroServerHostingExtensions.ReadFolderSettings(new ConfigurationBuilder().AddJsonFile(file).Build());
        Assert.That(read.HomeFolderPattern, Is.EqualTo("home/{user}"));
        Assert.That(read.PublicFolder, Is.EqualTo("public"));
        Assert.That(read.DefaultUser, Is.EqualTo("guest"));
        Assert.That(read.MappedFolders![0].Name, Is.EqualTo("games"));
        Assert.That(read.MappedFolders[0].Path, Is.EqualTo("shared/games"));
        Assert.That(read.DefaultUserGroups![0], Is.EqualTo("guests"));
        Assert.That(new ConfigurationBuilder().AddJsonFile(file).Build()["Other"], Is.EqualTo("7"), "a key the page does not show is kept");

        Assert.That(live.HomeFolderOf("ann"), Is.EqualTo("home/ann"), "the running servers use the new pattern at once");
        Assert.That(live.MakeDefaultCaller().UserId, Is.EqualTo("guest"));

        StorageFolderSettingsDto back = ((ApiResponse<StorageFolderSettingsDto>)((OkObjectResult)controller.GetSettings("shared").Result!).Value!).Data!;
        Assert.That(back.PublicFolder, Is.EqualTo("public"));

        // Everything empty: the file has no folder keys left, and the servers behave as before.
        Assert.That(controller.PutSettings("shared", new StorageFolderSettingsDto()).Result, Is.InstanceOf<OkObjectResult>());
        read = RetroServerHostingExtensions.ReadFolderSettings(new ConfigurationBuilder().AddJsonFile(file).Build());
        Assert.That(read.HasFolders(), Is.False);
        Assert.That(read.DefaultUser, Is.Null);
        Assert.That(live.HasFolders(), Is.False);
        Assert.That(live.DefaultUser, Is.Null);
    }

    /// <summary>
    /// A home folder pattern without {user} would give every user the same folder, so it is refused.
    /// </summary>
    [Test]
    public void Put_APatternWithoutUser_IsRefused()
    {
        StorageFoldersController controller = new StorageFoldersController(null, null, null, _app, _data);
        Assert.That(controller.PutSettings("shared", new StorageFolderSettingsDto { HomeFolderPattern = "home/all" }).Result, Is.InstanceOf<BadRequestObjectResult>());
        Assert.That(File.Exists(Path.Combine(_app, "appsettings.json")), Is.False, "nothing is written when refused");
    }

    /// <summary>
    /// A path that leads out of the served folder is refused, by '..', as a full path, or through a link.
    /// </summary>
    [Test]
    public void Put_APathOutsideTheServedFolder_IsRefused()
    {
        StorageFoldersController controller = new StorageFoldersController(null, null, null, _app, _data);
        Assert.That(controller.PutSettings("shared", new StorageFolderSettingsDto { PublicFolder = "../outside" }).Result, Is.InstanceOf<BadRequestObjectResult>());
        Assert.That(controller.PutSettings("shared", new StorageFolderSettingsDto { PublicFolder = Path.GetPathRoot(_app) + "outside" }).Result, Is.InstanceOf<BadRequestObjectResult>());
        Assert.That(controller.PutSettings("shared", new StorageFolderSettingsDto { HomeFolderPattern = "../{user}" }).Result, Is.InstanceOf<BadRequestObjectResult>());

        StorageFolderSettingsDto mapped = new StorageFolderSettingsDto();
        mapped.MappedFolders.Add(new StorageMappedFolderDto { Name = "x", Path = "a/../../b" });
        Assert.That(controller.PutSettings("shared", mapped).Result, Is.InstanceOf<BadRequestObjectResult>());

        // A link inside the served folder that points out of it.
        string outside = Path.Combine(Path.GetDirectoryName(_app)!, "outside");
        Directory.CreateDirectory(outside);
        string link = Path.Combine(_served, "leak");
        try
        {
            Directory.CreateSymbolicLink(link, outside);
        }
        catch (Exception e) when (e is UnauthorizedAccessException || e is IOException)
        {
            Assert.Ignore("This computer does not allow making a symbolic link: " + e.Message);
        }

        Assert.That(controller.PutSettings("shared", new StorageFolderSettingsDto { PublicFolder = "leak" }).Result, Is.InstanceOf<BadRequestObjectResult>());
        Assert.That(controller.PutSettings("shared", new StorageFolderSettingsDto { PublicFolder = "inside/public" }).Result, Is.InstanceOf<OkObjectResult>());
    }

    /// <summary>
    /// Every folder a client sees needs its own name, home and public included; a mapped folder needs a
    /// name and a folder; a group is listed once.
    /// </summary>
    [Test]
    public void Put_NamesMustBeUnique_AndComplete()
    {
        StorageFoldersController controller = new StorageFoldersController(null, null, null, _app, _data);

        StorageFolderSettingsDto twice = new StorageFolderSettingsDto();
        twice.MappedFolders.Add(new StorageMappedFolderDto { Name = "games", Path = "a" });
        twice.MappedFolders.Add(new StorageMappedFolderDto { Name = "Games", Path = "b" });
        Assert.That(controller.PutSettings("shared", twice).Result, Is.InstanceOf<BadRequestObjectResult>());

        StorageFolderSettingsDto clash = new StorageFolderSettingsDto { PublicFolder = "pub" };
        clash.MappedFolders.Add(new StorageMappedFolderDto { Name = "public", Path = "a" });
        Assert.That(controller.PutSettings("shared", clash).Result, Is.InstanceOf<BadRequestObjectResult>());

        StorageFolderSettingsDto noPath = new StorageFolderSettingsDto();
        noPath.MappedFolders.Add(new StorageMappedFolderDto { Name = "games", Path = string.Empty });
        Assert.That(controller.PutSettings("shared", noPath).Result, Is.InstanceOf<BadRequestObjectResult>());

        StorageFolderSettingsDto slash = new StorageFolderSettingsDto();
        slash.MappedFolders.Add(new StorageMappedFolderDto { Name = "a/b", Path = "a" });
        Assert.That(controller.PutSettings("shared", slash).Result, Is.InstanceOf<BadRequestObjectResult>());

        StorageFolderSettingsDto groups = new StorageFolderSettingsDto { DefaultUser = "guest" };
        groups.DefaultUserGroups.Add("guests");
        groups.DefaultUserGroups.Add("GUESTS");
        Assert.That(controller.PutSettings("shared", groups).Result, Is.InstanceOf<BadRequestObjectResult>());
    }

    /// <summary>
    /// Every field of the settings carries the plain-words text the admin page shows.
    /// </summary>
    [Test]
    public void EveryField_HasADescription()
    {
        Type[] types = { typeof(StorageFolderStorageDto), typeof(StorageFolderSettingsDto), typeof(StorageMappedFolderDto) };
        for (int t = 0; t < types.Length; t++)
        {
            System.Reflection.PropertyInfo[] properties = types[t].GetProperties();
            for (int i = 0; i < properties.Length; i++)
            {
                System.ComponentModel.DescriptionAttribute? text = (System.ComponentModel.DescriptionAttribute?)Attribute.GetCustomAttribute(
                    properties[i], typeof(System.ComponentModel.DescriptionAttribute));
                Assert.That(text?.Description, Is.Not.Null.And.Not.Empty, types[t].Name + "." + properties[i].Name);
            }
        }
    }
}
