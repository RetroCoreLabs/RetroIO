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
    /// The node service as RetroServer runs it, on an HDLC line instead of Ethernet, serving COSMOS
    /// files. The line is a pair of crossed in-memory streams (<see cref="CrossedStreams"/>) handed
    /// to the node as its serial port, so no real port is opened; everything else is the real code
    /// on both ends: HDLC framing, LAPB, XMSG, the file server and the COSMOS file source.
    /// </summary>
    public sealed class XmsgNodeHdlcTests
    {
        private const ushort ClientSystem = 19999;
        private const ushort NodeSystem = 102;
        private const string NodeMachine = "D102";

        private readonly ITestOutputHelper _output;
        private readonly List<string> _lines = new List<string>();

        public XmsgNodeHdlcTests(ITestOutputHelper output)
        {
            _output = output;
        }

        /// <summary>
        /// A COSMOS client on the other end of the line lists the node, writes a file to it and reads
        /// it back.
        /// </summary>
        /// <returns>
        /// The test.
        /// </returns>
        [Fact]
        public async Task HdlcSerialLine_NodeServesFiles_ClientListsWritesAndReads()
        {
            string root = Path.Combine(Path.GetTempPath(), "xmsg-node-hdlc-test-" + Guid.NewGuid().ToString("N"));
            string served = Path.Combine(root, "served");
            string nodeState = Path.Combine(root, "node");
            string clientState = Path.Combine(root, "client");
            Directory.CreateDirectory(Path.Combine(served, "SYSTEM"));
            Directory.CreateDirectory(nodeState);
            Directory.CreateDirectory(clientState);
            File.WriteAllText(Path.Combine(served, "SYSTEM", "HELLO.SYMB"), "hello from the node");

            CrossedStreams cable = new CrossedStreams();
            string? nodePort = null;
            int nodeSpeed = 0;
            XmsgNodeService service = new XmsgNodeService(
                new XmsgNodeServiceOptions
                {
                    SystemNumber = NodeSystem,
                    PeerSystemNumber = ClientSystem,
                    Link = XmsgNodeServiceOptions.LinkHdlc,
                    HdlcMode = XmsgNodeServiceOptions.HdlcSerial,
                    SerialPort = "COM9",
                    SerialSpeed = 115200,
                    SerialPortOpener = (name, speed) =>
                    {
                        nodePort = name;
                        nodeSpeed = speed;
                        return cable.B;
                    },
                    PluginPort = FreePort(),
                    StateDirectory = nodeState,
                    FileStore = new FaUserFolders(served),
                },
                null);

            CosmosFileSourceKind kind = new CosmosFileSourceKind
            {
                StateFolder = clientState,
                LinkSettings = new Dictionary<string, string>
                {
                    [CosmosLinkSettings.SystemId] = ClientSystem.ToString(),
                    [CosmosLinkSettings.LinkId] = CosmosLinkSettings.LinkHdlc,
                    [CosmosLinkSettings.HdlcModeId] = CosmosLinkSettings.HdlcSerial,
                    [CosmosLinkSettings.SerialPortId] = "COM42",
                    [CosmosLinkSettings.SerialSpeedId] = "115200",
                },
                SerialPortOpener = (name, speed) => cable.A,
            };
            kind.Log = line => Add("[client] " + line);

            try
            {
                await service.StartAsync(CancellationToken.None);

                using IFileSource source = await kind.OpenAsync(new Dictionary<string, string>()).WaitAsync(TimeSpan.FromSeconds(30));
                Assert.Equal("COM9", nodePort);
                Assert.Equal(115200, nodeSpeed);

                IReadOnlyList<FileMetadata> machines = await source.ListAsync("/");
                Assert.Single(machines);
                Assert.Equal(NodeMachine, machines[0].Name);

                byte[] content = new byte[1500];
                for (int i = 0; i < content.Length; i++)
                {
                    content[i] = (byte)('A' + (i % 26));
                }

                string path = "/" + NodeMachine + "/RIOTEST:TXT";
                await source.WriteAsync(path, new MemoryStream(content));
                using (Stream read = await source.OpenReadAsync(path))
                {
                    MemoryStream copy = new MemoryStream();
                    await read.CopyToAsync(copy);
                    Assert.Equal(Convert.ToHexString(content), Convert.ToHexString(copy.ToArray()));
                }

                // The node heard its peer on the line, and real bytes crossed it both ways.
                Assert.True(service.PeerHeard);
                Assert.True(cable.A.Written > 1500, "the client wrote " + cable.A.Written + " bytes");
                Assert.True(cable.B.Written > 1500, "the node wrote " + cable.B.Written + " bytes");
            }
            finally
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
        }

        /// <summary>
        /// A link setting that is neither Ethernet nor HDLC is refused: the node does not start, and
        /// says why.
        /// </summary>
        /// <returns>
        /// The test.
        /// </returns>
        [Fact]
        public async Task UnknownLink_IsRefused_AndSaid()
        {
            string state = Path.Combine(Path.GetTempPath(), "xmsg-node-hdlc-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(state);
            XmsgNodeService service = new XmsgNodeService(
                new XmsgNodeServiceOptions
                {
                    SystemNumber = NodeSystem,
                    PeerSystemNumber = ClientSystem,
                    Link = "x25",
                    PluginPort = FreePort(),
                    StateDirectory = state,
                },
                null);
            try
            {
                await service.StartAsync(CancellationToken.None);
                await service.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10));
                List<TelemetryLogRecord> said = new List<TelemetryLogRecord>();
                service.Telemetry.CollectLog(0, said);
                Assert.Contains(said, m => m.Message.Contains("link setting is not understood", StringComparison.Ordinal));
            }
            finally
            {
                await service.StopAsync(CancellationToken.None);
                service.Dispose();
                Directory.Delete(state, true);
            }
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
