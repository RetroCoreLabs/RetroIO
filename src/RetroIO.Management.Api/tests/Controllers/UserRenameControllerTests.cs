//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using Microsoft.AspNetCore.Mvc;
using RetroIO.Identity;
using RetroIO.Management.Api.Controllers;
using RetroIO.Management.Contracts;
using RetroIO.Server.Core.FileSystem;
using RetroIO.Storage.Core;
using RetroIO.Storage.Providers;

namespace RetroIO.Management.Api.Tests.Controllers;

/// <summary>
/// The user rename (asked for by Ronny on 2026-12-01): the store, the owner of every file, and users/OLD
/// moved to users/NEW; a taken name is refused.
/// </summary>
[TestFixture]
public class UserRenameControllerTests
{
    private string _top = null!;
    private string _data = null!;
    private string _root = null!;
    private JsonRetroIDP _idp = null!;
    private StorageFolderSettings _settings = null!;
    private RightsCheckingFileSystemBackend _shared = null!;

    [SetUp]
    public void SetUp()
    {
        _top = Path.Combine(Path.GetTempPath(), "retroio-rename-" + Guid.NewGuid().ToString("N"));
        _data = Path.Combine(_top, "data");
        _root = Path.Combine(_top, "root");
        Directory.CreateDirectory(_data);
        Directory.CreateDirectory(Path.Combine(_root, "users", "bob", "econet"));
        Directory.CreateDirectory(Path.Combine(_root, "public"));
        File.WriteAllText(Path.Combine(_data, "appsettings.json"), "{ \"FileSystem\": { \"Root\": \"" + _root.Replace("\\", "\\\\") + "\" } }");
        _idp = new JsonRetroIDP(Path.Combine(_data, "users.json"), Path.Combine(_data, "groups.json"));
        _settings = new StorageFolderSettings { Root = _root, CheckRights = true };
        _shared = new RightsCheckingFileSystemBackend(new LocalFileSystemBackend(), _settings, null);
    }

    [TearDown]
    public void TearDown()
    {
        _idp.Dispose();
        if (Directory.Exists(_top))
        {
            Directory.Delete(_top, true);
        }
    }

    private void Own(string relative, string owner)
    {
        string full = Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));
        if (!Directory.Exists(full))
        {
            File.WriteAllBytes(full, new byte[] { 1 });
        }

        IDictionary<string, object> bag = _shared.GetObjectProperties(SystemSecurityContext.Instance, full) ?? new Dictionary<string, object>();
        bag[FileRights.OwnerPropertyKey] = owner;
        _shared.SetObjectProperties(SystemSecurityContext.Instance, full, bag);
    }

    private string? OwnerOf(string relative)
    {
        string full = Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));
        IDictionary<string, object>? bag = new LocalFileSystemBackend().GetObjectProperties(SystemSecurityContext.Instance, full);
        return bag != null && bag.TryGetValue(FileRights.OwnerPropertyKey, out object? owner) ? owner as string : null;
    }

    private UserRenameController Make()
    {
        return new UserRenameController(_idp, null, _settings, _shared, null, null, null, _data, _data);
    }

    [Test]
    public async Task Rename_ChangesTheStore_EveryOwner_AndMovesTheUsersFolder()
    {
        Guid bob = await _idp.CreateUserAsync(new RetroUser { Username = "bob", DisplayName = "bob" });
        await _idp.CreateUserAsync(new RetroUser { Username = "eve", DisplayName = "eve" });
        Own("users/bob/econet/notes.txt", "bob");
        Own("users/bob/econet", "bob");
        Own("public/game.atr", "BOB");
        Own("public/eve.txt", "eve");

        ActionResult<ApiResponse<RenameUserResultDto>> answer = await Make().Rename(bob.ToString(), new RenameUserRequest { NewName = "robert" });

        Assert.That(answer.Result, Is.InstanceOf<OkObjectResult>());
        RenameUserResultDto result = ((ApiResponse<RenameUserResultDto>)((OkObjectResult)answer.Result!).Value!).Data!;
        Assert.That(result.NotChanged, Is.Empty, result.NotChanged.Count == 0 ? string.Empty : result.NotChanged[0].Path + ": " + result.NotChanged[0].Reason);
        Assert.That(result.OwnersChanged, Is.EqualTo(3));
        Assert.That(result.FoldersMoved.Count, Is.EqualTo(1));
        Assert.That(Directory.Exists(Path.Combine(_root, "users", "bob")), Is.False);
        Assert.That(OwnerOf("users/robert/econet/notes.txt"), Is.EqualTo("robert"));
        Assert.That(OwnerOf("users/robert/econet"), Is.EqualTo("robert"));
        Assert.That(OwnerOf("public/game.atr"), Is.EqualTo("robert"));
        Assert.That(OwnerOf("public/eve.txt"), Is.EqualTo("eve"));
        Assert.That((await _idp.GetUserByUsernameAsync("robert"))?.UserId, Is.EqualTo(bob));
        Assert.That(await _idp.GetUserByUsernameAsync("bob"), Is.Null, "the old name is free again");
    }

    [Test]
    public async Task Rename_ToANameThatExists_IsRefused_AndNothingChanges()
    {
        Guid bob = await _idp.CreateUserAsync(new RetroUser { Username = "bob" });
        await _idp.CreateUserAsync(new RetroUser { Username = "eve" });
        Own("public/game.atr", "bob");

        ActionResult<ApiResponse<RenameUserResultDto>> answer = await Make().Rename(bob.ToString(), new RenameUserRequest { NewName = "EVE" });

        Assert.That(answer.Result, Is.InstanceOf<ConflictObjectResult>());
        Assert.That(OwnerOf("public/game.atr"), Is.EqualTo("bob"));
        Assert.That((await _idp.GetUserByUsernameAsync("bob"))?.UserId, Is.EqualTo(bob));
        Assert.That(Directory.Exists(Path.Combine(_root, "users", "bob")), Is.True);
    }
}
