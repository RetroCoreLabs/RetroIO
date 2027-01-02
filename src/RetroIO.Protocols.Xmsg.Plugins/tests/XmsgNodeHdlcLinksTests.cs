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
    /// The node's list of HDLC lines (setting <c>HdlcLinks</c>): machines that dial in and machines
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

            // The node dials a crossover on a port the system picked for it, and the dialled machine dials the
            // crossover's other side, which joins the two. The machine cannot wait on a port itself here: the
            // COSMOS file source learns its listening port only from its settings, so it would need a port taken
            // as free beforehand, and another test process can take that before the bind.
            using Crossover crossover = new Crossover();
            Task<IFileSource> dialled = OpenMachineAsync(root, OutMachine, CosmosLinkSettings.HdlcTcpClient, crossover.MachinePort);
            XmsgNodeService service = NewService(root, 0,
                "in " + InFirst + ", in " + InSecond + ", out " + OutMachine + " 127.0.0.1:" + crossover.NodePort);
            try
            {
                await service.StartAsync(CancellationToken.None);
                int listenPort = await ListenerPortAsync(service);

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
            using CancellationTokenSource stop = new CancellationTokenSource(TimeSpan.FromSeconds(60));

            // The machine the node dials: a bare LAPB station waiting on a port the system picked, recording what arrives.
            TaskCompletionSource<byte[]> arrived = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            TcpListener outListener = ListenOnAnyPort();
            int outPort = PortOf(outListener);
            Task<TcpBridgeTransport> outLine = AcceptOneAsync(outListener, stop.Token);
            XmsgNodeService service = NewService(root, 0, "in " + InFirst + ", out " + OutMachine + " 127.0.0.1:" + outPort);
            try
            {
                await service.StartAsync(CancellationToken.None);
                int listenPort = await ListenerPortAsync(service);
                Task farStation = RunStationAsync(await outLine, OutMachine, null, arrived, stop.Token);

                // The node sends nothing on for a machine whose line is not up, and the datagram below is sent once.
                await WaitForLogAsync(service, "LAPB is up to " + OutMachine);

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
        /// When the node stops, the LAPB DISC on a line waits until the machine on it has acknowledged every I frame
        /// the node sent, the same orderly close as the COSMOS file source (RetroIO e9d02ba7).
        /// </summary>
        /// <returns>
        /// The test.
        /// </returns>
        /// <remarks>
        /// Measured 2026-12-13 on a D100 copy: a DISC sent before D100 had acknowledged
        /// our last I frames was followed by D100's XMSG dying at the next link kill. The node's own close sent its
        /// DISC at once. Here the dialled machine's answers are held back by a line in the middle, so its
        /// acknowledgement of the relayed datagram cannot reach the node until the test lets it go.
        /// </remarks>
        [Fact]
        public async Task OnStop_TheDiscWaitsUntilTheMachineHasAcknowledgedOurIFrames()
        {
            string root = NewRoot();
            using CancellationTokenSource stop = new CancellationTokenSource(TimeSpan.FromSeconds(60));

            // The dialled machine listens on stationPort; the node dials the held line on its port, which passes
            // everything on, but keeps back what the machine sends while it is told to. Both ports are picked by the
            // system when they are bound.
            TaskCompletionSource<byte[]> arrived = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            List<string> frames = new List<string>();
            TcpListener stationListener = ListenOnAnyPort();
            int stationPort = PortOf(stationListener);
            Task<TcpBridgeTransport> stationLine = AcceptOneAsync(stationListener, stop.Token);
            using HeldLine held = new HeldLine(stationPort);
            XmsgNodeService service = NewService(root, 0, "in " + InFirst + ", out " + OutMachine + " 127.0.0.1:" + held.Port);
            Task farStation = Task.CompletedTask;
            Task nearStation = Task.CompletedTask;
            try
            {
                await service.StartAsync(CancellationToken.None);
                int listenPort = await ListenerPortAsync(service);
                farStation = RunStationAsync(await stationLine, OutMachine, null, arrived, stop.Token, frames);
                await WaitForLogAsync(service, "LAPB is up to " + OutMachine);

                // From here the dialled machine's acknowledgements do not reach the node.
                held.Hold = true;
                nearStation = RunStationAsync(await ConnectWithRetryAsync(listenPort, stop.Token), InFirst, Datagram(OutMachine, InFirst), null, stop.Token);
                await arrived.Task.WaitAsync(TimeSpan.FromSeconds(30));

                Task stopping = service.StopAsync(CancellationToken.None);
                await Task.Delay(1500);
                Assert.False(Has(frames, " rx 01 DISC"), "the node sent its DISC while its I frame was not acknowledged");

                held.Hold = false;
                await stopping.WaitAsync(TimeSpan.FromSeconds(20));
                Assert.True(Has(frames, " rx 01 DISC"), "the node sent its DISC once the machine had acknowledged");
                Assert.True(HasLog(service, "every I frame acknowledged; DISC sent"), "the node's log says the close went in order");

                stop.Cancel();
                await Task.WhenAll(farStation, nearStation);
            }
            finally
            {
                stop.Cancel();
                lock (frames)
                {
                    for (int i = 0; i < frames.Count; i++)
                    {
                        Add("[station " + OutMachine + "] " + frames[i]);
                    }
                }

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
            XmsgNodeService service = NewService(root, 0, "in " + InFirst);
            try
            {
                await service.StartAsync(CancellationToken.None);
                int listenPort = await ListenerPortAsync(service);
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
            using CancellationTokenSource stop = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            TcpListener outListener = ListenOnAnyPort();
            int outPort = PortOf(outListener);
            Task<TcpBridgeTransport> outLine = AcceptOneAsync(outListener, stop.Token);
            XmsgNodeService service = NewService(root, 0, "out " + OutMachine + " 127.0.0.1:" + outPort);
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
            XmsgNodeService service = NewService(root, 0, "out " + OutMachine + " 127.0.0.1:1 ssh");
            try
            {
                InvalidOperationException refused = await Assert.ThrowsAsync<InvalidOperationException>(() => service.StartAsync(CancellationToken.None));
                Assert.Contains("SSH as the carrier of an HDLC line is not built", refused.Message, StringComparison.Ordinal);
                Assert.True(HasLog(service, "The node is not started."));
            }
            finally
            {
                await StopAsync(service, root);
            }
        }

        /// <summary>
        /// A dialled machine that answers the node's SABM and sends its XMSG restart announcement in the same TCP
        /// write gets the node's answer: the announcement is not lost while the node is still joining the line.
        /// </summary>
        /// <remarks>
        /// Found 2026-12-23 on GitHub Actions (TwoDialInLinesAndOneDialOutLine_AllCarryAtOnce, run 51333295755):
        /// the dialled machine's announcement arrived in the same read as the link start, before the node had
        /// joined the line to its machine table, and was dropped after LAPB had acknowledged it, so it was never
        /// sent again. The bytes are the ones that machine sent there.
        /// </remarks>
        /// <returns>
        /// The test.
        /// </returns>
        [Fact]
        public async Task AnAnnouncementInTheSameWriteAsTheLinkStart_IsAnswered()
        {
            string root = NewRoot();
            using CancellationTokenSource stop = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            TcpListener outListener = ListenOnAnyPort();
            int outPort = PortOf(outListener);
            Task<TcpBridgeTransport> outLine = AcceptOneAsync(outListener, stop.Token);
            XmsgNodeService service = NewService(root, 0, "out " + OutMachine + " 127.0.0.1:" + outPort);
            try
            {
                await service.StartAsync(CancellationToken.None);
                using TcpBridgeTransport line = await outLine;

                // UA naming us (19997 = 4E1D), then I frame 0 carrying the announcement, in one write.
                byte[] ua = HdlcEncoder.Encode(new byte[] { 0x01, 0x73, 0x4E, 0x1D });
                byte[] announcement = HdlcEncoder.Encode(new byte[]
                {
                    0x09, 0x00, 0x21, 0x13, 0x00, 0x19, 0x00, 0x66, 0x4E, 0x1D, 0xFF, 0xFF, 0x00, 0x01, 0x90, 0x4F,
                });
                byte[] both = new byte[ua.Length + announcement.Length];
                ua.CopyTo(both, 0);
                announcement.CopyTo(both, ua.Length);

                // The answer the node must send: a reachability reply (13h) to 19997 (4E1D) from 102 (0066), as
                // 21 13 00 13 4E 1F 00 66 was sent to 19999 in the same run.
                byte[] wanted = { 0x00, 0x13, 0x4E, 0x1D, 0x00, 0x66 };
                List<byte> heard = new List<byte>();
                byte[] buffer = new byte[4096];
                bool answeredSabm = false;
                bool answered = false;
                while (!answered)
                {
                    int n = await line.ReadAsync(buffer, 0, buffer.Length, stop.Token);
                    Assert.True(n > 0, "the node closed the line without answering the announcement");
                    for (int i = 0; i < n; i++)
                    {
                        heard.Add(buffer[i]);
                    }

                    if (!answeredSabm && heard.Contains(0x3F))
                    {
                        answeredSabm = true;
                        await line.WriteAsync(both, stop.Token);
                    }

                    answered = answeredSabm && IndexOf(heard, wanted) >= 0;
                }
            }
            finally
            {
                await StopAsync(service, root);
            }
        }

        private static int IndexOf(List<byte> haystack, byte[] needle)
        {
            for (int i = 0; i + needle.Length <= haystack.Count; i++)
            {
                int j = 0;
                while (j < needle.Length && haystack[i + j] == needle[j])
                {
                    j++;
                }

                if (j == needle.Length)
                {
                    return i;
                }
            }

            return -1;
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
                    PluginPort = 0,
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
        private static async Task RunStationAsync(IByteDuplex line, ushort system, byte[]? send, TaskCompletionSource<byte[]>? arrived, CancellationToken token, List<string>? frames = null)
        {
            try
            {
                LapbLayer lapb = new LapbLayer(system);
                using LapbLayerAdapter adapter = new LapbLayerAdapter("station " + system, line, lapb);
                if (frames != null)
                {
                    // Every LAPB frame both ways, so a test can see when the node's DISC arrived.
                    adapter.LogLapbFrames = true;
                    adapter.Log = text =>
                    {
                        lock (frames)
                        {
                            frames.Add(text);
                        }
                    };
                }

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

        /// <summary>
        /// Gives the port the node's HDLC listener got. The node is given port 0 and the system picks a free port when
        /// the listener binds it; a port taken as free beforehand could be taken by another test process before the bind.
        /// </summary>
        private static Task<int> ListenerPortAsync(XmsgNodeService service)
        {
            return service.HdlcListenerPortOpened.WaitAsync(TimeSpan.FromSeconds(30));
        }

        /// <summary>
        /// Starts a listener on 127.0.0.1 on a port the system picks; the port is known and held from here on.
        /// </summary>
        private static TcpListener ListenOnAnyPort()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            return listener;
        }

        private static int PortOf(TcpListener listener)
        {
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }

        /// <summary>
        /// Takes the first caller on a listener that is already listening and stops it, as
        /// <see cref="TcpBridgeTransport.ListenAsync"/> does on a port it binds itself.
        /// </summary>
        private static async Task<TcpBridgeTransport> AcceptOneAsync(TcpListener listener, CancellationToken token)
        {
            try
            {
                TcpClient client = await listener.AcceptTcpClientAsync(token);
                return new TcpBridgeTransport(client);
            }
            finally
            {
                listener.Stop();
            }
        }

        private static bool Has(List<string> lines, string text)
        {
            lock (lines)
            {
                for (int i = 0; i < lines.Count; i++)
                {
                    if (lines[i].Contains(text, StringComparison.Ordinal))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        /// <summary>
        /// A TCP line in the middle: the node dials it, it dials the machine, and it passes the bytes on both ways.
        /// While <see cref="Hold"/> is set, what the machine sends is kept back; clearing it sends what was kept.
        /// </summary>
        private sealed class HeldLine : IDisposable
        {
            private readonly TcpListener _listener;
            private readonly int _machinePort;
            private readonly CancellationTokenSource _stop = new CancellationTokenSource();
            private readonly Task _run;
            private volatile bool _hold;

            public HeldLine(int machinePort)
            {
                _machinePort = machinePort;

                // Port 0: the system picks the port at bind time, so no other process can take it first.
                _listener = new TcpListener(IPAddress.Loopback, 0);
                _listener.Start();
                Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
                _run = RunAsync();
            }

            /// <summary>
            /// Gets the port the node dials.
            /// </summary>
            public int Port { get; }

            public bool Hold
            {
                get { return _hold; }
                set { _hold = value; }
            }

            public void Dispose()
            {
                _stop.Cancel();
                _listener.Stop();
                try
                {
                    _run.Wait(TimeSpan.FromSeconds(5));
                }
                catch (AggregateException)
                {
                    // The copies end when the sockets close.
                }

                _stop.Dispose();
            }

            private async Task RunAsync()
            {
                try
                {
                    using TcpClient node = await _listener.AcceptTcpClientAsync(_stop.Token);
                    using TcpClient machine = new TcpClient();
                    await machine.ConnectAsync(IPAddress.Loopback, _machinePort, _stop.Token);
                    NetworkStream toNode = node.GetStream();
                    NetworkStream toMachine = machine.GetStream();
                    Task down = CopyAsync(toNode, toMachine, false);
                    Task up = CopyAsync(toMachine, toNode, true);
                    await Task.WhenAny(down, up);
                }
                catch (Exception ex) when (ex is OperationCanceledException || ex is SocketException || ex is IOException || ex is ObjectDisposedException)
                {
                    // The test is over.
                }
            }

            private async Task CopyAsync(NetworkStream from, NetworkStream to, bool held)
            {
                byte[] buffer = new byte[4096];
                MemoryStream kept = new MemoryStream();
                try
                {
                    Task<int> read = from.ReadAsync(buffer, 0, buffer.Length, _stop.Token);
                    while (true)
                    {
                        Task done = await Task.WhenAny(read, Task.Delay(10, _stop.Token));
                        if (done == read)
                        {
                            int n = await read;
                            if (n <= 0)
                            {
                                return;
                            }

                            kept.Write(buffer, 0, n);
                            read = from.ReadAsync(buffer, 0, buffer.Length, _stop.Token);
                        }

                        if (kept.Length > 0 && !(held && _hold))
                        {
                            await to.WriteAsync(kept.GetBuffer(), 0, (int)kept.Length, _stop.Token);
                            kept.SetLength(0);
                        }
                    }
                }
                catch (Exception ex) when (ex is OperationCanceledException || ex is IOException || ex is ObjectDisposedException)
                {
                    // The line closed.
                }
            }
        }

        /// <summary>
        /// Two listeners on ports the system picks: the node dials one, the machine dials the other, and the bytes
        /// are passed on both ways once both have called. What either side sends before that waits in its socket.
        /// </summary>
        private sealed class Crossover : IDisposable
        {
            private readonly TcpListener _node;
            private readonly TcpListener _machine;
            private readonly CancellationTokenSource _stop = new CancellationTokenSource();
            private readonly Task _run;

            public Crossover()
            {
                _node = ListenOnAnyPort();
                _machine = ListenOnAnyPort();
                NodePort = PortOf(_node);
                MachinePort = PortOf(_machine);
                _run = RunAsync();
            }

            /// <summary>
            /// Gets the port the node dials.
            /// </summary>
            public int NodePort { get; }

            /// <summary>
            /// Gets the port the machine dials.
            /// </summary>
            public int MachinePort { get; }

            public void Dispose()
            {
                _stop.Cancel();
                _node.Stop();
                _machine.Stop();
                try
                {
                    _run.Wait(TimeSpan.FromSeconds(5));
                }
                catch (AggregateException)
                {
                    // The copies end when the sockets close.
                }

                _stop.Dispose();
            }

            private async Task RunAsync()
            {
                try
                {
                    Task<TcpClient> nodeCall = _node.AcceptTcpClientAsync(_stop.Token).AsTask();
                    Task<TcpClient> machineCall = _machine.AcceptTcpClientAsync(_stop.Token).AsTask();
                    using TcpClient node = await nodeCall;
                    using TcpClient machine = await machineCall;
                    NetworkStream toNode = node.GetStream();
                    NetworkStream toMachine = machine.GetStream();
                    Task down = toNode.CopyToAsync(toMachine, _stop.Token);
                    Task up = toMachine.CopyToAsync(toNode, _stop.Token);
                    await Task.WhenAny(down, up);
                }
                catch (Exception ex) when (ex is OperationCanceledException || ex is SocketException || ex is IOException || ex is ObjectDisposedException)
                {
                    // The test is over.
                }
            }
        }
    }
}
