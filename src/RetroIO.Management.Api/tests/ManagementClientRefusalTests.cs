//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Net.Http;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using RetroIO.Identity;
using RetroIO.Management.Api.Authentication;
using RetroIO.Management.Client;
using RetroIO.Management.Contracts;
using RetroIO.Server;

namespace RetroIO.Management.Api.Tests;

/// <summary>
/// C7 (Ronny, 2026-12-12): the management client tells "not logged in" (401) apart from "logged in, but this user has no
/// right" (403), in the probe and in the text of a failed call.
/// </summary>
/// <remarks>
/// Not run in parallel: the data folder is chosen by the RETROFS_DATA_PATH environment variable.
/// </remarks>
[TestFixture]
[NonParallelizable]
public sealed class ManagementClientRefusalTests
{
    private string _data = string.Empty;
    private string? _oldDataPath;

    [SetUp]
    public void SetUp()
    {
        _data = Path.Combine(Path.GetTempPath(), "retroio-client-refusal-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_data);
        _oldDataPath = Environment.GetEnvironmentVariable("RETROFS_DATA_PATH");
        Environment.SetEnvironmentVariable("RETROFS_DATA_PATH", _data);
    }

    [TearDown]
    public void TearDown()
    {
        Environment.SetEnvironmentVariable("RETROFS_DATA_PATH", _oldDataPath);
        try
        {
            Directory.Delete(_data, true);
        }
        catch (IOException)
        {
            // A log file can still be open for a moment; the folder is under the temp folder.
        }
    }

    [Test]
    public async Task NoLogin_And_NoRight_AreToldApart()
    {
        await using WebApplication app = await StartServerAsync();

        using HttpClient anonymousHttp = app.GetTestClient();
        using ManagementApiClient anonymous = new ManagementApiClient(anonymousHttp);
        Assert.That(await anonymous.ProbeAsync(), Is.EqualTo(ManagementApiClient.ProbeResult.NeedsCredentials));
        string? anonymousSaid = null;
        anonymous.RequestFailed += (string operation, Exception ex) => anonymousSaid = ex.Message;
        await anonymous.GetProtocolServersAsync();
        Assert.That(anonymousSaid, Does.Contain("not logged in"), "a 401 says there is no login");

        ManagementTokenService tokens = app.Services.GetRequiredService<ManagementTokenService>();
        RetroUser plain = new RetroUser { UserId = Guid.NewGuid(), Username = "PLAIN", IsAdmin = false };
        using HttpClient plainHttp = app.GetTestClient();
        plainHttp.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.Issue(plain).Token);
        using ManagementApiClient user = new ManagementApiClient(plainHttp);
        Assert.That(await user.ProbeAsync(), Is.EqualTo(ManagementApiClient.ProbeResult.NoRight));
        string? userSaid = null;
        user.RequestFailed += (string operation, Exception ex) => userSaid = ex.Message;
        await user.GetProtocolServersAsync();
        Assert.That(userSaid, Does.Contain("no right"), "a 403 says the user is logged in but may not do it");
    }

    private static async Task<WebApplication> StartServerAsync()
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        RetroServerOptions options = new RetroServerOptions
        {
            EnableTnfs = false,
            EnableEconet = false,
            EnableDriveWire = false,
            EnableXmsgHub = false,
            EnableDialUp = false,
            EnableXmsgNode = false,
            EnableManagementApi = true,
            EnableSwagger = false,
            PrintBanners = false,
        };
        builder.Services.AddRetroServer(builder.Configuration, builder.Logging, options);
        WebApplication app = builder.Build();
        app.UseRetroServer(options);
        app.MapRetroServer(options);
        await app.StartAsync();
        return app;
    }
}
