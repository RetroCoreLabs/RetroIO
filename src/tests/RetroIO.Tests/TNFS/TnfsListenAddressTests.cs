//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using RetroIO.Protocols.Tnfs.Server;
using RetroIO.Protocols.Tnfs.Server.Transport;
using RetroIO.Server.Hosting;
using RetroIO.Server.Hosting.Configuration;

namespace RetroIO.Tests.TNFS;

/// <summary>
/// The TNFS server's switches for UDP and TCP and the addresses each one listens on: from the settings
/// file, from the command line for one run, and on the real sockets.
/// </summary>
[TestFixture]
public class TnfsListenAddressTests
{
    private string _folder = null!;

    [SetUp]
    public void SetUp()
    {
        _folder = Path.Combine(Path.GetTempPath(), "retroio-tnfs-listen-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_folder);
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, true);
    }

    /// <summary>
    /// With nothing given, both transports are on and listen on 0.0.0.0, as before the setting existed.
    /// </summary>
    [Test]
    public void Defaults_AreBothOn_OnEveryAddress()
    {
        TnfsServerConfiguration config = ProtocolConfigurationLoader.LoadTnfsConfiguration(_folder, new ConfigurationBuilder().Build());

        Assert.That(config.EnableUdp, Is.True);
        Assert.That(config.EnableTcp, Is.True);
        Assert.That(config.UdpBindAddresses, Is.EqualTo(new[] { "0.0.0.0" }));
        Assert.That(config.TcpBindAddresses, Is.EqualTo(new[] { "0.0.0.0" }));
    }

    /// <summary>
    /// --Tnfs:EnableUdp, --Tnfs:EnableTcp and the two address lists (comma separated) change this run only:
    /// the settings file keeps its own values.
    /// </summary>
    [Test]
    public void CommandLine_SwitchesAndAddresses_ApplyToThisRunOnly()
    {
        IConfiguration args = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Tnfs:EnableUdp"] = "false",
                ["Tnfs:EnableTcp"] = "true",
                ["Tnfs:UdpBindAddresses"] = "127.0.0.1",
                ["Tnfs:TcpBindAddresses"] = "127.0.0.1, ::1",
            })
            .Build();

        TnfsServerConfiguration config = ProtocolConfigurationLoader.LoadTnfsConfiguration(_folder, args);

        Assert.That(config.EnableUdp, Is.False);
        Assert.That(config.EnableTcp, Is.True);
        Assert.That(config.UdpBindAddresses, Is.EqualTo(new[] { "127.0.0.1" }));
        Assert.That(config.TcpBindAddresses, Is.EqualTo(new[] { "127.0.0.1", "::1" }));

        TnfsServerConfiguration fromFile = ProtocolConfigurationLoader.LoadTnfsConfiguration(_folder, new ConfigurationBuilder().Build());
        Assert.That(fromFile.EnableUdp, Is.True, "the file was not changed by the run's switch");
        Assert.That(fromFile.TcpBindAddresses, Is.EqualTo(new[] { "0.0.0.0" }), "the file was not changed by the run's addresses");
    }

    /// <summary>
    /// The addresses are kept in the settings file too, and read back from it.
    /// </summary>
    [Test]
    public void SettingsFile_Addresses_AreReadBack()
    {
        File.WriteAllText(Path.Combine(_folder, "tnfs-config.json"),
            "{ \"Enabled\": true, \"EnableUdp\": false, \"UdpBindAddresses\": [\"127.0.0.1\"], \"TcpBindAddresses\": [\"127.0.0.1\", \"::1\"] }");

        TnfsServerConfiguration config = ProtocolConfigurationLoader.LoadTnfsConfiguration(_folder, new ConfigurationBuilder().Build());

        Assert.That(config.EnableUdp, Is.False);
        Assert.That(config.UdpBindAddresses, Is.EqualTo(new[] { "127.0.0.1" }));
        Assert.That(config.TcpBindAddresses, Is.EqualTo(new[] { "127.0.0.1", "::1" }));
    }

    /// <summary>
    /// A value that is not an address, or a switch that is not true or false, stops the start and names the setting.
    /// </summary>
    [TestCase("Tnfs:UdpBindAddresses", "127.0.0.1,localhost")]
    [TestCase("Tnfs:TcpBindAddresses", "300.1.1.1")]
    [TestCase("Tnfs:TcpBindAddresses", ",")]
    [TestCase("Tnfs:EnableTcp", "yes")]
    public void CommandLine_BadValue_StopsTheStart(string key, string value)
    {
        IConfiguration args = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [key] = value })
            .Build();

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => ProtocolConfigurationLoader.LoadTnfsConfiguration(_folder, args))!;
        Assert.That(ex.Message, Does.Contain(key));
    }

    /// <summary>
    /// The server registers one transport per address, removes repeats, and refuses a bad or empty list.
    /// </summary>
    [Test]
    public void Registration_MakesOneTransportPerAddress_AndRefusesBadOnes()
    {
        Assert.That(TnfsServerExtensions.ParseBindAddresses(new[] { "127.0.0.1", " ::1 ", "127.0.0.1" }, "TcpBindAddresses"),
            Is.EqualTo(new[] { IPAddress.Loopback, IPAddress.IPv6Loopback }));
        Assert.Throws<ArgumentException>(() => TnfsServerExtensions.ParseBindAddresses(new[] { "nope" }, "TcpBindAddresses"));
        Assert.Throws<ArgumentException>(() => TnfsServerExtensions.ParseBindAddresses(Array.Empty<string>(), "UdpBindAddresses"));

        ServiceCollection services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<RetroIO.Server.Core.FileSystem.IFileSystemBackend, MockFileSystemBackend>();
        services.AddTnfsServer(o =>
        {
            o.RootDirectory = _folder;
            o.EnableUdp = true;
            o.EnableTcp = true;
            o.UdpBindAddresses = ["127.0.0.1"];
            o.TcpBindAddresses = ["127.0.0.1", "::1"];
        });

        int udp = 0, tcp = 0;
        using (ServiceProvider provider = services.BuildServiceProvider())
        {
            foreach (ITransport transport in provider.GetServices<ITransport>())
            {
                if (transport is UdpTransport)
                    udp++;
                else if (transport is TcpTransport)
                    tcp++;
            }
        }

        Assert.That(udp, Is.EqualTo(1), "one UDP socket");
        Assert.That(tcp, Is.EqualTo(2), "one TCP listener per address");
    }

    /// <summary>
    /// A TCP transport bound to 127.0.0.1 listens there and nowhere else: a connection to the machine's
    /// other address is refused.
    /// </summary>
    [Test]
    public async Task TcpTransport_BoundToLoopback_ListensOnlyThere()
    {
        IPAddress? other = FirstNonLoopbackIPv4();
        if (other == null)
            Assert.Inconclusive("this machine has no IPv4 address besides 127.0.0.1");
        // Port 0: the system picks the port when the transport binds it, and the transport says which. A port
        // taken as free beforehand could be taken by another test process before the bind.
        using TcpTransport transport = new TcpTransport(0, NullLogger<TcpTransport>.Instance, bindAddress: IPAddress.Loopback);
        using CancellationTokenSource cts = new CancellationTokenSource();
        Task run = transport.RunAsync(cts.Token);
        int port = transport.BoundPort;
        await Task.Delay(200);

        using (TcpClient local = new TcpClient())
        {
            await local.ConnectAsync(IPAddress.Loopback, port);
            Assert.That(local.Connected, Is.True, "127.0.0.1 is served");
        }

        using (TcpClient outside = new TcpClient())
        {
            Assert.ThrowsAsync<SocketException>(async () => await outside.ConnectAsync(other!, port), other + " is not served");
        }

        cts.Cancel();
        try
        {
            await run.WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>
    /// A UDP transport bound to 127.0.0.1 gets datagrams sent to 127.0.0.1, and none sent to the machine's
    /// other address.
    /// </summary>
    [Test]
    public async Task UdpTransport_BoundToLoopback_ListensOnlyThere()
    {
        IPAddress? other = FirstNonLoopbackIPv4();
        if (other == null)
            Assert.Inconclusive("this machine has no IPv4 address besides 127.0.0.1");
        // Port 0: the system picks the port when the transport binds it, and the transport says which. A port
        // taken as free beforehand could be taken by another test process before the bind.
        using UdpTransport transport = new UdpTransport(0, NullLogger<UdpTransport>.Instance, bindAddress: IPAddress.Loopback);
        int received = 0;
        transport.OnMessageReceived += _ =>
        {
            Interlocked.Increment(ref received);
            return ValueTask.CompletedTask;
        };
        using CancellationTokenSource cts = new CancellationTokenSource();
        Task run = transport.RunAsync(cts.Token);
        int port = transport.BoundPort;
        await Task.Delay(200);

        // A MOUNT: header (session 0, sequence 0, command 0), version 1.2, path "/", empty user and password.
        byte[] mount = { 0, 0, 0, 0, 0x02, 0x01, (byte)'/', 0, 0, 0 };
        using UdpClient sender = new UdpClient(AddressFamily.InterNetwork);

        await sender.SendAsync(mount, mount.Length, new IPEndPoint(other!, port));
        await Task.Delay(700);
        Assert.That(Volatile.Read(ref received), Is.EqualTo(0), "nothing arrives through " + other);

        await sender.SendAsync(mount, mount.Length, new IPEndPoint(IPAddress.Loopback, port));
        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
        while (Volatile.Read(ref received) == 0 && DateTime.UtcNow < deadline)
            await Task.Delay(20);
        Assert.That(Volatile.Read(ref received), Is.EqualTo(1), "127.0.0.1 is served");

        cts.Cancel();
        try
        {
            await run.WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static IPAddress? FirstNonLoopbackIPv4()
    {
        IPAddress[] addresses = Dns.GetHostAddresses(Dns.GetHostName());
        for (int i = 0; i < addresses.Length; i++)
        {
            if (addresses[i].AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(addresses[i]))
                return addresses[i];
        }

        return null;
    }

    private static int FreeTcpPort()
    {
        TcpListener l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private static int FreeUdpPort()
    {
        using Socket s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        s.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)s.LocalEndPoint!).Port;
    }
}
