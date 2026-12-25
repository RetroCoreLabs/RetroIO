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
using RetroIO.Management.Api.Controllers;
using RetroIO.Management.Client;
using RetroIO.Management.Contracts;
using RetroIO.Server;
using RetroIO.Server.Hosting;
using RetroIO.Server.Hosting.Configuration;

namespace RetroIO.Management.Api.Tests;

/// <summary>
/// The X.25 switch is switched on and off while RetroServer runs, through the same call RetroAdmin's Modules page makes
/// (PUT api/v1/x25switch/settings), in a whole RetroServer (protocol servers plus management API).
/// </summary>
/// <remarks>
/// Found 2026-12-25 (Ronny): on a fresh install the switch could not be switched on at all. With no configuration file
/// set the server refused, and RetroAdmin shows the page where the file is set only while the switch is on. With a file
/// that could not be read the server answered HTTP 500 with no words. Not run in parallel: the data folder is chosen by
/// the RETROFS_DATA_PATH environment variable, which is the same for the whole test process.
/// </remarks>
[TestFixture]
[NonParallelizable]
public sealed class X25SwitchOnOffTests
{
    private string _data = string.Empty;
    private string? _oldDataPath;

    [SetUp]
    public void SetUp()
    {
        _data = Path.Combine(Path.GetTempPath(), "retroio-x25-onoff-" + Guid.NewGuid().ToString("N"));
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
    /// A fresh install: x25switch-config.json says off and names no file. Switching the switch on starts it at once,
    /// with its own file made in the data folder, and switching it off stops it again.
    /// </summary>
    [Test]
    public async Task FreshInstall_SwitchedOn_StartsAtOnce_WithItsOwnFile_AndOffStopsIt()
    {
        await using WebApplication app = await StartServerAsync();
        using ManagementApiClient client = MakeClient(app);

        ApiResponse<X25SwitchSettingsDto>? before = await client.GetX25SwitchSettingsAsync();
        Assert.That(before, Is.Not.Null);
        Assert.That(before!.Success, Is.True);
        Assert.That(before.Data!.Enabled, Is.False, "a fresh install has the switch off");
        Assert.That(before.Data.ConfigFile, Is.Empty, "a fresh install names no configuration file");

        // What the Modules page sends: the settings it read, with Enabled turned on.
        before.Data.Enabled = true;
        ApiResponse<X25SwitchSettingsDto>? on = await client.UpdateX25SwitchSettingsAsync(before.Data);

        Assert.That(on, Is.Not.Null);
        Assert.That(on!.Success, Is.True, on.Error?.Message);
        Assert.That(on.Data!.Running, Is.True, "switched on: the switch runs at once, without a restart");
        Assert.That(on.Data.ConfigFile, Is.EqualTo(X25SwitchController.DefaultConfigFile));
        Assert.That(File.Exists(Path.Combine(_data, X25SwitchController.DefaultConfigFile)), Is.True,
            "the switch's own file is made in the data folder");

        ApiResponse<X25SwitchLiveDto>? live = await client.GetX25SwitchLiveAsync(0);
        Assert.That(live, Is.Not.Null);
        Assert.That(live!.Data!.Running, Is.True, "the live view sees the running switch");
        Assert.That(live.Data.Name, Is.EqualTo("RetroServer"));

        X25SwitchServerConfiguration saved = ReadSettings();
        Assert.That(saved.Enabled, Is.True, "switched on: saved in x25switch-config.json");
        Assert.That(saved.ConfigFile, Is.EqualTo(X25SwitchController.DefaultConfigFile));

        on.Data.Enabled = false;
        ApiResponse<X25SwitchSettingsDto>? off = await client.UpdateX25SwitchSettingsAsync(on.Data);
        Assert.That(off, Is.Not.Null);
        Assert.That(off!.Success, Is.True, off.Error?.Message);
        Assert.That(off.Data!.Running, Is.False, "switched off: the switch stops at once");
        Assert.That(ReadSettings().Enabled, Is.False);
    }

    /// <summary>
    /// A configuration file the switch refuses: switching it on answers with an error that says why, never HTTP 500 with
    /// no words, and the switch does not run.
    /// </summary>
    [Test]
    public async Task SwitchedOn_WithAFileTheSwitchRefuses_AnswersWithTheReason()
    {
        File.WriteAllLines(Path.Combine(_data, "bad.conf"), new[] { "[switch]", "max_calls = -1" });
        await using WebApplication app = await StartServerAsync();
        using ManagementApiClient client = MakeClient(app);

        ApiResponse<X25SwitchSettingsDto>? on = await client.UpdateX25SwitchSettingsAsync(
            new X25SwitchSettingsDto { Enabled = true, ConfigFile = "bad.conf", BindAddress = "127.0.0.1" });

        Assert.That(on, Is.Not.Null);
        Assert.That(on!.Success, Is.False, "the switch did not start, so the answer is an error");
        Assert.That(on.Error, Is.Not.Null);
        Assert.That(on.Error!.Message, Does.Contain("did not start"));
        Assert.That(on.Error.Message, Does.Contain("max_calls"), "the reason names the key the switch refused");

        ApiResponse<X25SwitchSettingsDto>? now = await client.GetX25SwitchSettingsAsync();
        Assert.That(now!.Data!.Running, Is.False);
        Assert.That(now.Data.FailureReason, Does.Contain("max_calls"), "the settings page shows the same reason");
    }

    private X25SwitchServerConfiguration ReadSettings()
    {
        return ProtocolConfigurationLoader.ReadSettingsFile(
            _data, ProtocolConfigurationLoader.X25SwitchConfigurationFileName, X25SwitchServerConfiguration.GetDefault);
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
            EnableX25Switch = true,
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
