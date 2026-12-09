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
using RetroIO.Protocols.Xmsg.Node.Seam;
using RetroIO.Protocols.Xmsg.Plugins.Server;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;
using RetroIO.Telemetry;

using Xunit;
using Xunit.Abstractions;

namespace RetroIO.Protocols.Xmsg.Plugins.Tests
{
    /// <summary>
    /// The node's list of HDLC lines (setting <c>HdlcLinks</c>, Ronny 2026-12-09): machines that dial in and machines
    /// the node dials out to, at the same time, on one node; a frame relayed from a dial-in line to a dial-out line;
    /// a caller that is not in the list, and a dialled machine that is not the one named, are closed.
    /// </summary>
    public sealed class XmsgNodeHdlcLinksTests
    {
        private const ushort NodeSystem = 102;
        private const string NodeMachine = "D102";
        private const ushort InFirst = 19999;
        private const ushort InSecond = 19998;
        private const ushort OutMachine = 19997;

        private readonly ITestOutputHelper _output;
        private readonly List<string> _lines = new List<string>();

        /// <summary>
        /// Initializes a new instance of the <see cref="XmsgNodeHdlcLinksTests"/> class.
        /// </summary>
        /// <param name="output">
        /// Where the logs go.
        /// </param>
        public XmsgNodeHdlcLinksTests(ITestOutputHelper output)
        {
            _output = output;
        }

        /// <summary>
        /// Two machines dial in and the node dials out to a third, all at once, and each reads a file from the node
        /// over its own line.
        /// </summary>
        /// <returns>
        /// The test.
        /// </returns>
        [Fact]
        public async Task TwoDialInLinesAndOneDialOutLine_AllCarryAtOnce()
        {
            string root = NewRoot();
            int listenPort = FreePort();
            int outPort = FreePort();

            // The dialled machine waits on its port; the node finds it there.
            Task<IFileSource> dialled = OpenMachineAsync(root, OutMachine, CosmosLinkSettings.HdlcTcpServer, outPort);
            XmsgNodeService service = NewService(root, listenPort,
                "in " + InFirst + ", in " + InSecond + ", out " + OutMachine + " 127.0.0.1:" + outPort);
            try
            {
                await service.StartAsync(CancellationToken.None);

                using IFileSource first = await OpenMachineAsync(root, InFirst, CosmosLinkSettings.HdlcTcpClient, listenPort);
                using IFileSource second = await OpenMachineAsync(root, InSecond, CosmosLinkSettings.HdlcTcpClient, listenPort);
                using IFileSource third = await dialled;
                await WaitForLogAsync(service, "LAPB is up to " + OutMachine);

                XmsgNodeRoute[] routes = service.Routes();
                int up = 0;
                for (int i = 0; i < routes.Length; i++)
                {
                    if (routes[i].Up && routes[i].Path.StartsWith("HDLC", StringComparison.Ordinal))
                    {
                        up++;
                    }
                }

                Assert.Equal(3, up);

                await Task.WhenAll(
                    ReadsTheFileAsync(first, "by the first dial-in machine"),
                    ReadsTheFileAsync(second, "by the second dial-in machine"),
                    ReadsTheFileAsync(third, "by the dialled machine"));
            }
            finally
            {
                await StopAsync(service, root);
            }
        }

        /// <summary>
        /// A datagram from the machine that dialled in, addressed to the machine the node dialled, is passed on to
        /// it by the relay rule (hop count one lower) and arrives whole.
        /// </summary>
        /// <returns>
        /// The test.
        /// </returns>
        [Fact]
        public async Task ADatagramFromADialInLine_IsRelayedToADialOutLine()
        {
            string root = NewRoot();
            int listenPort = FreePort();
            int outPort = FreePort();
            using CancellationTokenSource stop = new CancellationTokenSource(TimeSpan.FromSeconds(60));

            // The machine the node dials: a bare LAPB station waiting on its port, recording what arrives.
            TaskCompletionSource<byte[]> arrived = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            Task<TcpBridgeTransport> outLine = TcpBridgeTransport.ListenAsync(outPort, stop.Token);
            XmsgNodeService service = NewService(root, listenPort, "in " + InFirst + ", out " + OutMachine + " 127.0.0.1:" + outPort);
            try
            {
                await service.StartAsync(CancellationToken.None);
                Task farStation = RunStationAsync(await outLine, OutMachine, null, arrived, stop.Token);

                // The machine that dials in: a bare LAPB station that sends one datagram for the far machine once up.
                byte[] sent = Datagram(OutMachine, InFirst);
                Task nearStation = RunStationAsync(await ConnectWithRetryAsync(listenPort, stop.Token), InFirst, sent, null, stop.Token);

                byte[] got = await arrived.Task.WaitAsync(TimeSpan.FromSeconds(30));
                Assert.Equal(sent.Length, got.Length);
                Assert.Equal(SintranDatagramRelay.InitialHopCount - 1, got[1]);
                Assert.True(SintranDatagramRelay.HasValidChecksum(got));
                for (int i = 0; i < sent.Length; i++)
                {
                    if (i != 1 && i != 12 && i != 13)
                    {
                        Assert.Equal(sent[i], got[i]);
                    }
                }

                stop.Cancel();
                await Task.WhenAll(farStation, nearStation);
            }
            finally
            {
                await StopAsync(service, root);
            }
        }

        /// <summary>
        /// With dial-in machines listed, a caller whose LAPB names another machine is closed and the log says so.
        /// </summary>
        /// <returns>
        /// The test.
        /// </returns>
        [Fact]
        public async Task ACallerNotInTheList_IsClosed()
        {
            string root = NewRoot();
            int listenPort = FreePort();
            XmsgNodeService service = NewService(root, listenPort, "in " + InFirst);
            try
            {
                await service.StartAsync(CancellationToken.None);
                using CancellationTokenSource stop = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                Task station = RunStationAsync(await ConnectWithRetryAsync(listenPort, stop.Token), InSecond, null, null, stop.Token);
                await WaitForLogAsync(service, "machine " + InSecond + ", which is not a dial-in line in the list; the line is closed");

                // The node closed the line, so the station's loop ends without being told.
                await station.WaitAsync(TimeSpan.FromSeconds(30));
            }
            finally
            {
                await StopAsync(service, root);
            }
        }

        /// <summary>
        /// A dialled line whose LAPB names a machine other than the one in the list is closed and the log says so.
        /// </summary>
        /// <returns>
        /// The test.
        /// </returns>
        [Fact]
        public async Task ADialledMachineThatIsNotTheOneNamed_IsClosed()
        {
            string root = NewRoot();
            int outPort = FreePort();
            using CancellationTokenSource stop = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            Task<TcpBridgeTransport> outLine = TcpBridgeTransport.ListenAsync(outPort, stop.Token);
            XmsgNodeService service = NewService(root, FreePort(), "out " + OutMachine + " 127.0.0.1:" + outPort);
            try
            {
                await service.StartAsync(CancellationToken.None);
                Task station = RunStationAsync(await outLine, InSecond, null, null, stop.Token);
                await WaitForLogAsync(service, "says it is machine " + InSecond + ", but the list names " + OutMachine + "; the line is closed");
                await station.WaitAsync(TimeSpan.FromSeconds(30));
            }
            finally
            {
                await StopAsync(service, root);
            }
        }

        /// <summary>
        /// A link security that has no transport stops the node at start with the reason, rather than running a
        /// plain line under a name that promises more.
        /// </summary>
        /// <returns>
        /// The test.
        /// </returns>
        [Fact]
        public async Task ALinkSecurityThatIsNotBuilt_StopsTheNode()
        {
            string root = NewRoot();
            XmsgNodeService service = NewService(root, FreePort(), "out " + OutMachine + " 127.0.0.1:1 ssh");
            try
            {
                await service.StartAsync(CancellationToken.None);
                await WaitForLogAsync(service, "SSH as the carrier of an HDLC line is not built");
                Assert.True(HasLog(service, "The node is not started."));
            }
            finally
            {
                await StopAsync(service, root);
            }
        }

        private XmsgNodeService NewService(string root, int listenPort, string links)
        {
            return new XmsgNodeService(
                new XmsgNodeServiceOptions
                {
                    SystemNumber = NodeSystem,
                    PeerSystemNumber = InFirst,
                    EthernetEnabled = false,
                    HdlcLinks = links,
                    HdlcPort = listenPort,
                    HdlcIdleSeconds = 30,
                    PluginPort = FreePort(),
                    StateDirectory = Path.Combine(root, "node"),
                    FileStore = new FaUserFolders(Path.Combine(root, "served")),
                },
                null,
                null);
        }

        private async Task<IFileSource> OpenMachineAsync(string root, ushort system, string mode, int port)
        {
            Dictionary<string, string> settings = new Dictionary<string, string>
            {
                [CosmosLinkSettings.LinkId] = CosmosLinkSettings.LinkHdlc,
                [CosmosLinkSettings.HdlcModeId] = mode,
                [CosmosLinkSettings.HdlcHostId] = "127.0.0.1",
                [CosmosLinkSettings.HdlcPortId] = port.ToString(),
                [CosmosLinkSettings.SystemId] = system.ToString(),
            };
            CosmosFileSourceKind kind = new CosmosFileSourceKind
            {
                StateFolder = Path.Combine(root, "client-" + system),
                LinkSettings = settings,
            };
            kind.Log = line => Add("[client " + system + "] " + line);
            return await kind.OpenAsync(new Dictionary<string, string>()).WaitAsync(TimeSpan.FromSeconds(60));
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
        /// A bare LAPB station of a machine on a line: brings LAPB up, sends one datagram once up when given one, and
        /// hands the first datagram whose source is not itself to <paramref name="arrived"/>.
        /// </summary>
        private static async Task RunStationAsync(IByteDuplex line, ushort system, byte[]? send, TaskCompletionSource<byte[]>? arrived, CancellationToken token)
        {
            try
            {
                LapbLayer lapb = new LapbLayer(system);
                using LapbLayerAdapter adapter = new LapbLayerAdapter("station " + system, line, lapb);
                bool sent = send == null;
                adapter.LoopTick += delegate
                {
                    // LAPB is touched only from the adapter's own loop.
                    if (!sent && lapb.IsUp)
                    {
                        sent = adapter.SendData(send);
                    }
                };
                adapter.PayloadReceived += delegate (ILink link, byte[] payload, int length)
                {
                    if (arrived != null && length >= SintranDatagramRelay.HeaderSize
                        && SintranDatagramRelay.GetDestinationNode(payload.AsSpan(0, length)) == system)
                    {
                        arrived.TrySetResult(payload.AsSpan(0, length).ToArray());
                    }
                };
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
                    // The node closed the line.
                }
            }
            finally
            {
                (line as IDisposable)?.Dispose();
            }
        }

        private static byte[] Datagram(ushort destination, ushort source)
        {
            byte[] datagram = new byte[SintranDatagramRelay.HeaderSize + 4];
            datagram[0] = SintranDatagramRelay.VersionProtocolValue;
            datagram[1] = SintranDatagramRelay.InitialHopCount;
            datagram[4] = (byte)(destination >> 8);
            datagram[5] = (byte)destination;
            datagram[6] = (byte)(source >> 8);
            datagram[7] = (byte)source;
            datagram[9] = 0x10;
            datagram[SintranDatagramRelay.HeaderSize] = 0xDE;
            datagram[SintranDatagramRelay.HeaderSize + 3] = 0xEF;
            SintranDatagramRelay.WriteChecksum(datagram);
            return datagram;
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
            string root = Path.Combine(Path.GetTempPath(), "xmsg-node-hdlc-links-" + Guid.NewGuid().ToString("N"));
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
