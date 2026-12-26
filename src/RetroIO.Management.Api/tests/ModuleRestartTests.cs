//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using RetroIO.Identity;
using RetroIO.Management.Api.Authentication;
using RetroIO.Management.Client;
using RetroIO.Management.Contracts;
using RetroIO.Server;
using RetroIO.Server.Hosting;
using RetroIO.Server.Hosting.Configuration;

namespace RetroIO.Management.Api.Tests;

/// <summary>
/// The one restart call every module has (api/v1/server/protocols/{name}/restart, the common module structure,
/// 2026-12-26): it stops the module and starts it again with the settings saved since, while RetroServer keeps running.
/// Shown with the DriveWire server in a whole RetroServer.
/// </summary>
/// <remarks>
/// Not run in parallel: the data folder is chosen by the RETROFS_DATA_PATH environment variable, which is the same for
/// the whole test process.
/// </remarks>
[TestFixture]
[NonParallelizable]
public sealed class ModuleRestartTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(20);

    private string _data = string.Empty;
    private string? _oldDataPath;

    [SetUp]
    public void SetUp()
    {
        _data = Path.Combine(Path.GetTempPath(), "retroio-module-restart-" + Guid.NewGuid().ToString("N"));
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
    public async Task DriveWire_SavedPortChange_IsUsedAfterRestart_WithoutRestartingRetroServer()
    {
        int first = FreeTcpPort();
        WriteDriveWireConfig(enabled: true, first);
        await using WebApplication app = await StartServerAsync();
        using ManagementApiClient client = MakeClient(app);
        Assert.That(await WaitUntilAsync(first, true), Is.True, "DriveWire listens on the first port");

        int second = FreeTcpPort();
        WriteDriveWireConfig(enabled: true, second);
        ApiResponse<ProtocolServerStateDto>? answer = await client.RestartProtocolAsync("drivewire");

        Assert.That(answer, Is.Not.Null);
        Assert.That(answer!.Success, Is.True, answer.Error?.Message);
        Assert.That(answer.Data!.Running, Is.True);
        Assert.That(answer.Data.State, Is.EqualTo("Running"));
        Assert.That(await CanConnectAsync(second), Is.True, "the restarted server listens on the saved port");
        Assert.That(await CanConnectAsync(first), Is.False, "and no longer on the old one");
    }

    [Test]
    public async Task DriveWire_SwitchedOff_IsNotRestarted_AndSaysToSwitchItOn()
    {
        WriteDriveWireConfig(enabled: false, FreeTcpPort());
        await using WebApplication app = await StartServerAsync();
        using ManagementApiClient client = MakeClient(app);

        ApiResponse<ProtocolServerStateDto>? answer = await client.RestartProtocolAsync("drivewire");

        Assert.That(answer, Is.Not.Null);
        Assert.That(answer!.Success, Is.False);
        Assert.That(answer.Error!.Message, Does.Contain("switched off"));
    }

    [Test]
    public async Task DriveWire_RestartOntoATakenPort_ReportsFailedWithTheReason_AndTheApiKeepsAnswering()
    {
        int first = FreeTcpPort();
        WriteDriveWireConfig(enabled: true, first);
        await using WebApplication app = await StartServerAsync();
        using ManagementApiClient client = MakeClient(app);
        Assert.That(await WaitUntilAsync(first, true), Is.True);

        TcpListener holder = new TcpListener(IPAddress.Loopback, 0);
        holder.Start();
        try
        {
            int taken = ((IPEndPoint)holder.LocalEndpoint).Port;
            WriteDriveWireConfig(enabled: true, taken);
            ApiResponse<ProtocolServerStateDto>? answer = await client.RestartProtocolAsync("drivewire");
            Assert.That(answer, Is.Not.Null);
            Assert.That(answer!.Success, Is.False);
            Assert.That(answer.Error!.Message, Does.Contain(taken.ToString(System.Globalization.CultureInfo.InvariantCulture)));

            ApiResponse<List<ProtocolServerStateDto>>? list = await client.GetProtocolServersAsync();
            Assert.That(list, Is.Not.Null);
            Assert.That(list!.Success, Is.True, "the management API still answers");
            ProtocolServerStateDto driveWire = Find(list.Data!, "drivewire");
            Assert.That(driveWire.State, Is.EqualTo("Failed"));
            Assert.That(driveWire.Running, Is.False);
            Assert.That(driveWire.FailureReason, Does.Contain("DriveWire cannot listen"));
            Assert.That(await CanConnectAsync(first), Is.False, "the old run was stopped");
        }
        finally
        {
            holder.Stop();
        }
    }

    [Test]
    public async Task DialUp_SavedPortChange_IsUsedAfterRestart_WithoutRestartingRetroServer()
    {
        int first = FreeTcpPort();
        WriteDialUpConfig(first);
        await using WebApplication app = await StartServerAsync(dialUp: true);
        using ManagementApiClient client = MakeClient(app);
        Assert.That(await WaitUntilAsync(first, true), Is.True, "dial-up listens on the first port");

        int second = FreeTcpPort();
        WriteDialUpConfig(second);
        ApiResponse<ProtocolServerStateDto>? answer = await client.RestartProtocolAsync("dialup");

        Assert.That(answer, Is.Not.Null);
        Assert.That(answer!.Success, Is.True, answer.Error?.Message);
        Assert.That(answer.Data!.State, Is.EqualTo("Running"));
        Assert.That(await CanConnectAsync(second), Is.True, "the restarted server listens on the saved port");
        Assert.That(await CanConnectAsync(first), Is.False, "and no longer on the old one");
    }

    [Test]
    public async Task X25Switch_SavedConfigurationChange_IsUsedAfterRestart_WithoutRestartingRetroServer()
    {
        int first = FreeTcpPort();
        WriteX25Config("a.conf", first);
        await using WebApplication app = await StartServerAsync(x25: true);
        using ManagementApiClient client = MakeClient(app);
        Assert.That(await WaitUntilAsync(first, true), Is.True, "the switch's console listens on the first port");

        int second = FreeTcpPort();
        WriteX25Config("b.conf", second);
        ApiResponse<ProtocolServerStateDto>? answer = await client.RestartProtocolAsync("x25switch");

        Assert.That(answer, Is.Not.Null);
        Assert.That(answer!.Success, Is.True, answer.Error?.Message);
        Assert.That(answer.Data!.State, Is.EqualTo("Running"));
        Assert.That(await CanConnectAsync(second), Is.True, "the restarted switch uses the saved configuration file");
        Assert.That(await CanConnectAsync(first), Is.False, "and the old one's console is closed");
    }

    [Test]
    public async Task Tnfs_SavedPortChange_IsUsedAfterRestart_WithoutRestartingRetroServer()
    {
        int first = FreeTcpPort();
        WriteTnfsConfig(first);
        await using WebApplication app = await StartServerAsync(tnfs: true);
        using ManagementApiClient client = MakeClient(app);
        Assert.That(await WaitUntilAsync(first, true), Is.True, "TNFS listens on the first port");

        int second = FreeTcpPort();
        WriteTnfsConfig(second);
        ApiResponse<ProtocolServerStateDto>? answer = await client.RestartProtocolAsync("tnfs");

        Assert.That(answer, Is.Not.Null);
        Assert.That(answer!.Success, Is.True, answer.Error?.Message);
        Assert.That(answer.Data!.State, Is.EqualTo("Running"));
        Assert.That(await CanConnectAsync(second), Is.True, "the restarted server listens on the saved port");
        Assert.That(await CanConnectAsync(first), Is.False, "and no longer on the old one");
    }

    [Test]
    public async Task AnUnknownProtocol_IsNotRestarted()
    {
        WriteDriveWireConfig(enabled: false, FreeTcpPort());
        await using WebApplication app = await StartServerAsync();
        using ManagementApiClient client = MakeClient(app);

        ApiResponse<ProtocolServerStateDto>? answer = await client.RestartProtocolAsync("gopher");

        Assert.That(answer, Is.Not.Null);
        Assert.That(answer!.Success, Is.False);
        Assert.That(answer.Error!.Message, Does.Contain("gopher"));
    }

    private void WriteDriveWireConfig(bool enabled, int port)
    {
        DriveWireServerConfiguration config = DriveWireServerConfiguration.GetDefault();
        config.Enabled = enabled;
        config.Port = port;
        config.BindAddress = "127.0.0.1";
        ProtocolConfigurationLoader.SaveSettingsFile(_data, ProtocolConfigurationLoader.DriveWireConfigurationFileName, config);
    }

    private void WriteDialUpConfig(int port)
    {
        DialUpServerConfiguration config = DialUpServerConfiguration.GetDefault();
        config.Enabled = true;
        config.Port = port;
        config.BindAddress = "127.0.0.1";
        ProtocolConfigurationLoader.SaveSettingsFile(_data, ProtocolConfigurationLoader.DialUpConfigurationFileName, config);
    }

    private void WriteX25Config(string fileName, int consolePort)
    {
        File.WriteAllLines(Path.Combine(_data, fileName), new[]
        {
            "[switch]",
            "dnic = 2340",
            "name = Restart Test",
            "mgmt_port = " + consolePort,
            "monitor_port = 0",
        });
        X25SwitchServerConfiguration config = X25SwitchServerConfiguration.GetDefault();
        config.Enabled = true;
        config.ConfigFile = fileName;
        config.BindAddress = "127.0.0.1";
        ProtocolConfigurationLoader.SaveSettingsFile(_data, ProtocolConfigurationLoader.X25SwitchConfigurationFileName, config);
    }

    private void WriteTnfsConfig(int tcpPort)
    {
        TnfsServerConfiguration config = TnfsServerConfiguration.GetDefault();
        config.Enabled = true;
        config.TcpPort = tcpPort;
        config.EnableTcp = true;
        config.EnableUdp = false;
        config.TcpBindAddresses = new List<string> { "127.0.0.1" };
        config.RootDirectory = Path.Combine(_data, "tnfs-root");
        Directory.CreateDirectory(config.RootDirectory);
        ProtocolConfigurationLoader.SaveSettingsFile(_data, ProtocolConfigurationLoader.TnfsConfigurationFileName, config);
    }

    private static async Task<WebApplication> StartServerAsync(bool dialUp = false, bool x25 = false, bool tnfs = false)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        RetroServerOptions options = new RetroServerOptions
        {
            EnableTnfs = tnfs,
            EnableEconet = false,
            EnableDriveWire = !dialUp && !x25 && !tnfs,
            EnableXmsgHub = false,
            EnableDialUp = dialUp,
            EnableXmsgNode = false,
            EnableX25Switch = x25,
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

    private static ProtocolServerStateDto Find(List<ProtocolServerStateDto> list, string name)
    {
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Name == name)
            {
                return list[i];
            }
        }

        Assert.Fail(name + " is not in the list of protocol servers");
        return null!;
    }

    private static async Task<bool> WaitUntilAsync(int port, bool answers)
    {
        Stopwatch clock = Stopwatch.StartNew();
        while (clock.Elapsed < Deadline)
        {
            if (await CanConnectAsync(port) == answers)
            {
                return true;
            }

            await Task.Delay(50);
        }

        return false;
    }

    private static async Task<bool> CanConnectAsync(int port)
    {
        using TcpClient probe = new TcpClient();
        try
        {
            using CancellationTokenSource limit = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await probe.ConnectAsync(IPAddress.Loopback, port, limit.Token);
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private static int FreeTcpPort()
    {
        TcpListener probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }
}
