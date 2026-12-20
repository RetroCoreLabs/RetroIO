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
using RetroIO.Management.Api.Services;
using RetroIO.Management.Client;
using RetroIO.Management.Contracts;
using RetroIO.Protocols.Tnfs.Common;
using RetroIO.Server;
using RetroIO.Server.Hosting;
using RetroIO.Server.Hosting.Configuration;

namespace RetroIO.Management.Api.Tests;

/// <summary>
/// Each protocol's Enabled is its on/off switch (Ronny, 2026-12-03): at start only an enabled server runs, and the admin
/// tool switching it off or on through the management API saves Enabled and stops or starts the server in the running
/// process. Shown here with the TNFS server's TCP port, in a whole RetroServer (protocol server plus management API).
/// </summary>
/// <remarks>
/// Not run in parallel: the data folder is chosen by the RETROFS_DATA_PATH environment variable, which is the same for
/// the whole test process.
/// </remarks>
[TestFixture]
[NonParallelizable]
public sealed class ProtocolServerSwitchTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(20);

    private string _data = string.Empty;
    private string? _oldDataPath;
    private int _tcpPort;

    [SetUp]
    public void SetUp()
    {
        _data = Path.Combine(Path.GetTempPath(), "retroio-protocol-switch-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_data);
        _oldDataPath = Environment.GetEnvironmentVariable("RETROFS_DATA_PATH");
        Environment.SetEnvironmentVariable("RETROFS_DATA_PATH", _data);
        _tcpPort = FreeTcpPort();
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
    public async Task SwitchedOffAtStart_TheServerDoesNotRun_AndTheApiSaysSo()
    {
        WriteTnfsConfig(enabled: false);
        await using WebApplication app = await StartServerAsync();
        using ManagementApiClient client = MakeClient(app);

        Assert.That(await CanConnectAsync(_tcpPort), Is.False, "TNFS is switched off, so nothing listens on its port");

        ApiResponse<List<ProtocolServerStateDto>>? list = await client.GetProtocolServersAsync();
        Assert.That(list, Is.Not.Null);
        Assert.That(list!.Success, Is.True);
        ProtocolServerStateDto tnfs = FindTnfs(list.Data!);
        Assert.That(tnfs.Enabled, Is.False);
        Assert.That(tnfs.Running, Is.False);
    }

    [Test]
    public async Task SwitchedOffThroughTheApi_TheServerStops_AndOnAgain_ItAnswersAgain_AndEachIsSaved()
    {
        WriteTnfsConfig(enabled: true);
        await using WebApplication app = await StartServerAsync();
        using ManagementApiClient client = MakeClient(app);

        Assert.That(await WaitUntilAsync(true), Is.True, "TNFS is switched on at start, so its port answers");

        ApiResponse<ProtocolServerStateDto>? off = await client.SetProtocolEnabledAsync("tnfs", false);
        Assert.That(off, Is.Not.Null);
        Assert.That(off!.Success, Is.True, off.Error?.Message);
        Assert.That(off.Data!.Running, Is.False);
        Assert.That(await WaitUntilAsync(false), Is.True, "switched off: the port is closed while RetroServer keeps running");
        Assert.That(ReadTnfsConfig().Enabled, Is.False, "switched off: saved in tnfs-config.json");

        ApiResponse<ProtocolServerStateDto>? on = await client.SetProtocolEnabledAsync("tnfs", true);
        Assert.That(on, Is.Not.Null);
        Assert.That(on!.Success, Is.True, on.Error?.Message);
        Assert.That(on.Data!.Running, Is.True);
        Assert.That(await WaitUntilAsync(true), Is.True, "switched on again: the port answers again");
        Assert.That(ReadTnfsConfig().Enabled, Is.True, "switched on: saved in tnfs-config.json");
    }

    /// <summary>
    /// After TNFS is switched off and on again, each request is answered once: two MOUNTs in a row get the
    /// reply to the first and then the reply to the second, not two replies to the first.
    /// </summary>
    [Test]
    public async Task SwitchedOffAndOnAgain_EachRequestIsAnsweredOnce()
    {
        WriteTnfsConfig(enabled: true);
        await using WebApplication app = await StartServerAsync();
        using ManagementApiClient client = MakeClient(app);
        Assert.That(await WaitUntilAsync(true), Is.True, "TNFS is switched on at start, so its port answers");

        await client.SetProtocolEnabledAsync("tnfs", false);
        Assert.That(await WaitUntilAsync(false), Is.True);
        await client.SetProtocolEnabledAsync("tnfs", true);
        Assert.That(await WaitUntilAsync(true), Is.True);

        using TcpClient tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, _tcpPort);
        NetworkStream stream = tcp.GetStream();
        stream.ReadTimeout = (int)Deadline.TotalMilliseconds;
        stream.Write(Mount(1));
        stream.Write(Mount(2));

        TnfsTcpMessageReader replies = new TnfsTcpMessageReader(requests: false, TnfsTcpFraming.MaxTcpReplyLength);
        Assert.That(ReadReplySequence(replies, stream), Is.EqualTo(1), "the first reply answers the first MOUNT");
        Assert.That(ReadReplySequence(replies, stream), Is.EqualTo(2), "the second reply answers the second MOUNT, not the first again");
    }

    [Test]
    public async Task SwitchedOffOnTheTnfsSettingsPage_TheServerStopsToo()
    {
        WriteTnfsConfig(enabled: true);
        await using WebApplication app = await StartServerAsync();
        using ManagementApiClient client = MakeClient(app);
        Assert.That(await WaitUntilAsync(true), Is.True, "TNFS is switched on at start, so its port answers");

        ApiResponse<TnfsSettingsDto>? saved = await client.UpdateTnfsSettingsAsync(new UpdateTnfsSettingsRequest { Enabled = false });

        Assert.That(saved, Is.Not.Null);
        Assert.That(saved!.Success, Is.True, saved.Error?.Message);
        Assert.That(await WaitUntilAsync(false), Is.True, "Enabled off on the settings page closes the port at once");
    }

    /// <summary>
    /// C7 (Ronny, 2026-12-12): a TNFS port that another program holds must not stop RetroServer. Only TNFS is marked as
    /// failed, with a reason that names the port, and the management API keeps answering.
    /// </summary>
    [Test]
    public async Task PortTakenAtStart_OnlyTnfsFails_WithAReasonThatNamesThePort_AndTheApiKeepsAnswering()
    {
        WriteTnfsConfig(enabled: true);
        TcpListener holder = new TcpListener(IPAddress.Any, _tcpPort);
        holder.Start();
        try
        {
            await using WebApplication app = await StartServerAsync();
            using ManagementApiClient client = MakeClient(app);

            ProtocolServerStateDto? tnfs = null;
            Stopwatch clock = Stopwatch.StartNew();
            while (clock.Elapsed < Deadline)
            {
                ApiResponse<List<ProtocolServerStateDto>>? list = await client.GetProtocolServersAsync();
                Assert.That(list, Is.Not.Null);
                Assert.That(list!.Success, Is.True, "the management API still answers");
                tnfs = FindTnfs(list.Data!);
                if (!string.IsNullOrEmpty(tnfs.FailureReason))
                {
                    break;
                }

                await Task.Delay(50);
            }

            Assert.That(tnfs, Is.Not.Null);
            Assert.That(tnfs!.Running, Is.False);
            Assert.That(tnfs.FailureReason, Does.Contain(_tcpPort.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                "the reason names the port that could not be used");
        }
        finally
        {
            holder.Stop();
        }
    }

    [Test]
    public async Task AnUnknownProtocol_IsRefused()
    {
        WriteTnfsConfig(enabled: false);
        await using WebApplication app = await StartServerAsync();
        using ManagementApiClient client = MakeClient(app);

        ApiResponse<ProtocolServerStateDto>? answer = await client.SetProtocolEnabledAsync("gopher", true);

        Assert.That(answer, Is.Not.Null);
        Assert.That(answer!.Success, Is.False, "no such protocol server here");
        Assert.That(answer.Error!.Message, Does.Contain("gopher"));
    }

    private void WriteTnfsConfig(bool enabled)
    {
        TnfsServerConfiguration config = TnfsServerConfiguration.GetDefault();
        config.Enabled = enabled;
        config.TcpPort = _tcpPort;
        config.EnableTcp = true;
        config.EnableUdp = false;
        config.RootDirectory = Path.Combine(_data, "tnfs-root");
        Directory.CreateDirectory(config.RootDirectory);
        ProtocolConfigurationLoader.SaveSettingsFile(_data, ProtocolConfigurationLoader.TnfsConfigurationFileName, config);
    }

    private TnfsServerConfiguration ReadTnfsConfig()
    {
        return ProtocolConfigurationLoader.ReadSettingsFile(
            _data, ProtocolConfigurationLoader.TnfsConfigurationFileName, TnfsServerConfiguration.GetDefault);
    }

    private static async Task<WebApplication> StartServerAsync()
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        RetroServerOptions options = new RetroServerOptions
        {
            EnableTnfs = true,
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

    private static ManagementApiClient MakeClient(WebApplication app)
    {
        ManagementTokenService tokens = app.Services.GetRequiredService<ManagementTokenService>();
        RetroUser admin = new RetroUser { UserId = Guid.NewGuid(), Username = "ADMIN", IsAdmin = true };
        HttpClient http = app.GetTestClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.Issue(admin).Token);
        return new ManagementApiClient(http);
    }

    private static ProtocolServerStateDto FindTnfs(List<ProtocolServerStateDto> list)
    {
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Name == ProtocolServerSwitches.Tnfs)
            {
                return list[i];
            }
        }

        Assert.Fail("tnfs is not in the list of protocol servers");
        return null!;
    }

    /// <summary>
    /// Tries the port again and again until it answers as wanted or the deadline passes.
    /// </summary>
    /// <param name="answers">
    /// True to wait for a connection to be taken, false to wait for it to be refused.
    /// </param>
    /// <returns>
    /// True when the port did what was wanted before the deadline.
    /// </returns>
    private async Task<bool> WaitUntilAsync(bool answers)
    {
        Stopwatch clock = Stopwatch.StartNew();
        while (clock.Elapsed < Deadline)
        {
            if (await CanConnectAsync(_tcpPort) == answers)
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

    private static byte[] Mount(byte sequence)
    {
        // The bare message, as TNFS over TCP carries it (no length in front): session 0, sequence, MOUNT,
        // version 1.2, mount point "/", no user, no password.
        return new byte[] { 0x00, 0x00, sequence, 0x00, 0x02, 0x01, (byte)'/', 0x00, 0x00, 0x00 };
    }

    private static int ReadReplySequence(TnfsTcpMessageReader reader, NetworkStream stream)
    {
        // The reader finds the end of each reply from its own bytes, and keeps the second reply if both
        // arrive in one read.
        TnfsTcpRead read = reader.Read(stream);
        Assert.That(read.Result, Is.EqualTo(TnfsFrameResult.Complete), "a whole reply");
        return read.Message.Span[2];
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
