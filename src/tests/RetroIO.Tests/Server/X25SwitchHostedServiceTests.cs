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
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using RetroIO.Server.Hosting;
using RetroIO.Server.Hosting.Configuration;
using RetroIO.Server.X25;

namespace RetroIO.Tests.Server;

/// <summary>
/// Tests for RetroServer's X.25 switch: its settings file and the service that runs it.
/// </summary>
[TestFixture]
public sealed class X25SwitchHostedServiceTests
{
    private string _folder = string.Empty;

    /// <summary>
    /// Makes an empty data folder for each test.
    /// </summary>
    [SetUp]
    public void SetUp()
    {
        _folder = Path.Combine(Path.GetTempPath(), "retroio-x25switch-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_folder);
    }

    /// <summary>
    /// Deletes the data folder.
    /// </summary>
    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, true);
        }
    }

    [Test]
    public void Load_WithNoFile_WritesTheDefaults_AndTheOverridesApplyToThisRunOnly()
    {
        TextWriter originalOut = Console.Out;
        X25SwitchServerConfiguration result;
        try
        {
            Console.SetOut(new StringWriter());
            IConfiguration overrides = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["X25Switch:Enabled"] = "true",
                    ["X25Switch:ConfigFile"] = "switch.conf",
                    ["X25Switch:BindAddress"] = "0.0.0.0",
                })
                .Build();
            result = ProtocolConfigurationLoader.LoadX25SwitchConfiguration(_folder, overrides);
        }
        finally
        {
            Console.SetOut(originalOut);
        }

        Assert.That(result.Enabled, Is.True);
        Assert.That(result.ConfigFile, Is.EqualTo("switch.conf"));
        Assert.That(result.BindAddress, Is.EqualTo("0.0.0.0"));

        string json = File.ReadAllText(Path.Combine(_folder, ProtocolConfigurationLoader.X25SwitchConfigurationFileName));
        X25SwitchServerConfiguration? saved = System.Text.Json.JsonSerializer.Deserialize<X25SwitchServerConfiguration>(json);
        Assert.That(saved, Is.Not.Null);
        Assert.That(saved!.Enabled, Is.False, "the new file keeps the default: off");
        Assert.That(saved.ConfigFile, Is.Empty);
        Assert.That(saved.BindAddress, Is.EqualTo("127.0.0.1"));
    }

    [Test]
    public void Start_RunsTheSwitchFromARelativeConfigurationFile_AndStopClosesIt_AndItStartsAgain()
    {
        int xot = FreePort();
        int mgmt = FreePort();
        int monitor = FreePort();
        File.WriteAllLines(Path.Combine(_folder, "switch.conf"), SwitchFile(xot, mgmt, monitor));
        X25SwitchServerConfiguration config = new X25SwitchServerConfiguration { Enabled = true, ConfigFile = "switch.conf" };
        using X25SwitchHostedService service = new X25SwitchHostedService(config, _folder, NullLogger<X25SwitchHostedService>.Instance);

        service.StartAsync(CancellationToken.None).GetAwaiter().GetResult();
        Assert.That(service.Runner, Is.Not.Null);
        Assert.That(CanConnect(xot), Is.True, "the XOT port listens");
        Assert.That(CanConnect(mgmt), Is.True, "the management console listens");
        Assert.That(CanConnect(monitor), Is.True, "the monitoring stream listens");

        service.StopAsync(CancellationToken.None).GetAwaiter().GetResult();
        Assert.That(service.Runner, Is.Null);
        Assert.That(CanConnect(mgmt), Is.False, "the management console is closed after stop");
        Assert.That(CanConnect(xot), Is.False, "the XOT port is closed after stop");

        // Switched on again in the same process, as the admin tool does.
        service.StartAsync(CancellationToken.None).GetAwaiter().GetResult();
        Assert.That(CanConnect(mgmt), Is.True, "the management console listens again");
    }

    [Test]
    public void Start_WithNoConfigurationFileSet_SaysSo()
    {
        X25SwitchServerConfiguration config = new X25SwitchServerConfiguration { Enabled = true };
        using X25SwitchHostedService service = new X25SwitchHostedService(config, _folder, NullLogger<X25SwitchHostedService>.Instance);

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
            () => service.StartAsync(CancellationToken.None).GetAwaiter().GetResult())!;
        Assert.That(ex.Message, Does.Contain("no configuration file is set"));
        Assert.That(service.Runner, Is.Null);
    }

    [Test]
    public void Start_WithAMissingConfigurationFile_NamesIt()
    {
        X25SwitchServerConfiguration config = new X25SwitchServerConfiguration { Enabled = true, ConfigFile = "missing.conf" };
        using X25SwitchHostedService service = new X25SwitchHostedService(config, _folder, NullLogger<X25SwitchHostedService>.Instance);

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
            () => service.StartAsync(CancellationToken.None).GetAwaiter().GetResult())!;
        Assert.That(ex.Message, Does.Contain("missing.conf"));
        Assert.That(service.Runner, Is.Null);
    }

    /// <summary>
    /// A one-port x25switch configuration file.
    /// </summary>
    /// <param name="xotPort">
    /// The XOT port's TCP port.
    /// </param>
    /// <param name="mgmtPort">
    /// The management console's TCP port.
    /// </param>
    /// <param name="monitorPort">
    /// The monitoring stream's TCP port.
    /// </param>
    /// <returns>
    /// The file's lines.
    /// </returns>
    private static string[] SwitchFile(int xotPort, int mgmtPort, int monitorPort)
    {
        return new[]
        {
            "[switch]",
            "dnic = 2340",
            "name = RetroServer Test",
            "mgmt_port = " + mgmtPort,
            "monitor_port = " + monitorPort,
            "[port.0]",
            "type = access",
            "transport = xot",
            "mode = dce",
            "port = " + xotPort,
            "lci_count = 32",
            "[route.0]",
            "type = default",
            "port = 0",
        };
    }

    /// <summary>
    /// Finds a TCP port nobody listens on.
    /// </summary>
    /// <returns>
    /// The port number.
    /// </returns>
    private static int FreePort()
    {
        TcpListener probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    /// <summary>
    /// Tries to connect to a port on this machine.
    /// </summary>
    /// <param name="port">
    /// The port.
    /// </param>
    /// <returns>
    /// True when something accepted the connection.
    /// </returns>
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
}
