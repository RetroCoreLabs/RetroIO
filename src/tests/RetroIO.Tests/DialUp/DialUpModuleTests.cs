//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using RetroIO.Identity;
using RetroIO.Server.DialUp;
using RetroIO.Server.Hosting.Configuration;
using RetroIO.Telemetry;

namespace RetroIO.Tests.DialUp;

/// <summary>
/// Dial-up as a RetroServer module (the common module structure, 2026-12-26): it starts, stops and starts again in one
/// process, a failed start says why and leaves nothing listening, and a changed setting is used at the next start.
/// </summary>
[TestFixture]
public sealed class DialUpModuleTests
{
    private string _folder = string.Empty;
    private JsonRetroIDP _idp = null!;

    [SetUp]
    public void SetUp()
    {
        _folder = Path.Combine(Path.GetTempPath(), "dialup-module-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_folder);
        _idp = new JsonRetroIDP(Path.Combine(_folder, "users.json"), Path.Combine(_folder, "groups.json"));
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
    public async Task StartStopStart_TheStateFollows_AndEachRunListens()
    {
        DialUpServerConfiguration config = new DialUpServerConfiguration { Enabled = true, Port = 0 };
        using DialUpHostedService service = new DialUpHostedService(config, _idp, NullLogger<DialUpHostedService>.Instance);
        IRetroModule module = service;
        Assert.That(module.State, Is.EqualTo(RetroModuleState.Stopped));
        Assert.That(module.TelemetryName, Is.EqualTo(DialUpServer.TelemetryName));
        RetroTelemetry telemetry = module.Telemetry;

        for (int round = 0; round < 3; round++)
        {
            await module.StartAsync(CancellationToken.None);
            Assert.That(module.State, Is.EqualTo(RetroModuleState.Running), $"round {round}");
            int port = service.Server.ListeningPort;
            Assert.That(await CanConnectAsync(port), Is.True, $"round {round}: the port answers");

            await module.StopAsync(CancellationToken.None);
            Assert.That(module.State, Is.EqualTo(RetroModuleState.Stopped), $"round {round}");
            Assert.That(await CanConnectAsync(port), Is.False, $"round {round}: the port is closed after the stop");
        }

        Assert.That(module.Telemetry, Is.SameAs(telemetry), "the module keeps one telemetry for its whole life");
    }

    [Test]
    public async Task FailedStart_PortTaken_ReportsFailedWithTheReason_AndStartsOnceThePortIsFree()
    {
        TcpListener holder = new TcpListener(IPAddress.Loopback, 0);
        holder.Start();
        int taken = ((IPEndPoint)holder.LocalEndpoint).Port;
        try
        {
            DialUpServerConfiguration config = new DialUpServerConfiguration { Enabled = true, Port = taken, BindAddress = "127.0.0.1" };
            using DialUpHostedService service = new DialUpHostedService(config, _idp, NullLogger<DialUpHostedService>.Instance);

            Assert.ThrowsAsync<IOException>(async () => await service.StartAsync(CancellationToken.None));
            Assert.That(service.State, Is.EqualTo(RetroModuleState.Failed));
            Assert.That(service.FailureReason, Does.Contain("Dial-up cannot listen"));
            Assert.That(service.FailureReason, Does.Contain(taken.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            Assert.That(service.Server.ListeningPort, Is.Zero);

            holder.Stop();
            await service.StartAsync(CancellationToken.None);
            Assert.That(service.State, Is.EqualTo(RetroModuleState.Running));
            Assert.That(service.FailureReason, Is.Empty);
            await service.StopAsync(CancellationToken.None);
        }
        finally
        {
            holder.Stop();
        }
    }

    [Test]
    public void FailedStart_BadSubnet_ReportsFailedWithTheLimit()
    {
        DialUpServerConfiguration config = new DialUpServerConfiguration { Enabled = true, Port = 0, PrefixLength = 30 };
        using DialUpHostedService service = new DialUpHostedService(config, _idp, NullLogger<DialUpHostedService>.Instance);

        Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () => await service.StartAsync(CancellationToken.None));
        Assert.That(service.State, Is.EqualTo(RetroModuleState.Failed));
        Assert.That(service.FailureReason, Does.Contain("8 to 27"));
    }

    [Test]
    public async Task SettingsChange_IsUsedAtTheNextStart()
    {
        int reads = 0;
        int secondPort = FreeTcpPort();
        DialUpServerConfiguration ReadNow()
        {
            reads++;
            return new DialUpServerConfiguration { Enabled = true, Port = reads == 1 ? 0 : secondPort, MaxCalls = reads };
        }

        using DialUpHostedService service = new DialUpHostedService(ReadNow, _idp, NullLogger<DialUpHostedService>.Instance);
        Assert.That(reads, Is.Zero, "the settings are not read before the first start");

        await service.StartAsync(CancellationToken.None);
        Assert.That(service.Server.ListeningPort, Is.Not.EqualTo(secondPort));
        await service.StopAsync(CancellationToken.None);

        await service.StartAsync(CancellationToken.None);
        Assert.That(reads, Is.EqualTo(2), "the settings are read again at each start");
        Assert.That(service.Server.ListeningPort, Is.EqualTo(secondPort), "the new port is used");
        await service.StopAsync(CancellationToken.None);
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
