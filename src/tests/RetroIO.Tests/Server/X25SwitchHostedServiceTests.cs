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
    public void Start_ReadsTheSettingsAgain_SoAChangedFileNameIsUsedAfterASwitchRestart()
    {
        // RetroAdmin saves x25switch-config.json and restarts the switch only, not RetroServer.
        int mgmtA = FreePort();
        int mgmtB = FreePort();
        File.WriteAllLines(Path.Combine(_folder, "a.conf"), SwitchFile(FreePort(), mgmtA, 0));
        File.WriteAllLines(Path.Combine(_folder, "b.conf"), SwitchFile(FreePort(), mgmtB, 0));
        X25SwitchServerConfiguration current = new X25SwitchServerConfiguration { Enabled = true, ConfigFile = "a.conf" };
        using X25SwitchHostedService service = new X25SwitchHostedService(
            () => current, _folder, NullLogger<X25SwitchHostedService>.Instance);

        service.StartAsync(CancellationToken.None).GetAwaiter().GetResult();
        Assert.That(CanConnect(mgmtA), Is.True, "the first run uses a.conf");
        Assert.That(service.RunningSettings!.ConfigFile, Is.EqualTo("a.conf"));

        current = new X25SwitchServerConfiguration { Enabled = true, ConfigFile = "b.conf" };
        service.StopAsync(CancellationToken.None).GetAwaiter().GetResult();
        Assert.That(service.RunningSettings, Is.Null, "nothing runs after stop");
        service.StartAsync(CancellationToken.None).GetAwaiter().GetResult();

        Assert.That(CanConnect(mgmtB), Is.True, "the second run uses b.conf");
        Assert.That(CanConnect(mgmtA), Is.False, "a.conf's console is not open any more");
        Assert.That(service.RunningSettings!.ConfigFile, Is.EqualTo("b.conf"));
    }

    [Test]
    public void Live_ShowsTheRunningSwitch_ItsPorts_AndItsLogLines_AndOnlyNewLinesAfterASeq()
    {
        int xot = FreePort();
        File.WriteAllLines(Path.Combine(_folder, "switch.conf"), SwitchFile(xot, FreePort(), 0));
        X25SwitchServerConfiguration config = new X25SwitchServerConfiguration { Enabled = true, ConfigFile = "switch.conf" };
        using X25SwitchHostedService service = new X25SwitchHostedService(config, _folder, NullLogger<X25SwitchHostedService>.Instance);
        RetroIO.Management.Api.Services.IX25SwitchControl control = service;

        Assert.That(control.GetLive(0).Running, Is.False, "nothing runs before the start");
        Assert.That(control.RunningFileWriteTimeUtc, Is.Null);

        service.StartAsync(CancellationToken.None).GetAwaiter().GetResult();
        RetroIO.Management.Contracts.X25SwitchLiveDto live = control.GetLive(0);

        Assert.That(live.Running, Is.True);
        Assert.That(live.Name, Is.EqualTo("RetroServer Test"));
        Assert.That(live.Dnic, Is.EqualTo("2340"));
        Assert.That(live.Ports.Count, Is.EqualTo(1));
        Assert.That(live.Ports[0].Transport, Is.EqualTo("xot"));
        Assert.That(live.Ports[0].Mode, Is.EqualTo("dce"));
        Assert.That(live.Calls, Is.Empty);
        Assert.That(control.RunningFileWriteTimeUtc, Is.EqualTo(File.GetLastWriteTimeUtc(Path.Combine(_folder, "switch.conf"))));

        bool started = false;
        for (int i = 0; i < live.Log.Count; i++)
        {
            started |= live.Log[i].Message.Contains("started with 1 ports", StringComparison.Ordinal);
        }

        Assert.That(started, Is.True, "the start-up line is kept");
        long last = live.Log[live.Log.Count - 1].Seq;
        Assert.That(control.GetLive(last).Log, Is.Empty, "nothing new after the last line");

        List<RetroIO.Telemetry.MetricReading> metrics = new List<RetroIO.Telemetry.MetricReading>();
        service.Telemetry.CollectMetrics(metrics);
        Assert.That(service.Telemetry.Name, Is.EqualTo(X25SwitchHostedService.TelemetryName));
        List<string> names = new List<string>();
        for (int i = 0; i < metrics.Count; i++)
        {
            names.Add(metrics[i].Name);
        }

        Assert.That(names, Does.Contain("retroio.x25switch.calls.active"));
        Assert.That(names, Does.Contain("retroio.x25switch.ports.connected"));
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
    /// The common module structure (2026-12-26): the switch shows its state, keeps one telemetry across restarts, and
    /// a start that fails is marked failed with the reason.
    /// </summary>
    [Test]
    public void AsAModule_TheStateFollows_AndTheTelemetryIsKeptAcrossRestarts()
    {
        int mgmt = FreePort();
        File.WriteAllLines(Path.Combine(_folder, "switch.conf"), SwitchFile(FreePort(), mgmt, 0));
        X25SwitchServerConfiguration config = new X25SwitchServerConfiguration { Enabled = true, ConfigFile = "switch.conf" };
        using X25SwitchHostedService service = new X25SwitchHostedService(config, _folder, NullLogger<X25SwitchHostedService>.Instance);
        RetroIO.Telemetry.IRetroModule module = service;
        RetroIO.Telemetry.RetroTelemetry telemetry = module.Telemetry;
        Assert.That(module.State, Is.EqualTo(RetroIO.Telemetry.RetroModuleState.Stopped));

        for (int round = 0; round < 3; round++)
        {
            module.StartAsync(CancellationToken.None).GetAwaiter().GetResult();
            Assert.That(module.State, Is.EqualTo(RetroIO.Telemetry.RetroModuleState.Running), $"round {round}");
            Assert.That(CanConnect(mgmt), Is.True, $"round {round}");
            module.StopAsync(CancellationToken.None).GetAwaiter().GetResult();
            Assert.That(module.State, Is.EqualTo(RetroIO.Telemetry.RetroModuleState.Stopped), $"round {round}");
            Assert.That(CanConnect(mgmt), Is.False, $"round {round}");
        }

        Assert.That(module.Telemetry, Is.SameAs(telemetry));
        Assert.That(module.TelemetryName, Is.EqualTo(X25SwitchHostedService.TelemetryName));
    }

    [Test]
    public void AsAModule_NoConfigurationFile_IsFailedWithTheReason()
    {
        X25SwitchServerConfiguration config = new X25SwitchServerConfiguration { Enabled = true };
        using X25SwitchHostedService service = new X25SwitchHostedService(config, _folder, NullLogger<X25SwitchHostedService>.Instance);

        Assert.Throws<InvalidOperationException>(() => service.StartAsync(CancellationToken.None).GetAwaiter().GetResult());
        Assert.That(service.State, Is.EqualTo(RetroIO.Telemetry.RetroModuleState.Failed));
        Assert.That(service.FailureReason, Does.Contain("no configuration file is set"));
    }

    /// <summary>
    /// A switch whose second port cannot listen (another program holds its TCP port) does not start, and leaves
    /// nothing open: the first port is closed again and the call record file can be deleted.
    /// </summary>
    [Test]
    public void AsAModule_APortThatCannotListen_FailsTheStart_AndLeavesNothingOpen()
    {
        TcpListener holder = new TcpListener(IPAddress.Any, 0);
        holder.Start();
        try
        {
            int taken = ((IPEndPoint)holder.LocalEndpoint).Port;
            int first = FreePort();
            int mgmt = FreePort();
            string cdr = Path.Combine(_folder, "calls.cdr");
            List<string> lines = new List<string>(SwitchFile(first, mgmt, 0));
            lines.Insert(2, "cdr_file = " + cdr);
            lines.Add("[port.1]");
            lines.Add("type = access");
            lines.Add("transport = xot");
            lines.Add("mode = dce");
            lines.Add("port = " + taken);
            lines.Add("lci_count = 32");
            File.WriteAllLines(Path.Combine(_folder, "switch.conf"), lines);
            X25SwitchServerConfiguration config = new X25SwitchServerConfiguration { Enabled = true, ConfigFile = "switch.conf" };
            using X25SwitchHostedService service = new X25SwitchHostedService(config, _folder, NullLogger<X25SwitchHostedService>.Instance);

            Assert.Throws<InvalidOperationException>(() => service.StartAsync(CancellationToken.None).GetAwaiter().GetResult());

            Assert.That(service.State, Is.EqualTo(RetroIO.Telemetry.RetroModuleState.Failed));
            Assert.That(service.FailureReason, Does.Contain("did not start"));
            Assert.That(service.Runner, Is.Null);
            Assert.That(CanConnect(first), Is.False, "the port that did start is closed again");
            Assert.That(CanConnect(mgmt), Is.False, "the management console never opened");
            if (File.Exists(cdr))
            {
                File.Delete(cdr);
            }

            Assert.That(File.Exists(cdr), Is.False, "the call record file is closed, so it can be deleted");
        }
        finally
        {
            holder.Stop();
        }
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
