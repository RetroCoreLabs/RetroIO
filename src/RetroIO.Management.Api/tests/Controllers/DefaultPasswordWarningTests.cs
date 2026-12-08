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

namespace RetroIO.Management.Api.Tests.Controllers;

/// <summary>
/// The list RetroAdmin warns from: built-in accounts that still take the public default password.
/// </summary>
/// <remarks>
/// Ronny, 2026-12-08: the default password is warned about, never forced to change.
/// </remarks>
[TestFixture]
public class DefaultPasswordWarningTests
{
    private string _dir = string.Empty;

    [SetUp]
    public void SetUp()
    {
        _dir = Path.Combine(Path.GetTempPath(), "default-password-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    [TearDown]
    public void TearDown()
    {
        Directory.Delete(_dir, true);
    }

    [Test]
    public async Task TheAdminIsListed_WhileItKeepsTheDefault_AndNotOnceItHasItsOwn()
    {
        using JsonRetroIDP idp = new JsonRetroIDP(Path.Combine(_dir, "users.json"), Path.Combine(_dir, "groups.json"));
        await idp.CreateUserAsync(WellKnownPrincipals.CreateAdminPrincipal());
        await idp.SetPasswordAsync(WellKnownPrincipals.AdminUserId, "retroadmin");
        SecurityController controller = new SecurityController(_dir);

        Assert.That(await Names(controller, idp), Is.EqualTo(new[] { WellKnownPrincipals.AdminUsername }));

        await idp.SetPasswordAsync(WellKnownPrincipals.AdminUserId, "something-of-its-own");
        Assert.That(await Names(controller, idp), Is.Empty);
    }

    private static async Task<string[]> Names(SecurityController controller, IRetroIDP idp)
    {
        ActionResult<ApiResponse<string[]>> result = await controller.GetDefaultPasswordAccounts(idp, CancellationToken.None);
        OkObjectResult ok = (OkObjectResult)result.Result!;
        return ((ApiResponse<string[]>)ok.Value!).Data!;
    }
}
