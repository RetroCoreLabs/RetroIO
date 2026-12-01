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
/// The safer TNFS login settings (PLAN item 3b, Ronny 2026-12-01) through the management API: the
/// server's address ranges and anonymous switch, and each user's TNFS password and address ranges.
/// The passwords are made-up test words.
/// </summary>
[TestFixture]
public class TnfsLoginSettingsTests
{
    private string _folder = null!;

    [SetUp]
    public void SetUp()
    {
        _folder = Path.Combine(Path.GetTempPath(), "tnfs-login-api-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_folder);
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, true);
        }
    }

    /// <summary>
    /// The server ranges and the anonymous switch reach tnfs-config.json, the file the server loads;
    /// the defaults are every address and anonymous allowed.
    /// </summary>
    [Test]
    public void TheServerRangesAndAnonymousSwitch_AreWhatTheServerLoads()
    {
        SettingsController controller = new SettingsController(NullLogger<SettingsController>.Instance, _folder, _folder);
        TnfsSettingsDto before = ((ApiResponse<TnfsSettingsDto>)((OkObjectResult)controller.GetTnfsSettings().Result!).Value!).Data!;
        Assert.That(before.AllowedAddresses, Is.Empty);
        Assert.That(before.AllowAnonymous, Is.True);

        UpdateTnfsSettingsRequest request = new UpdateTnfsSettingsRequest
        {
            AllowedAddresses = new List<string> { "192.168.1.0/24", "fd00::/8" },
            AllowAnonymous = false,
        };
        Assert.That(controller.UpdateTnfsSettings(request).Result, Is.InstanceOf<OkObjectResult>());

        RetroIO.Server.Hosting.Configuration.TnfsServerConfiguration loaded =
            RetroIO.Server.Hosting.ProtocolConfigurationLoader.LoadTnfsConfiguration(
                _folder, new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
        Assert.That(loaded.AllowedAddresses, Is.EqualTo(new[] { "192.168.1.0/24", "fd00::/8" }));
        Assert.That(loaded.AllowAnonymous, Is.False);
    }

    /// <summary>
    /// A range that cannot be read refuses the change.
    /// </summary>
    [Test]
    public void ABadServerRange_IsRefused()
    {
        SettingsController controller = new SettingsController(NullLogger<SettingsController>.Instance, _folder, _folder);

        UpdateTnfsSettingsRequest request = new UpdateTnfsSettingsRequest { AllowedAddresses = new List<string> { "192.168.1.5/24" } };

        Assert.That(controller.UpdateTnfsSettings(request).Result, Is.InstanceOf<BadRequestObjectResult>());
    }

    /// <summary>
    /// A user's TNFS password is set at create, changed, cleared, never sent back, and only the
    /// TNFS password is checked as one; the user's ranges are kept and returned.
    /// </summary>
    [Test]
    public async Task AUsersTnfsPasswordAndRanges_AreSetChangedAndCleared()
    {
        using JsonRetroIDP idp = new JsonRetroIDP(Path.Combine(_folder, "users.json"), Path.Combine(_folder, "groups.json"));
        UsersController controller = new UsersController(idp, NullLogger<UsersController>.Instance);

        ActionResult<ApiResponse<UserDto>> created = await controller.CreateUser(new CreateUserRequest
        {
            Username = "ann",
            Password = "main-test-word",
            TnfsPassword = "tnfs-test-word",
            TnfsAllowedAddresses = new List<string> { "10.0.0.0/8" },
        });
        UserDto user = ((ApiResponse<UserDto>)((OkObjectResult)created.Result!).Value!).Data!;
        Guid id = Guid.Parse(user.UserId);
        Assert.That(user.TnfsPasswordSet, Is.True);
        Assert.That(user.TnfsAllowedAddresses, Is.EqualTo(new[] { "10.0.0.0/8" }));
        Assert.That(await idp.VerifyTnfsPasswordAsync(id, "tnfs-test-word"), Is.True);
        Assert.That(await idp.VerifyTnfsPasswordAsync(id, "main-test-word"), Is.False, "the main password is not a TNFS password");

        await controller.UpdateUser(user.UserId, new UpdateUserRequest { NewTnfsPassword = "other-test-word", TnfsAllowedAddresses = new List<string>() });
        Assert.That(await idp.VerifyTnfsPasswordAsync(id, "other-test-word"), Is.True);
        Assert.That((await idp.GetUserAsync(id))!.TnfsAllowedAddresses, Is.Empty);

        ActionResult<ApiResponse<UserDto>> cleared = await controller.UpdateUser(user.UserId, new UpdateUserRequest { ClearTnfsPassword = true });
        Assert.That(((ApiResponse<UserDto>)((OkObjectResult)cleared.Result!).Value!).Data!.TnfsPasswordSet, Is.False);
        Assert.That(await idp.VerifyTnfsPasswordAsync(id, "other-test-word"), Is.False);

        Assert.That((await controller.UpdateUser(user.UserId, new UpdateUserRequest { TnfsAllowedAddresses = new List<string> { "nonsense" } })).Result,
            Is.InstanceOf<BadRequestObjectResult>());
    }
}
