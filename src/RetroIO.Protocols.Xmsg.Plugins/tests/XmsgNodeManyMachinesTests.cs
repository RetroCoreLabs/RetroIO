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

using RetroIO.Protocols.Xmsg.Hosting.FileSources;
using RetroIO.Protocols.Xmsg.Live;
using RetroIO.Protocols.Xmsg.Live.Seam;
using RetroIO.Protocols.Xmsg.Ndfs;
using RetroIO.Protocols.Xmsg.Plugins.Server;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;
using RetroIO.Telemetry;

using Xunit;
using Xunit.Abstractions;

namespace RetroIO.Protocols.Xmsg.Plugins.Tests
{
    /// <summary>
    /// RetroServer's node with machines of different system numbers calling its HDLC listener (RetroServer plan,
    /// Phase 5): each is served over its own line by the one node, a second line claiming a machine already on is
    /// refused, a caller over the limit is refused, and a caller that never brings LAPB up is closed.
    /// </summary>
    public sealed class XmsgNodeManyMachinesTests
    {
        private const ushort NodeSystem = 102;
        private const string NodeMachine = "D102";

        /// <summary>
        /// The configured peer.
        /// </summary>
        private const ushort FirstMachine = 19999;

        /// <summary>
        /// A machine that is not configured anywhere; the node learns it from its line.
        /// </summary>
        private const ushort SecondMachine = 19998;

        private readonly ITestOutputHelper _output;
        private readonly List<string> _lines = new List<string>();

        public XmsgNodeManyMachinesTests(ITestOutputHelper output)
        {
            _output = output;
        }

        /// <summary>
        /// Two machines with different system numbers call the listener at once, and each reads a file from the node
        /// over its own line.
        /// </summary>
        /// <returns>
        /// The test.
        /// </returns>
        [Fact]
        public async Task TwoMachines_EachReadsOverItsOwnLine()
        {
            string root = NewRoot();
            XmsgNodeService service = NewService(root, 0, 16, 60, "300:" + SecondMachine);
            try
            {
                await service.StartAsync(CancellationToken.None);
                int port = await ListenerPortAsync(service);

                using IFileSource first = await OpenClientAsync(root, FirstMachine, port);
                using IFileSource second = await OpenClientAsync(root, SecondMachine, port);
                await WaitForLogAsync(service, "LAPB is up to " + SecondMachine);

                // The routes show both machines on their own lines, up, and machine 300 through the second.
                XmsgNodeRoute[] routes = service.Routes();
                Assert.Equal(3, routes.Length);
                Assert.Equal(SecondMachine, routes[0].System);
                Assert.Equal(FirstMachine, routes[1].System);
                for (int i = 0; i < 2; i++)
                {
                    Assert.Equal(0, routes[i].Through);
                    Assert.True(routes[i].Up, "machine " + routes[i].System + " is up");
                    Assert.StartsWith("HDLC", routes[i].Path, StringComparison.Ordinal);
                }

                Assert.Equal(300, routes[2].System);
                Assert.Equal(SecondMachine, routes[2].Through);
                Assert.True(routes[2].Up);

                Task readFirst = ReadsTheFileAsync(first, "by the first machine");
                Task readSecond = ReadsTheFileAsync(second, "by the second machine");
                await Task.WhenAll(readFirst, readSecond);

                // Again, the other way round, on the same lines.
                await ReadsTheFileAsync(second, "by the second machine again");
                await ReadsTheFileAsync(first, "by the first machine again");
            }
            finally
            {
                await StopAsync(service, root);
            }
        }

        /// <summary>
        /// A second line whose LAPB names a machine that already has a line to the listener is refused and closed; the
        /// first line carries on.
        /// </summary>
        /// <returns>
        /// The test.
        /// </returns>
        [Fact]
        public async Task ASecondLineClaimingTheSameMachine_IsRefused()
        {
            string root = NewRoot();
            XmsgNodeService service = NewService(root, 0, 16, 60);
            try
            {
                await service.StartAsync(CancellationToken.None);
                int port = await ListenerPortAsync(service);

                using IFileSource first = await OpenClientAsync(root, SecondMachine, port);
                await WaitForLogAsync(service, "LAPB is up to " + SecondMachine);

                using (CancellationTokenSource stationStop = new CancellationTokenSource())
                {
                    Task station = RunLapbStationAsync(await ConnectWithRetryAsync(port, stationStop.Token), SecondMachine, stationStop.Token);
                    await WaitForLogAsync(service, "which already has a line here; the second line is refused");
                    stationStop.Cancel();
                    await station;
                }

                await ReadsTheFileAsync(first, "on the first line after the second was refused");
            }
            finally
            {
                await StopAsync(service, root);
            }
        }

        /// <summary>
        /// With room for one line, a second caller is refused at once and the log says so.
        /// </summary>
        /// <returns>
        /// The test.
        /// </returns>
        [Fact]
        public async Task ACallerOverTheLimit_IsRefused()
        {
            string root = NewRoot();
            XmsgNodeService service = NewService(root, 0, 1, 60);
            try
            {
                await service.StartAsync(CancellationToken.None);
                int port = await ListenerPortAsync(service);

                using IFileSource first = await OpenClientAsync(root, FirstMachine, port);
                await WaitForLogAsync(service, "LAPB is up to " + FirstMachine);

                using TcpClient extra = new TcpClient();
                await extra.ConnectAsync(IPAddress.Loopback, port);
                await WaitForLogAsync(service, "1 lines are open already");

                await ReadsTheFileAsync(first, "with a caller refused beside it");
            }
            finally
            {
                await StopAsync(service, root);
            }
        }

        /// <summary>
        /// A caller the firewall refuses is closed at once, before its line is taken, and the log says why.
        /// </summary>
        /// <returns>
        /// The test.
        /// </returns>
        [Fact]
        public async Task ACallerTheFirewallRefuses_IsClosed()
        {
            string root = NewRoot();
            RetroIO.Security.Firewall.FirewallEngine firewall = new RetroIO.Security.Firewall.FirewallEngine(new RetroIO.Security.Firewall.FirewallConfiguration
            {
                Enabled = true,
                AllowLocalhost = false,
                BlockedIpAddresses = { "127.0.0.1" },
            });
            XmsgNodeService service = NewService(root, 0, 16, 60, firewall: firewall);
            try
            {
                await service.StartAsync(CancellationToken.None);
                int port = await ListenerPortAsync(service);

                using TcpClient refused = await ConnectRawWithRetryAsync(port);
                await WaitForLogAsync(service, "refused by the firewall");

                // The node closed it: a read on our end comes back empty.
                byte[] buffer = new byte[16];
                int read = await refused.GetStream().ReadAsync(buffer, 0, buffer.Length).WaitAsync(TimeSpan.FromSeconds(10));
                Assert.Equal(0, read);
            }
            finally
            {
                await StopAsync(service, root);
            }
        }

        /// <summary>
        /// A caller that never brings LAPB up is closed after the idle time.
        /// </summary>
        /// <returns>
        /// The test.
        /// </returns>
        [Fact]
        public async Task ACallerThatSaysNothing_IsClosed()
        {
            string root = NewRoot();
            XmsgNodeService service = NewService(root, 0, 16, 1);
            try
            {
                await service.StartAsync(CancellationToken.None);
                int port = await ListenerPortAsync(service);

                using TcpClient silent = await ConnectRawWithRetryAsync(port);
                await WaitForLogAsync(service, "did not bring LAPB up in 1 s; it is closed");

                // The node closed it: a read on our end comes back empty, the sign of a closed connection.
                byte[] buffer = new byte[16];
                NetworkStream stream = silent.GetStream();
                int read = await stream.ReadAsync(buffer, 0, buffer.Length).WaitAsync(TimeSpan.FromSeconds(10));
                while (read > 0)
                {
                    // LAPB's own frames (SABM) may come first; the end of the stream follows the close.
                    read = await stream.ReadAsync(buffer, 0, buffer.Length).WaitAsync(TimeSpan.FromSeconds(10));
                }

                Assert.Equal(0, read);
            }
            finally
            {
                await StopAsync(service, root);
            }
        }

        /// <summary>
        /// Gives the port the node's HDLC listener got. The node is given port 0 and the system picks a free port when
        /// the listener binds it; a port taken as free beforehand could be taken by another test process before the bind.
        /// </summary>
        private static Task<int> ListenerPortAsync(XmsgNodeService service)
        {
            return service.HdlcListenerPortOpened.WaitAsync(TimeSpan.FromSeconds(30));
        }

        private XmsgNodeService NewService(string root, int port, int maxLines, int idleSeconds, string reachedThrough = "", RetroIO.Security.Firewall.FirewallEngine? firewall = null)
        {
            return new XmsgNodeService(
                new XmsgNodeServiceOptions
                {
                    SystemNumber = NodeSystem,
                    PeerSystemNumber = FirstMachine,
                    EthernetEnabled = false,
                    HdlcTcpEnabled = true,
                    HdlcTcpMode = XmsgNodeServiceOptions.HdlcTcpWait,
                    HdlcPort = port,
                    HdlcMaxLines = maxLines,
                    HdlcIdleSeconds = idleSeconds,
                    ReachedThrough = reachedThrough,
                    PluginPort = 0,
                    StateDirectory = Path.Combine(root, "node"),
                    FileStore = new FaUserFolders(Path.Combine(root, "served")),
                },
                null,
                firewall);
        }

        private async Task<IFileSource> OpenClientAsync(string root, ushort system, int port)
        {
            Dictionary<string, string> settings = new Dictionary<string, string>
            {
                [CosmosLinkSettings.LinkId] = CosmosLinkSettings.LinkHdlc,
                [CosmosLinkSettings.HdlcModeId] = CosmosLinkSettings.HdlcTcpClient,
                [CosmosLinkSettings.HdlcHostId] = "127.0.0.1",
                [CosmosLinkSettings.HdlcPortId] = port.ToString(),
                [CosmosLinkSettings.SystemId] = system.ToString(),
            };
            CosmosFileSourceKind kind = new CosmosFileSourceKind
            {
                // Each machine keeps its own state, as two real machines would.
                StateFolder = Path.Combine(root, "client-" + system),
                LinkSettings = settings,
            };
            kind.Log = line => Add("[client " + system + "] " + line);
            return await kind.OpenAsync(new Dictionary<string, string>()).WaitAsync(TimeSpan.FromSeconds(30));
        }

        private static async Task ReadsTheFileAsync(IFileSource source, string when)
        {
            IReadOnlyList<FileMetadata> machines = await source.ListAsync("/").WaitAsync(TimeSpan.FromSeconds(30));
            bool listed = false;
            for (int i = 0; i < machines.Count; i++)
            {
                listed |= machines[i].Name == NodeMachine;
            }

            Assert.True(listed, NodeMachine + " is listed " + when);
            using Stream read = await source.OpenReadAsync("/" + NodeMachine + "/HELLO:SYMB").WaitAsync(TimeSpan.FromSeconds(30));
            MemoryStream copy = new MemoryStream();
            await read.CopyToAsync(copy);
            Assert.True("hello from the node" == System.Text.Encoding.ASCII.GetString(copy.ToArray()), "the file read " + when);
        }

        /// <summary>
        /// A bare LAPB station of a machine on a line: it brings LAPB up and answers it.
        /// </summary>
        private static async Task RunLapbStationAsync(IByteDuplex line, ushort system, CancellationToken token)
        {
            try
            {
                using LapbLayerAdapter adapter = new LapbLayerAdapter("station", line, new LapbLayer(system));
                adapter.Initiate();
                try
                {
                    await adapter.RunAsync(token, TimeSpan.FromMilliseconds(20));
                }
                catch (OperationCanceledException)
                {
                }
                catch (IOException)
                {
                    // The node closed the line, which is what the test waits for.
                }
            }
            finally
            {
                (line as IDisposable)?.Dispose();
            }
        }

        private static async Task<TcpBridgeTransport> ConnectWithRetryAsync(int port, CancellationToken token)
        {
            DateTime giveUp = DateTime.UtcNow.AddSeconds(10);
            while (true)
            {
                try
                {
                    return await TcpBridgeTransport.ConnectAsync("127.0.0.1", port, token);
                }
                catch (SocketException) when (DateTime.UtcNow < giveUp)
                {
                    await Task.Delay(50, token);
                }
            }
        }

        private static async Task<TcpClient> ConnectRawWithRetryAsync(int port)
        {
            DateTime giveUp = DateTime.UtcNow.AddSeconds(10);
            while (true)
            {
                TcpClient client = new TcpClient();
                try
                {
                    await client.ConnectAsync(IPAddress.Loopback, port);
                    return client;
                }
                catch (SocketException) when (DateTime.UtcNow < giveUp)
                {
                    client.Dispose();
                    await Task.Delay(50);
                }
            }
        }

        private static async Task WaitForLogAsync(XmsgNodeService service, string text)
        {
            DateTime giveUp = DateTime.UtcNow.AddSeconds(30);
            while (!HasLog(service, text))
            {
                Assert.True(DateTime.UtcNow < giveUp, "the node never logged: " + text);
                await Task.Delay(20);
            }
        }

        private static bool HasLog(XmsgNodeService service, string text)
        {
            List<TelemetryLogRecord> said = new List<TelemetryLogRecord>();
            service.Telemetry.CollectLog(0, said);
            for (int i = 0; i < said.Count; i++)
            {
                if (said[i].Message.Contains(text, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        private async Task StopAsync(XmsgNodeService service, string root)
        {
            await service.StopAsync(CancellationToken.None);
            List<TelemetryLogRecord> nodeLog = new List<TelemetryLogRecord>();
            service.Telemetry.CollectLog(0, nodeLog);
            for (int i = 0; i < nodeLog.Count; i++)
            {
                Add("[node] " + nodeLog[i].Message);
            }

            service.Dispose();
            lock (_lines)
            {
                for (int i = 0; i < _lines.Count; i++)
                {
                    _output.WriteLine(_lines[i]);
                }
            }

            Directory.Delete(root, true);
        }

        private void Add(string line)
        {
            lock (_lines)
            {
                _lines.Add(line);
            }
        }

        private static string NewRoot()
        {
            string root = Path.Combine(Path.GetTempPath(), "xmsg-node-many-machines-" + Guid.NewGuid().ToString("N"));
            string user = Path.Combine(root, "served", "SYSTEM");
            Directory.CreateDirectory(user);
            File.WriteAllText(Path.Combine(user, "HELLO.SYMB"), "hello from the node");
            return root;
        }

        private static int FreePort()
        {
            TcpListener probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            return port;
        }
    }
}
