//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Net;
using System.Net.Sockets;
using RetroIO.Protocols.DriveWire.Drives;
using RetroIO.Protocols.DriveWire.Protocol;
using RetroIO.Protocols.DriveWire.Server;
using RetroIO.Telemetry;

namespace RetroIO.Protocols.DriveWire.Tests;

/// <summary>
/// The DriveWire server as a RetroServer module (the common module structure, 2026-12-26): it starts, stops and starts
/// again in one process, a stop leaves nothing open, a failed start says why and leaves nothing open, and a changed
/// setting is used at the next start.
/// </summary>
[TestFixture]
public sealed class DriveWireModuleTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);
    private readonly List<string> _tempFiles = new List<string>();

    [TearDown]
    public void TearDown()
    {
        for (int i = 0; i < _tempFiles.Count; i++)
        {
            File.Delete(_tempFiles[i]);
        }

        _tempFiles.Clear();
    }

    [Test]
    public async Task StartStopStart_TheStateFollows_AndTheSecondRunServes()
    {
        string path = WriteTemp(Os9VolumeBuilder.Build(400, false, out _));
        DriveWireServerOptions options = new DriveWireServerOptions { Port = 0 };
        options.Drives.Add(new DriveWireDriveOptions { Drive = 0, Path = path });
        using DriveWireServerService service = new DriveWireServerService(options, new DriveWireDriveTable(), new DriveWireServerStatistics());
        IRetroModule module = service;

        Assert.That(module.State, Is.EqualTo(RetroModuleState.Stopped));
        Assert.That(module.TelemetryName, Is.EqualTo(DriveWireServerService.TelemetryName));
        RetroTelemetry telemetry = module.Telemetry;

        for (int round = 0; round < 3; round++)
        {
            await module.StartAsync(CancellationToken.None);
            Assert.That(module.State, Is.EqualTo(RetroModuleState.Running), $"round {round}");
            Assert.That(service.LocalEndPoint, Is.Not.Null, "listening as soon as the start returns");
            await ReadSectorZeroAsync(service.LocalEndPoint!, round);

            await module.StopAsync(CancellationToken.None);
            Assert.That(module.State, Is.EqualTo(RetroModuleState.Stopped), $"round {round}");
            Assert.That(module.FailureReason, Is.Empty);
        }

        Assert.That(module.Telemetry, Is.SameAs(telemetry), "the module keeps one telemetry for its whole life");
    }

    [Test]
    public async Task Stop_ClosesTheConnectedClients_AndWaitsForThem()
    {
        DriveWireServerOptions options = new DriveWireServerOptions { Port = 0 };
        using DriveWireServerService service = new DriveWireServerService(options, new DriveWireDriveTable(), new DriveWireServerStatistics());
        await service.StartAsync(CancellationToken.None);

        using TcpClient client = new TcpClient { NoDelay = true };
        await client.ConnectAsync(service.LocalEndPoint!);
        await client.GetStream().WriteAsync(new byte[] { DriveWireOpCode.Time });
        byte[] time = new byte[6];
        await client.GetStream().ReadExactlyAsync(time).AsTask().WaitAsync(Deadline);

        await service.StopAsync(CancellationToken.None);

        Assert.That(service.GetSessions(), Is.Empty, "no session is left once the stop returns");
        Assert.That(service.Statistics.ActiveConnections, Is.Zero);
        byte[] one = new byte[1];
        int read = await client.GetStream().ReadAsync(one).AsTask().WaitAsync(Deadline);
        Assert.That(read, Is.Zero, "the server closed the client's connection");
    }

    [Test]
    public async Task FailedStart_PortTaken_ReportsFailedWithTheReason_AndLeavesNothingOpen()
    {
        string path = WriteTemp(Os9VolumeBuilder.Build(400, false, out _));
        TcpListener holder = new TcpListener(IPAddress.Loopback, 0);
        holder.Start();
        try
        {
            int taken = ((IPEndPoint)holder.LocalEndpoint).Port;
            DriveWireServerOptions options = new DriveWireServerOptions { Port = taken, BindAddress = "127.0.0.1" };
            options.Drives.Add(new DriveWireDriveOptions { Drive = 0, Path = path });
            using DriveWireServerService service = new DriveWireServerService(options, new DriveWireDriveTable(), new DriveWireServerStatistics());

            IOException? failed = Assert.ThrowsAsync<IOException>(async () => await service.StartAsync(CancellationToken.None));
            Assert.That(failed!.Message, Does.Contain(taken.ToString(System.Globalization.CultureInfo.InvariantCulture)));

            Assert.That(service.State, Is.EqualTo(RetroModuleState.Failed));
            Assert.That(service.FailureReason, Does.Contain("DriveWire cannot listen"));
            Assert.That(service.Drives.Get(0), Is.Null, "the drive mounted before the listen failed is ejected again");
            using (FileStream exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.That(exclusive.Length, Is.EqualTo(400 * 256), "the image file was closed");
            }

            // Once the port is free the same module starts.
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
    public async Task SettingsChange_IsUsedAtTheNextStart()
    {
        string first = WriteTemp(Os9VolumeBuilder.Build(400, false, out _));
        string second = WriteTemp(Os9VolumeBuilder.Build(400, false, out _));
        int starts = 0;
        DriveWireServerOptions ReadNow()
        {
            starts++;
            DriveWireServerOptions now = new DriveWireServerOptions { Port = 0, TransactionTimeoutMilliseconds = 1000 + starts };
            now.Drives.Add(new DriveWireDriveOptions { Drive = starts, Path = starts == 1 ? first : second });
            return now;
        }

        using DriveWireServerService service = new DriveWireServerService(ReadNow, new DriveWireDriveTable(), new DriveWireServerStatistics());
        Assert.That(starts, Is.Zero, "the settings are not read before the first start");

        await service.StartAsync(CancellationToken.None);
        Assert.That(service.Drives.Get(1), Is.Not.Null);
        Assert.That(service.Options.TransactionTimeoutMilliseconds, Is.EqualTo(1001));
        await service.StopAsync(CancellationToken.None);

        await service.StartAsync(CancellationToken.None);
        Assert.That(starts, Is.EqualTo(2), "the settings are read again at each start");
        Assert.That(service.Drives.Get(1), Is.Null, "the drive of the first run's settings is gone");
        Assert.That(service.Drives.Get(2), Is.Not.Null, "the drive of the new settings is served");
        Assert.That(service.Options.TransactionTimeoutMilliseconds, Is.EqualTo(1002));
        await service.StopAsync(CancellationToken.None);
    }

    private static async Task ReadSectorZeroAsync(IPEndPoint endPoint, int round)
    {
        using TcpClient client = new TcpClient { NoDelay = true };
        await client.ConnectAsync(endPoint);
        (byte status, _) = await DriveWireTestClient.ReadExtendedAsync(client.GetStream(), 0, 0);
        Assert.That(status, Is.EqualTo(DriveWireError.None), $"round {round}");
    }

    private string WriteTemp(byte[] content)
    {
        string path = Path.Combine(Path.GetTempPath(), "dw-module-" + Guid.NewGuid().ToString("N") + ".dsk");
        File.WriteAllBytes(path, content);
        _tempFiles.Add(path);
        return path;
    }
}
