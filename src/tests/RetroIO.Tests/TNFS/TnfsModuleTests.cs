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
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using RetroIO.Protocols.Tnfs.Client;
using RetroIO.Protocols.Tnfs.Protocol;
using RetroIO.Protocols.Tnfs.Server;
using RetroIO.Protocols.Tnfs.Server.Handlers;
using RetroIO.Server.Core.FileSystem;
using RetroIO.Telemetry;

namespace RetroIO.Tests.TNFS;

/// <summary>
/// The TNFS server as a RetroServer module (the common module structure, 2026-12-26): it starts, stops and starts
/// again in one process, a stop closes every session and the files they hold open, a failed start says why and leaves
/// nothing listening, and a changed setting is used at the next start.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class TnfsModuleTests
{
    private string _root = string.Empty;

    [SetUp]
    public void SetUp()
    {
        _root = Path.Combine(Path.GetTempPath(), "retroio-tnfs-module-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, true);
        }
    }

    [Test]
    public async Task Stop_ClosesTheSessions_AndAFileOpenOverTnfsCanBeDeletedAfterwards()
    {
        string path = Path.Combine(_root, "HELLO.TXT");
        File.WriteAllText(path, "hello");
        int port = FreeTcpPort();
        using ServiceProvider provider = Build(o => TcpOnly(o, port));
        TnfsServerService service = provider.GetRequiredService<TnfsServerService>();
        SessionManager sessions = provider.GetRequiredService<SessionManager>();

        await service.StartAsync(CancellationToken.None);
        using (TnfsClient client = new TnfsClient("127.0.0.1", port, useTcp: true))
        {
            Assert.That(client.Mount("/").Success, Is.True);
            TnfsResult<ushort> open = client.Open("/HELLO.TXT", TnfsOpenFlags.O_RDONLY);
            Assert.That(open.Success, Is.True, open.ErrorMessage);
            Assert.That(sessions.SessionCount, Is.EqualTo(1));

            // The client keeps the file open; the server is stopped under it.
            await service.StopAsync(CancellationToken.None);
        }

        Assert.That(sessions.SessionCount, Is.Zero, "no session is left once the stop returns");
        File.Delete(path);
        Assert.That(File.Exists(path), Is.False, "the file the session held open was closed by the stop");
    }

    [Test]
    public async Task StartStopStart_TheStateFollows_AndEachRunAnswers()
    {
        int port = FreeTcpPort();
        using ServiceProvider provider = Build(o => TcpOnly(o, port));
        TnfsServerService service = provider.GetRequiredService<TnfsServerService>();
        IRetroModule module = service;
        RetroTelemetry telemetry = module.Telemetry;
        Assert.That(module.State, Is.EqualTo(RetroModuleState.Stopped));

        for (int round = 0; round < 3; round++)
        {
            await module.StartAsync(CancellationToken.None);
            Assert.That(module.State, Is.EqualTo(RetroModuleState.Running), $"round {round}");
            using (TnfsClient client = new TnfsClient("127.0.0.1", port, useTcp: true))
            {
                Assert.That(client.Mount("/").Success, Is.True, $"round {round}: the server answers");
            }

            await module.StopAsync(CancellationToken.None);
            Assert.That(module.State, Is.EqualTo(RetroModuleState.Stopped), $"round {round}");
            Assert.That(CanConnect(port), Is.False, $"round {round}: the port is closed after the stop");
        }

        Assert.That(module.Telemetry, Is.SameAs(telemetry), "the module keeps one telemetry for its whole life");
    }

    [Test]
    public async Task FailedStart_TcpPortTaken_ReportsFailedWithTheReason_AndTheUdpPortIsLetGo()
    {
        TcpListener holder = new TcpListener(IPAddress.Loopback, 0);
        holder.Start();
        try
        {
            int taken = ((IPEndPoint)holder.LocalEndpoint).Port;
            int udp = FreeUdpPort();
            using ServiceProvider provider = Build(o =>
            {
                TcpOnly(o, taken);
                o.EnableUdp = true;
                o.UdpPort = udp;
                o.UdpBindAddresses = new[] { "127.0.0.1" };
            });
            TnfsServerService service = provider.GetRequiredService<TnfsServerService>();

            Assert.ThrowsAsync<IOException>(async () => await service.StartAsync(CancellationToken.None));
            Assert.That(service.State, Is.EqualTo(RetroModuleState.Failed));
            Assert.That(service.FailureReason, Does.Contain(taken.ToString(System.Globalization.CultureInfo.InvariantCulture)));

            // The UDP transport that did bind is closed again: the port can be taken.
            using (Socket again = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
            {
                Assert.DoesNotThrow(() => again.Bind(new IPEndPoint(IPAddress.Loopback, udp)), "the UDP port was let go");
            }

            holder.Stop();
            await service.StartAsync(CancellationToken.None);
            Assert.That(service.State, Is.EqualTo(RetroModuleState.Running));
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
        int first = FreeTcpPort();
        int second = FreeTcpPort();
        int reads = 0;
        TnfsServerOptions ReadNow()
        {
            reads++;
            TnfsServerOptions now = new TnfsServerOptions();
            TcpOnly(now, reads == 1 ? first : second);
            return now;
        }

        using ServiceProvider provider = Build(o => TcpOnly(o, first), ReadNow);
        TnfsServerService service = provider.GetRequiredService<TnfsServerService>();

        await service.StartAsync(CancellationToken.None);
        Assert.That(CanConnect(first), Is.True);
        await service.StopAsync(CancellationToken.None);

        await service.StartAsync(CancellationToken.None);
        Assert.That(reads, Is.EqualTo(2), "the settings are read again at each start");
        Assert.That(CanConnect(second), Is.True, "the new port is used");
        Assert.That(CanConnect(first), Is.False, "the old port is not");
        await service.StopAsync(CancellationToken.None);
    }

    [Test]
    public async Task RootFolderAndSessionLimits_Changed_AreUsedAtTheNextStart()
    {
        int port = FreeTcpPort();
        string otherRoot = Path.Combine(_root, "other");
        Directory.CreateDirectory(otherRoot);
        int reads = 0;
        TnfsServerOptions ReadNow()
        {
            reads++;
            TnfsServerOptions now = new TnfsServerOptions();
            TcpOnly(now, port);
            if (reads > 1)
            {
                now.RootDirectory = otherRoot;
                now.MaxSessions = 7;
                now.MaxSessionsPerIP = 3;
                now.SessionTimeoutSeconds = 99;
            }

            return now;
        }

        using ServiceProvider provider = Build(o => TcpOnly(o, port), ReadNow);
        TnfsServerService service = provider.GetRequiredService<TnfsServerService>();
        await service.StartAsync(CancellationToken.None);
        await service.StopAsync(CancellationToken.None);

        await service.StartAsync(CancellationToken.None);
        SessionManager sessions = provider.GetRequiredService<SessionManager>();
        Assert.That(provider.GetRequiredService<SessionCommandHandler>().RootDirectory, Is.EqualTo(otherRoot), "the new root folder is served");
        Assert.That(sessions.MaxSessions, Is.EqualTo(7));
        Assert.That(sessions.MaxSessionsPerIP, Is.EqualTo(3));
        Assert.That(sessions.SessionTimeout, Is.EqualTo(TimeSpan.FromSeconds(99)));
        await service.StopAsync(CancellationToken.None);
    }

    private ServiceProvider Build(Action<TnfsServerOptions> configure, Func<TnfsServerOptions>? readAtStart = null)
    {
        ServiceCollection services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IFileSystemBackend>(new LocalFileSystemBackend());
        services.AddTnfsServer(o =>
        {
            configure(o);
        }, readAtStart);
        return services.BuildServiceProvider();
    }

    private void TcpOnly(TnfsServerOptions o, int port)
    {
        o.RootDirectory = _root;
        o.EnableUdp = false;
        o.EnableTcp = true;
        o.TcpPort = port;
        o.TcpBindAddresses = new[] { "127.0.0.1" };
    }

    private static bool CanConnect(int port)
    {
        using TcpClient client = new TcpClient();
        try
        {
            client.Connect(IPAddress.Loopback, port);
            return true;
        }
        catch (SocketException)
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

    private static int FreeUdpPort()
    {
        using Socket probe = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        probe.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)probe.LocalEndPoint!).Port;
    }
}
