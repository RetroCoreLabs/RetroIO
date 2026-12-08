//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using RetroIO.Identity;
using RetroIO.Management.Api.Controllers;
using RetroIO.Management.Contracts;

namespace RetroIO.Management.Api.Tests.Controllers;

/// <summary>
/// The new rights through the API (Ronny, 2026-12-08): a user's own setting as allow, refuse or groups, and a
/// group's grants.
/// </summary>
[TestFixture]
public class RightsWordsApiTests
{
    private string _dir = string.Empty;
    private JsonRetroIDP _idp = null!;

    [SetUp]
    public void SetUp()
    {
        _dir = Path.Combine(Path.GetTempPath(), "rights-words-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _idp = new JsonRetroIDP(Path.Combine(_dir, "users.json"), Path.Combine(_dir, "groups.json"));
    }

    [TearDown]
    public void TearDown()
    {
        _idp.Dispose();
        Directory.Delete(_dir, true);
    }

    [Test]
    public async Task ANewUser_HasEveryRightLeftToTheGroups_AndAnUpdateChangesOnlyTheWordsSent()
    {
        UsersController users = new UsersController(_idp, NullLogger<UsersController>.Instance);
        UserDto created = Data(await users.CreateUser(new CreateUserRequest { Username = "ALICE", Password = "pw" }));
        Assert.That(created.XmsgConsole, Is.EqualTo("groups"));
        Assert.That(created.X25Call, Is.EqualTo("groups"));

        UserDto updated = Data(await users.UpdateUser(created.UserId, new UpdateUserRequest { XmsgConsole = "allow", X25Call = "refuse" }));
        Assert.That(updated.XmsgConsole, Is.EqualTo("allow"));
        Assert.That(updated.X25Call, Is.EqualTo("refuse"));
        Assert.That(updated.XmsgFileServer, Is.EqualTo("groups"), "A word left out keeps the value");

        RetroUser? stored = await _idp.GetUserByUsernameAsync("ALICE");
        Assert.That(stored!.AllowXmsgConsole, Is.True);
        Assert.That(stored.AllowX25Call, Is.False);
        Assert.That(stored.AllowXmsgFileServer, Is.Null);
    }

    [Test]
    public async Task AWordThatIsNotARightSetting_IsRefused_AndNothingChanges()
    {
        UsersController users = new UsersController(_idp, NullLogger<UsersController>.Instance);
        UserDto created = Data(await users.CreateUser(new CreateUserRequest { Username = "BOB", Password = "pw" }));

        ActionResult<ApiResponse<UserDto>> refused = await users.UpdateUser(created.UserId, new UpdateUserRequest { XmsgSync = "yes" });
        Assert.That(refused.Result, Is.InstanceOf<BadRequestObjectResult>());
        Assert.That((await _idp.GetUserByUsernameAsync("BOB"))!.AllowXmsgSync, Is.Null);
    }

    [Test]
    public async Task AGroupsGrants_AreSaved()
    {
        Guid id = await _idp.CreateGroupAsync(new RetroGroup { GroupName = "ND" });
        GroupsController groups = new GroupsController(_idp, NullLogger<GroupsController>.Instance);

        ActionResult<ApiResponse<GroupDto>> result = await groups.SetGroupRights(id.ToString(), new GroupRightsRequest { GrantsXmsgConsole = true });
        GroupDto dto = ((ApiResponse<GroupDto>)((OkObjectResult)result.Result!).Value!).Data!;
        Assert.That(dto.GrantsXmsgConsole, Is.True);
        Assert.That(dto.GrantsXmsgFileServer, Is.False);
        Assert.That((await _idp.GetGroupAsync(id))!.GrantsXmsgConsole, Is.True);
    }

    private static UserDto Data(ActionResult<ApiResponse<UserDto>> result)
    {
        ObjectResult ok = (ObjectResult)result.Result!;
        return ((ApiResponse<UserDto>)ok.Value!).Data!;
    }
}
