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
    public async Task Econet_DefaultDiscNotInTheDiscList_RetroServerStillStarts_AndEconetSaysWhy()
    {
        // Ronny, 2026-12-26: a mistake in the disc settings must never stop RetroServer. Here the one listed disc is
        // WORK and the default disc is left at RetroSrv, which is not in the list.
        string work = Path.Combine(_data, "work-disc");
        Directory.CreateDirectory(work);
        EconetServerConfiguration econet = EconetServerConfiguration.GetDefault();
        econet.Enabled = true;
        econet.EnableUdp = false;
        econet.RootDirectory = Path.Combine(_data, "econet-root");
        econet.DiscName = "RetroSrv";
        econet.Discs = new List<EconetDiscConfiguration>
        {
            new EconetDiscConfiguration { Index = 0, AcornName = "WORK", Provider = "native", Uri = work },
        };
        ProtocolConfigurationLoader.SaveSettingsFile(_data, ProtocolConfigurationLoader.EconetConfigurationFileName, econet);
        int driveWirePort = FreeTcpPort();
        WriteDriveWireConfig(enabled: true, driveWirePort);

        await using WebApplication app = await StartServerAsync(econet: true);
        using ManagementApiClient client = MakeClient(app);

        ApiResponse<List<ProtocolServerStateDto>>? list = await client.GetProtocolServersAsync();
        Assert.That(list, Is.Not.Null);
        Assert.That(list!.Success, Is.True, list.Error?.Message);
        ProtocolServerStateDto state = Find(list.Data!, RetroIO.Management.Api.Services.ProtocolServerSwitches.Econet);
        Assert.That(state.State, Is.EqualTo("Failed"));
        Assert.That(state.FailureReason, Does.Contain("RetroSrv").And.Contain("WORK"), "the reason names the default disc and the listed discs");
        Assert.That(await WaitUntilAsync(driveWirePort, true), Is.True, "the other modules still start");
    }

    [Test]
    public async Task Econet_ADiscWhoseFolderIsMissing_IsShownOnItsRowWithTheReason_AndTheOtherDiscIsServed()
    {
        string work = Path.Combine(_data, "work-disc");
        Directory.CreateDirectory(work);
        string gone = Path.Combine(_data, "no-such-folder");
        EconetServerConfiguration econet = EconetServerConfiguration.GetDefault();
        econet.Enabled = true;
        econet.EnableUdp = true;
        econet.UdpPort = 0;
        econet.RootDirectory = Path.Combine(_data, "econet-root");
        econet.DiscName = "WORK";
        econet.Discs = new List<EconetDiscConfiguration>
        {
            new EconetDiscConfiguration { Index = 0, AcornName = "WORK", Provider = "native", Uri = work },
            new EconetDiscConfiguration { Index = 1, AcornName = "GAMES", Provider = "native", Uri = gone },
        };
        ProtocolConfigurationLoader.SaveSettingsFile(_data, ProtocolConfigurationLoader.EconetConfigurationFileName, econet);

        await using WebApplication app = await StartServerAsync(econet: true);
        using ManagementApiClient client = MakeClient(app);

        ApiResponse<EconetSettingsDto>? settings = await client.GetEconetSettingsAsync();
        Assert.That(settings, Is.Not.Null);
        Assert.That(settings!.Success, Is.True, settings.Error?.Message);
        Assert.That(settings.Data!.Discs[0].State, Is.EqualTo("Open"));
        Assert.That(settings.Data.Discs[1].State, Is.EqualTo("Problem"));
        Assert.That(settings.Data.Discs[1].Problem, Does.Contain("no-such-folder"), "the row names the folder");

        ApiResponse<List<ProtocolServerStateDto>>? list = await client.GetProtocolServersAsync();
        Assert.That(Find(list!.Data!, RetroIO.Management.Api.Services.ProtocolServerSwitches.Econet).State, Is.EqualTo("Running"), "Econet serves the disc that works");
    }

    [Test]
    public async Task Econet_DiscsChanged_AreServedAfterRestart_WithoutRestartingRetroServer()
    {
        string work = Path.Combine(_data, "work-disc");
        string games = Path.Combine(_data, "games-disc");
        Directory.CreateDirectory(work);
        Directory.CreateDirectory(games);
        WriteEconetConfig("WORK", new EconetDiscConfiguration { Index = 0, AcornName = "WORK", Provider = "native", Uri = work });
        await using WebApplication app = await StartServerAsync(econet: true);
        using ManagementApiClient client = MakeClient(app);
        Assert.That((await client.GetEconetSettingsAsync())!.Data!.Discs[0].State, Is.EqualTo("Open"));

        WriteEconetConfig(
            "GAMES",
            new EconetDiscConfiguration { Index = 0, AcornName = "WORK", Provider = "native", Uri = work },
            new EconetDiscConfiguration { Index = 1, AcornName = "GAMES", Provider = "native", Uri = games });
        ApiResponse<ProtocolServerStateDto>? answer = await client.RestartProtocolAsync("econet");

        Assert.That(answer!.Success, Is.True, answer.Error?.Message);
        Assert.That(answer.Data!.State, Is.EqualTo("Running"));
        EconetSettingsDto now = (await client.GetEconetSettingsAsync())!.Data!;
        Assert.That(now.Discs.Count, Is.EqualTo(2));
        Assert.That(now.Discs[1].State, Is.EqualTo("Open"), "the disc added before the restart is served after it");
        Assert.That(now.DiscName, Is.EqualTo("GAMES"));
    }

    [Test]
    public async Task Econet_BadDefaultDiscCorrected_RestartBringsEconetUp()
    {
        string work = Path.Combine(_data, "work-disc");
        Directory.CreateDirectory(work);
        WriteEconetConfig("RetroSrv", new EconetDiscConfiguration { Index = 0, AcornName = "WORK", Provider = "native", Uri = work });
        await using WebApplication app = await StartServerAsync(econet: true);
        using ManagementApiClient client = MakeClient(app);
        Assert.That(Find((await client.GetProtocolServersAsync())!.Data!, RetroIO.Management.Api.Services.ProtocolServerSwitches.Econet).State, Is.EqualTo("Failed"));

        WriteEconetConfig("WORK", new EconetDiscConfiguration { Index = 0, AcornName = "WORK", Provider = "native", Uri = work });
        ApiResponse<ProtocolServerStateDto>? answer = await client.RestartProtocolAsync("econet");

        Assert.That(answer!.Success, Is.True, answer.Error?.Message);
        Assert.That(answer.Data!.State, Is.EqualTo("Running"), "the corrected settings are used at the restart");
    }

    [Test]
    public async Task XmsgHub_SavedPortChange_IsUsedAfterRestart_AndAPortInUseReportsFailed()
    {
        TcpListener held = new TcpListener(IPAddress.Loopback, 0);
        held.Start();
        try
        {
            int taken = ((IPEndPoint)held.LocalEndpoint).Port;
            WriteHubConfig(0);
            await using WebApplication app = await StartServerAsync(hub: true);
            using ManagementApiClient client = MakeClient(app);
            Assert.That(Find((await client.GetProtocolServersAsync())!.Data!, RetroIO.Management.Api.Services.ProtocolServerSwitches.XmsgHub).State, Is.EqualTo("Running"));

            // A port another program holds: the restart is refused with the hub's own reason, and RetroServer runs on.
            WriteHubConfig(taken);
            ApiResponse<ProtocolServerStateDto>? failed = await client.RestartProtocolAsync("xmsghub");
            Assert.That(failed!.Success, Is.False);
            Assert.That(failed.Error!.Message, Does.Contain(taken.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            ProtocolServerStateDto state = Find((await client.GetProtocolServersAsync())!.Data!, RetroIO.Management.Api.Services.ProtocolServerSwitches.XmsgHub);
            Assert.That(state.State, Is.EqualTo("Failed"));
            Assert.That(state.FailureReason, Does.Contain("cannot listen"));

            // The port let go and saved again: the next restart reads it and runs.
            held.Stop();
            WriteHubConfig(taken);
            ApiResponse<ProtocolServerStateDto>? answer = await client.RestartProtocolAsync("xmsghub");
            Assert.That(answer!.Success, Is.True, answer.Error?.Message);
            Assert.That(answer.Data!.State, Is.EqualTo("Running"));
            Assert.That(await WaitUntilAsync(taken, answers: true), Is.True, "the hub listens on the port saved before the restart");
        }
        finally
        {
            held.Stop();
        }
    }

    [Test]
    public async Task XmsgNode_FailedStart_IsShownWithTheReason_AndASavedFixIsUsedAfterRestart()
    {
        WriteNodeConfig(0);
        await using WebApplication app = await StartServerAsync(node: true);
        using ManagementApiClient client = MakeClient(app);
        ProtocolServerStateDto first = Find((await client.GetProtocolServersAsync())!.Data!, RetroIO.Management.Api.Services.ProtocolServerSwitches.XmsgNode);
        Assert.That(first.State, Is.EqualTo("Failed"), "a node with no own number does not start, and RetroServer still runs");
        Assert.That(first.FailureReason, Does.Contain("own system number is required"));

        WriteNodeConfig(101);
        ApiResponse<ProtocolServerStateDto>? answer = await client.RestartProtocolAsync("xmsgnode");
        Assert.That(answer!.Success, Is.True, answer.Error?.Message);
        Assert.That(answer.Data!.State, Is.EqualTo("Running"), "the number saved before the restart is used");
    }

    private void WriteNodeConfig(int systemNumber)
    {
        XmsgNodeServerConfiguration node = XmsgNodeServerConfiguration.GetDefault();
        node.Enabled = true;
        node.SystemNumber = systemNumber;
        node.EthernetEnabled = false;
        node.HdlcTcpEnabled = false;
        node.HdlcSerialEnabled = false;
        node.HdlcLinks = "in 102";
        node.HdlcPort = 0;
        node.HdlcBindAddress = "127.0.0.1";
        node.ProgramBindAddress = "127.0.0.1";
        node.ProgramPort = 0;
        node.ConsolePort = 0;
        node.FileServerEnabled = false;
        ProtocolConfigurationLoader.SaveSettingsFile(_data, ProtocolConfigurationLoader.XmsgNodeConfigurationFileName, node);
    }
    private void WriteHubConfig(int port)
    {
        XmsgHubServerConfiguration hub = XmsgHubServerConfiguration.GetDefault();
        hub.Enabled = true;
        hub.Port = port;
        hub.BindAddress = "127.0.0.1";
        hub.TlsEnabled = false;
        ProtocolConfigurationLoader.SaveSettingsFile(_data, ProtocolConfigurationLoader.XmsgHubConfigurationFileName, hub);
    }
    private void WriteEconetConfig(string defaultDisc, params EconetDiscConfiguration[] discs)
    {
        EconetServerConfiguration econet = EconetServerConfiguration.GetDefault();
        econet.Enabled = true;
        econet.EnableUdp = true;
        econet.UdpPort = 0;
        econet.RootDirectory = Path.Combine(_data, "econet-root");
        econet.DiscName = defaultDisc;
        econet.Discs = new List<EconetDiscConfiguration>(discs);
        ProtocolConfigurationLoader.SaveSettingsFile(_data, ProtocolConfigurationLoader.EconetConfigurationFileName, econet);
    }

    [Test]
    public async Task Econet_SavingADefaultDiscThatIsNotADisc_IsRefusedWithTheReason()
    {
        await using WebApplication app = await StartServerAsync();
        using ManagementApiClient client = MakeClient(app);
        UpdateEconetSettingsRequest request = new UpdateEconetSettingsRequest
        {
            DiscName = "RetroSrv",
            Discs = new List<EconetDiscDto> { new EconetDiscDto { Index = 0, AcornName = "WORK", Provider = "native", Uri = _data } },
        };

        ApiResponse<EconetSettingsDto>? answer = await client.UpdateEconetSettingsAsync(request);

        Assert.That(answer, Is.Not.Null);
        Assert.That(answer!.Success, Is.False);
        Assert.That(answer.Error!.Message, Does.Contain("RetroSrv").And.Contain("WORK"));
    }

    [TestCase("tnfs", ProtocolConfigurationLoader.TnfsConfigurationFileName)]
    [TestCase("econet", ProtocolConfigurationLoader.EconetConfigurationFileName)]
    [TestCase("drivewire", ProtocolConfigurationLoader.DriveWireConfigurationFileName)]
    [TestCase("xmsghub", ProtocolConfigurationLoader.XmsgHubConfigurationFileName)]
    [TestCase("dialup", ProtocolConfigurationLoader.DialUpConfigurationFileName)]
    [TestCase("x25switch", ProtocolConfigurationLoader.X25SwitchConfigurationFileName)]
    [TestCase("xmsgnode", ProtocolConfigurationLoader.XmsgNodeConfigurationFileName)]
    public async Task AnUnreadableSettingsFile_FailsThatModule_WithTheReason_AndIsLeftAsItIs(string module, string fileName)
    {
        // A file that is there but is not JSON: the module must not run on defaults nobody chose.
        string path = Path.Combine(_data, fileName);
        File.WriteAllText(path, "{ this is not json");
        await using WebApplication app = await StartServerAsync(
            dialUp: module == "dialup", x25: module == "x25switch", tnfs: module == "tnfs", econet: module == "econet",
            hub: module == "xmsghub", node: module == "xmsgnode");
        using ManagementApiClient client = MakeClient(app);

        ApiResponse<List<ProtocolServerStateDto>>? list = await client.GetProtocolServersAsync();
        Assert.That(list, Is.Not.Null);
        Assert.That(list!.Success, Is.True, "RetroServer and its management API still run");
        ProtocolServerStateDto row = Find(list.Data!, module);
        Assert.That(row.State, Is.EqualTo("Failed"));
        Assert.That(row.Running, Is.False);
        Assert.That(row.FailureReason, Does.Contain(fileName));
        Assert.That(File.ReadAllText(path), Is.EqualTo("{ this is not json"), "the file is never overwritten");

        ApiResponse<ProtocolServerStateDto>? restart = await client.RestartProtocolAsync(module);
        Assert.That(restart, Is.Not.Null);
        Assert.That(restart!.Success, Is.False);
        Assert.That(restart.Error!.Message, Does.Contain(fileName));
    }

    [Test]
    public async Task ALoaderNotice_GoesIntoTheModulesLog()
    {
        // An old Econet file: no on/off switch, and the retired Dialect key. Both notices belong in Econet's log.
        File.WriteAllText(
            Path.Combine(_data, ProtocolConfigurationLoader.EconetConfigurationFileName),
            "{ \"Dialect\": \"PiBridge\", \"UdpPort\": 0 }");
        await using WebApplication app = await StartServerAsync(econet: true);
        RetroIO.Telemetry.RetroTelemetry log =
            app.Services.GetRequiredService<RetroIO.Protocols.Econet.Server.EconetServerStatistics>().Telemetry;
        List<RetroIO.Telemetry.TelemetryLogRecord> records = new List<RetroIO.Telemetry.TelemetryLogRecord>();
        log.CollectLog(0, records);
        bool dialect = false;
        bool enabled = false;
        for (int i = 0; i < records.Count; i++)
        {
            dialect |= records[i].Message.Contains("\"Dialect\"", StringComparison.Ordinal);
            enabled |= records[i].Message.Contains("no on/off switch", StringComparison.Ordinal);
        }

        Assert.That(dialect, Is.True, "the Dialect notice is in Econet's log");
        Assert.That(enabled, Is.True, "the on/off switch notice is in Econet's log");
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

    private static async Task<WebApplication> StartServerAsync(bool dialUp = false, bool x25 = false, bool tnfs = false, bool econet = false, bool hub = false, bool node = false)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        RetroServerOptions options = new RetroServerOptions
        {
            EnableTnfs = tnfs,
            EnableEconet = econet,
            EnableDriveWire = !dialUp && !x25 && !tnfs && !hub && !node,
            EnableXmsgHub = hub,
            EnableDialUp = dialUp,
            EnableXmsgNode = node,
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
