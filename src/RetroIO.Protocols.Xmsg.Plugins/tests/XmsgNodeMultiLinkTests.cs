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
using RetroIO.Protocols.Xmsg.Hosting.Tests;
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
    /// The node service with more than one link on at once: an HDLC line over TCP (the node waiting
    /// on a port of 127.0.0.1) and an HDLC line on a "serial port" that is a pair of crossed
    /// in-memory streams. Both lines reach the same peer system. The far ends are the real COSMOS
    /// file source, and a bare LAPB station standing in for a second line of the same machine.
    /// </summary>
    public sealed class XmsgNodeMultiLinkTests
    {
        private const ushort ClientSystem = 19999;
        private const ushort NodeSystem = 102;
        private const string NodeMachine = "D102";

        private readonly ITestOutputHelper _output;
        private readonly List<string> _lines = new List<string>();

        public XmsgNodeMultiLinkTests(ITestOutputHelper output)
        {
            _output = output;
        }

        /// <summary>
        /// Both lines are on. A client reads a file over the TCP line while nothing answers on the serial line yet;
        /// then the TCP line closes, a client plugs into the serial line and reads over it. One node serves both, so
        /// the client keeps one state folder (one machine, one datagram sequence).
        /// </summary>
        /// <remarks>
        /// The node sends everything to the peer on ONE line, the first that came up, because every line leads to
        /// the same machine (<see cref="MultiPathLink"/>). Two separate clients on two lines can therefore not both be answered,
        /// so each client reads while its line is the one the node sends on. Until 2026-12-07 this test kept the
        /// serial line up with a bare LAPB station that spoke no XMSG while the TCP client read; it passed only
        /// because the node had sent nothing before both lines were up and the TCP line is first in its list.
        /// With the restart announcement on by default the node sends on the serial line as soon as it is up, and
        /// the answers went to the bare station. Both lines up at once is <see cref="OneLineDrops_TheOtherCarriesOn"/>.
        /// </remarks>
        /// <returns>
        /// The test.
        /// </returns>
        [Fact]
        public async Task TwoLinesOn_ClientReadsOverEach()
        {
            string root = NewRoot();
            CrossedStreams serial = new CrossedStreams();
            XmsgNodeService service = NewService(root, 0, serial, null);
            try
            {
                await service.StartAsync(CancellationToken.None);
                int tcpPort = await ListenerPortAsync(service);

                using (IFileSource source = await OpenClientAsync(root, TcpSettings(tcpPort), null))
                {
                    await ReadsTheFileAsync(source, "over the TCP line");
                }

                await WaitForLogAsync(service, "LAPB is up to 19999 on tcp from");
                await WaitForLogAsync(service, "to 19999 closed");

                // The TCP line has closed. A client plugs into the serial line and reads over it.
                using (IFileSource source = await OpenClientAsync(root, SerialSettings(), serial))
                {
                    await ReadsTheFileAsync(source, "over the serial line");
                }

                await WaitForLogAsync(service, "sending to the peer on HDLC serial");
            }
            finally
            {
                await StopAsync(service, root);
            }
        }

        /// <summary>
        /// One line drops while the other carries on: the TCP line goes away while a client is
        /// reading over the serial line, and the client keeps reading through the same node, with its
        /// TAD sessions and sequence untouched; then the line the node SENDS on (serial) drops and
        /// the node sends on the TCP line, where a client reads.
        /// </summary>
        /// <returns>
        /// The test.
        /// </returns>
        [Fact]
        public async Task OneLineDrops_TheOtherCarriesOn()
        {
            string root = NewRoot();
            CrossedStreams cable = new CrossedStreams();
            XmsgNodeService service = NewService(root, 0, cable, null);
            try
            {
                await service.StartAsync(CancellationToken.None);
                int tcpPort = await ListenerPortAsync(service);
                using (IFileSource source = await OpenClientAsync(root, SerialSettings(), cable))
                {
                    await ReadsTheFileAsync(source, "before the TCP line");

                    using (CancellationTokenSource stationStop = new CancellationTokenSource())
                    {
                        Task station = RunLapbStationAsync(await ConnectWithRetryAsync(tcpPort, stationStop.Token), stationStop.Token);
                        await WaitForLogAsync(service, "LAPB is up to 19999 on tcp from");
                        await ReadsTheFileAsync(source, "with both lines up");

                        // The TCP line goes away. The serial client carries on.
                        stationStop.Cancel();
                        await station;
                    }

                    await WaitForLogAsync(service, "to 19999 closed");
                    await ReadsTheFileAsync(source, "after the TCP line dropped");
                    Assert.True(service.PeerHeard);
                }

                // Now the line the node sends on drops (the client closed the serial line), and a
                // client on TCP is served: the node moved its sending to the line that is up.
                using (IFileSource source = await OpenClientAsync(root, TcpSettings(tcpPort), null))
                {
                    await ReadsTheFileAsync(source, "over TCP after the serial line dropped");
                }

                await WaitForLogAsync(service, "sending to the peer on HDLC tcp from");
            }
            finally
            {
                await StopAsync(service, root);
            }
        }

        /// <summary>
        /// No link switched on: the node does not start, and says why.
        /// </summary>
        /// <returns>
        /// The test.
        /// </returns>
        [Fact]
        public async Task NoLinkOn_NodeDoesNotStart_AndSaysWhy()
        {
            string state = NewRoot();
            XmsgNodeService service = new XmsgNodeService(
                new XmsgNodeServiceOptions
                {
                    SystemNumber = NodeSystem,
                    PeerSystemNumber = ClientSystem,
                    EthernetEnabled = false,
                    HdlcTcpEnabled = false,
                    HdlcSerialEnabled = false,
                    PluginPort = 0,
                    StateDirectory = state,
                },
                null);
            try
            {
                // A start that cannot be used throws with the reason (the common module structure, 2026-12-26).
                InvalidOperationException thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => service.StartAsync(CancellationToken.None));
                Assert.Contains("no link is switched on", thrown.Message, StringComparison.Ordinal);
                Assert.True(HasLog(service, "no link is switched on"));
                Assert.False(HasLog(service, "is up, peer"));
            }
            finally
            {
                await service.StopAsync(CancellationToken.None);
                service.Dispose();
                Directory.Delete(state, true);
            }
        }

        /// <summary>
        /// A bad setting of any link that is on stops the whole node, even when another link is fine.
        /// </summary>
        /// <returns>
        /// The test.
        /// </returns>
        [Fact]
        public async Task OneBadLinkSetting_NodeDoesNotStart()
        {
            string state = NewRoot();
            XmsgNodeService service = new XmsgNodeService(
                new XmsgNodeServiceOptions
                {
                    SystemNumber = NodeSystem,
                    PeerSystemNumber = ClientSystem,
                    EthernetEnabled = false,
                    HdlcTcpEnabled = true,
                    HdlcTcpMode = "modem",
                    HdlcSerialEnabled = true,
                    SerialPort = "COM9",
                    PluginPort = 0,
                    StateDirectory = state,
                },
                null);
            try
            {
                InvalidOperationException thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => service.StartAsync(CancellationToken.None));
                Assert.Contains("over TCP is not understood", thrown.Message, StringComparison.Ordinal);
            }
            finally
            {
                await service.StopAsync(CancellationToken.None);
                service.Dispose();
                Directory.Delete(state, true);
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

        private XmsgNodeService NewService(string root, int tcpPort, CrossedStreams first, CrossedStreams? second)
        {
            int opens = 0;
            return new XmsgNodeService(
                new XmsgNodeServiceOptions
                {
                    SystemNumber = NodeSystem,
                    PeerSystemNumber = ClientSystem,
                    EthernetEnabled = false,
                    HdlcTcpEnabled = true,
                    HdlcTcpMode = XmsgNodeServiceOptions.HdlcTcpWait,
                    HdlcPort = tcpPort,
                    HdlcSerialEnabled = true,
                    SerialPort = "COM9",
                    SerialSpeed = 115200,

                    // Each cable can be plugged in once; with none left the port is gone, as a real
                    // port with nothing on it would be.
                    SerialPortOpener = (name, speed) =>
                    {
                        int open = Interlocked.Increment(ref opens);
                        if (open == 1)
                        {
                            return first.B;
                        }

                        if (open == 2 && second != null)
                        {
                            return second.B;
                        }

                        throw new IOException("nothing on the port");
                    },
                    PluginPort = 0,
                    StateDirectory = Path.Combine(root, "node"),
                    FileStore = new FaUserFolders(Path.Combine(root, "served")),
                },
                null);
        }

        private async Task<IFileSource> OpenClientAsync(string root, Dictionary<string, string> link, CrossedStreams? cable)
        {
            Dictionary<string, string> settings = new Dictionary<string, string>(link)
            {
                [CosmosLinkSettings.SystemId] = ClientSystem.ToString(),
            };
            CosmosFileSourceKind kind = new CosmosFileSourceKind
            {
                StateFolder = Path.Combine(root, "client"),
                LinkSettings = settings,
                SerialPortOpener = cable == null ? null : (name, speed) => cable.A,
            };
            kind.Log = line => Add("[client] " + line);
            return await kind.OpenAsync(new Dictionary<string, string>()).WaitAsync(TimeSpan.FromSeconds(30));
        }

        private static Dictionary<string, string> SerialSettings()
        {
            return new Dictionary<string, string>
            {
                [CosmosLinkSettings.LinkId] = CosmosLinkSettings.LinkHdlc,
                [CosmosLinkSettings.HdlcModeId] = CosmosLinkSettings.HdlcSerial,
                [CosmosLinkSettings.SerialPortId] = "COM42",
                [CosmosLinkSettings.SerialSpeedId] = "115200",
            };
        }

        private static Dictionary<string, string> TcpSettings(int port)
        {
            return new Dictionary<string, string>
            {
                [CosmosLinkSettings.LinkId] = CosmosLinkSettings.LinkHdlc,
                [CosmosLinkSettings.HdlcModeId] = CosmosLinkSettings.HdlcTcpClient,
                [CosmosLinkSettings.HdlcHostId] = "127.0.0.1",
                [CosmosLinkSettings.HdlcPortId] = port.ToString(),
            };
        }

        private static async Task ReadsTheFileAsync(IFileSource source, string when)
        {
            IReadOnlyList<FileMetadata> machines = await source.ListAsync("/").WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Single(machines);
            Assert.Equal(NodeMachine, machines[0].Name);
            using Stream read = await source.OpenReadAsync("/" + NodeMachine + "/HELLO:SYMB").WaitAsync(TimeSpan.FromSeconds(30));
            MemoryStream copy = new MemoryStream();
            await read.CopyToAsync(copy);
            Assert.True("hello from the node" == System.Text.Encoding.ASCII.GetString(copy.ToArray()), "the file read " + when);
        }

        /// <summary>
        /// A bare LAPB station of the client system on a line: it brings LAPB up and answers it, as a
        /// second line of the same machine with nothing on it yet.
        /// </summary>
        private static async Task RunLapbStationAsync(IByteDuplex line, CancellationToken token)
        {
            try
            {
                using LapbLayerAdapter adapter = new LapbLayerAdapter("station", line, new LapbLayer(ClientSystem));
                adapter.Initiate();
                try
                {
                    await adapter.RunAsync(token, TimeSpan.FromMilliseconds(20));
                }
                catch (OperationCanceledException)
                {
                }
            }
            finally
            {
                (line as IDisposable)?.Dispose();
            }
        }

        private static async Task<TcpBridgeTransport> ConnectWithRetryAsync(int port, CancellationToken token)
        {
            for (int i = 0; ; i++)
            {
                try
                {
                    return await TcpBridgeTransport.ConnectAsync("127.0.0.1", port, token);
                }
                catch (SocketException) when (i < 100)
                {
                    await Task.Delay(50, token);
                }
            }
        }

        private static async Task WaitForLogAsync(XmsgNodeService service, string text)
        {
            DateTime until = DateTime.UtcNow.AddSeconds(30);
            while (!HasLog(service, text))
            {
                Assert.True(DateTime.UtcNow < until, "the node never logged: " + text);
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

        private static string NewRoot()
        {
            string root = Path.Combine(Path.GetTempPath(), "xmsg-node-multilink-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(root, "served", "SYSTEM"));
            Directory.CreateDirectory(Path.Combine(root, "node"));
            Directory.CreateDirectory(Path.Combine(root, "client"));
            File.WriteAllText(Path.Combine(root, "served", "SYSTEM", "HELLO.SYMB"), "hello from the node");
            return root;
        }

        private void Add(string line)
        {
            lock (_lines)
            {
                _lines.Add(line);
            }
        }

        private static int FreePort()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }
    }
}
