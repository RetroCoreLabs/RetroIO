//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Moq;
using RetroIO.Identity;
using RetroIO.Management.Api.Controllers;
using RetroIO.Management.Contracts;
using RetroIO.Protocols.Econet.FileServer.Users;

namespace RetroIO.Management.Api.Tests.Controllers;

/// <summary>
/// The Econet free space and low privilege of a user, set and read through the users API, against the
/// real JSON identity store in a temp folder. They are the same values the Econet file server uses
/// (Level 3 PWFREE and LOPRIV).
/// </summary>
[TestFixture]
public class EconetUserFieldsTests
{
    private string _folder = null!;
    private JsonRetroIDP _idp = null!;
    private UsersController _controller = null!;

    [SetUp]
    public void SetUp()
    {
        _folder = Path.Combine(Path.GetTempPath(), "retroio-econet-fields-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_folder);
        _idp = new JsonRetroIDP(Path.Combine(_folder, "users.json"), Path.Combine(_folder, "groups.json"));
        _controller = new UsersController(_idp, new Mock<ILogger<UsersController>>().Object);
    }

    [TearDown]
    public void TearDown()
    {
        _idp.Dispose();
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, true);
        }
    }

    [Test]
    public async Task ANewUser_GetsLevel3sFreeSpace_AndNormalPrivilege()
    {
        UserDto user = Data(await _controller.CreateUser(new CreateUserRequest { Username = "acorn", Password = "password123" }));

        Assert.That(user.EconetFreeSpace, Is.EqualTo(263172u));
        Assert.That(user.EconetLowPrivilege, Is.False);
        Assert.That(user.EconetLocked, Is.False);
    }

    [Test]
    public async Task EconetLocked_IsStoredWhereTheFileServerReadsIt_AndCanBeCleared()
    {
        UserDto user = Data(await _controller.CreateUser(new CreateUserRequest { Username = "acorn", Password = "password123", EconetLocked = true }));
        Assert.That(user.EconetLocked, Is.True);
        RetroUser stored = (await _idp.GetUserAsync(Guid.Parse(user.UserId)))!;
        Assert.That(stored.Metadata[EconetMetadataKeys.Locked], Is.EqualTo("true"));

        UserDto kept = Data(await _controller.UpdateUser(user.UserId, new UpdateUserRequest { EconetFreeSpace = 10 }));
        Assert.That(kept.EconetLocked, Is.True, "a field left out keeps its value");

        UserDto cleared = Data(await _controller.UpdateUser(user.UserId, new UpdateUserRequest { EconetLocked = false }));
        Assert.That(cleared.EconetLocked, Is.False);
        stored = (await _idp.GetUserAsync(Guid.Parse(user.UserId)))!;
        Assert.That(stored.Metadata[EconetMetadataKeys.Locked], Is.EqualTo("false"));
    }

    [Test]
    public async Task CreateAndUpdate_StoreTheValues_WhereTheFileServerReadsThem()
    {
        UserDto user = Data(await _controller.CreateUser(new CreateUserRequest
        {
            Username = "acorn",
            Password = "password123",
            EconetFreeSpace = 1000,
            EconetLowPrivilege = true,
        }));
        Assert.That(user.EconetFreeSpace, Is.EqualTo(1000u));
        Assert.That(user.EconetLowPrivilege, Is.True);

        UserDto updated = Data(await _controller.UpdateUser(user.UserId, new UpdateUserRequest { EconetFreeSpace = 5000 }));
        Assert.That(updated.EconetFreeSpace, Is.EqualTo(5000u));
        Assert.That(updated.EconetLowPrivilege, Is.True, "a field left out keeps its value");

        RetroUser stored = (await _idp.GetUserAsync(Guid.Parse(user.UserId)))!;
        Assert.That(stored.Metadata[EconetMetadataKeys.FreeSpace], Is.EqualTo("5000"));
        Assert.That(stored.Metadata[EconetMetadataKeys.LowPrivilege], Is.EqualTo("true"));
    }

    private static T Data<T>(ActionResult<ApiResponse<T>> result)
    {
        return ((ApiResponse<T>)((OkObjectResult)result.Result!).Value!).Data!;
    }

    [Test]
    public async Task EconetPlaces_RoundTrip_AndAreWhatAnEconetLoginReads()
    {
        UserDto user = Data(await _controller.CreateUser(new CreateUserRequest
        {
            Username = "acorn",
            Password = "password123",
            EconetHome = "$.ACORN",
            EconetLibrary = "$.TOOLS",
            EconetHomeDisc = 1,
            EconetDiscs = 3,
        }));
        Assert.That(user.EconetHome, Is.EqualTo("$.ACORN"));
        Assert.That(user.EconetLibrary, Is.EqualTo("$.TOOLS"));
        Assert.That(user.EconetHomeDisc, Is.EqualTo(1));
        Assert.That(user.EconetDiscs, Is.EqualTo(3));

        // The values sit under the keys *SETHOME, *SETLIB and *DISCMASK write, so the profile the
        // file server builds at login carries them.
        RetroUser stored = (await _idp.GetUserAsync(Guid.Parse(user.UserId)))!;
        EconetUserProfile profile = EconetUserProfile.FromRetroUser(stored);
        Assert.That(profile.Home, Is.EqualTo("$.ACORN"));
        Assert.That(profile.Lib, Is.EqualTo("$.TOOLS"));
        Assert.That(profile.HomeDisc, Is.EqualTo(1));
        Assert.That(profile.DiscMask, Is.EqualTo(3));

        UserDto updated = Data(await _controller.UpdateUser(user.UserId, new UpdateUserRequest { EconetHome = "$.OTHER", EconetDiscs = 65535 }));
        Assert.That(updated.EconetHome, Is.EqualTo("$.OTHER"));
        Assert.That(updated.EconetLibrary, Is.EqualTo("$.TOOLS"), "a field left out keeps its value");
        Assert.That(updated.EconetDiscs, Is.EqualTo(65535));

        // An empty folder removes the stored one, so the login default applies again.
        UserDto cleared = Data(await _controller.UpdateUser(user.UserId, new UpdateUserRequest { EconetHome = string.Empty }));
        Assert.That(cleared.EconetHome, Is.EqualTo("$"));
    }

    [Test]
    public async Task EconetPlaces_ShowWhatABbcCommandStored()
    {
        UserDto user = Data(await _controller.CreateUser(new CreateUserRequest { Username = "acorn", Password = "password123" }));
        EconetUserDirectory directory = new EconetUserDirectory(_idp);
        Assert.That(directory.TrySetHome(Guid.Parse(user.UserId), "$.FROMBBC"), Is.True);
        Assert.That(directory.TrySetDiscMask(Guid.Parse(user.UserId), 5), Is.True);

        UserDto read = Data(await _controller.UpdateUser(user.UserId, new UpdateUserRequest()));

        Assert.That(read.EconetHome, Is.EqualTo("$.FROMBBC"));
        Assert.That(read.EconetDiscs, Is.EqualTo(5));
    }
}
