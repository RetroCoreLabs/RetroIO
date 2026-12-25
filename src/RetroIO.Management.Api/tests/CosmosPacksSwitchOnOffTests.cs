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
/// The COSMOS file server is switched on and off while RetroServer runs, through the same call RetroAdmin makes
/// (PUT api/v1/xmsgnode/settings), and the pack list (GET api/v1/cosmos-packs) follows it, in a whole RetroServer.
/// </summary>
/// <remarks>
/// Found 2026-12-25: the pack list was made only when RetroServer started, so a file server switched on later had no
/// packs and RetroAdmin's "ND disk packs" page said it was off. The management client also threw the server's own
/// error text away on that answer. Not run in parallel: the data folder is chosen by the RETROFS_DATA_PATH environment
/// variable, which is the same for the whole test process.
/// </remarks>
[TestFixture]
[NonParallelizable]
public sealed class CosmosPacksSwitchOnOffTests
{
    private string _data = string.Empty;
    private string? _oldDataPath;

    [SetUp]
    public void SetUp()
    {
        _data = Path.Combine(Path.GetTempPath(), "retroio-cosmos-onoff-" + Guid.NewGuid().ToString("N"));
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

    /// <summary>
    /// Off at start: the pack list answers with the server's own words, and the client passes them on. Switched on: the
    /// pack list has the file server's folder at once. Switched off: the server's words again.
    /// </summary>
    [Test]
    public async Task FileServerSwitchedOnWhileRunning_HasPacksAtOnce_AndOffSaysSoInTheServersWords()
    {
        string folder = Path.Combine(_data, "cosmos");
        Directory.CreateDirectory(folder);
        await using WebApplication app = await StartServerAsync();
        using ManagementApiClient client = MakeClient(app);

        ApiResponse<List<CosmosPackDto>>? offAtStart = await client.GetCosmosPacksAsync();
        Assert.That(offAtStart, Is.Not.Null, "the server's answer reaches the caller, not null");
        Assert.That(offAtStart!.Success, Is.False);
        Assert.That(offAtStart.Error?.Message, Does.Contain("COSMOS file server is not running"), "the server's own words");

        ApiResponse<XmsgNodeSettingsDto>? node = await client.GetXmsgNodeSettingsAsync();
        Assert.That(node?.Data, Is.Not.Null);
        node!.Data!.FileServerEnabled = true;
        node.Data.FileServerProvider = "native";
        node.Data.FileServerUri = folder;
        ApiResponse<XmsgNodeSettingsDto>? saved = await client.UpdateXmsgNodeSettingsAsync(node.Data);
        Assert.That(saved?.Success, Is.True, saved?.Error?.Message);

        ApiResponse<List<CosmosPackDto>>? on = await client.GetCosmosPacksAsync();
        Assert.That(on, Is.Not.Null);
        Assert.That(on!.Success, Is.True, on.Error?.Message);
        Assert.That(on.Data!.Count, Is.EqualTo(1), "the file server's own folder is its one pack");

        saved!.Data!.FileServerEnabled = false;
        ApiResponse<XmsgNodeSettingsDto>? savedOff = await client.UpdateXmsgNodeSettingsAsync(saved.Data);
        Assert.That(savedOff?.Success, Is.True, savedOff?.Error?.Message);

        ApiResponse<List<CosmosPackDto>>? off = await client.GetCosmosPacksAsync();
        Assert.That(off, Is.Not.Null);
        Assert.That(off!.Success, Is.False, "switched off: no packs");
        Assert.That(off.Error?.Message, Does.Contain("COSMOS file server is not running"));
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
            EnableXmsgNode = true,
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

    private static ManagementApiClient MakeClient(WebApplication app)
    {
        ManagementTokenService tokens = app.Services.GetRequiredService<ManagementTokenService>();
        RetroUser admin = new RetroUser { UserId = Guid.NewGuid(), Username = "ADMIN", IsAdmin = true };
        HttpClient http = app.GetTestClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.Issue(admin).Token);
        return new ManagementApiClient(http);
    }
}
