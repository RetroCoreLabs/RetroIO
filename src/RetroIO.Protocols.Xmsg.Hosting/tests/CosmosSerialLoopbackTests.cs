//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using RetroIO.Protocols.Xmsg.Hosting.FileSources;
using RetroIO.Protocols.Xmsg.ListRouting;
using RetroIO.Protocols.Xmsg.Live;
using RetroIO.Protocols.Xmsg.Live.Seam;
using RetroIO.Protocols.Xmsg.Ndfs;
using RetroIO.Protocols.Xmsg.Node.Seam;
using RetroIO.Protocols.Xmsg.Servers.Fa;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;
using Xunit;
using Xunit.Abstractions;

namespace RetroIO.Protocols.Xmsg.Hosting.Tests
{
    /// <summary>
    /// The COSMOS file source on an HDLC line over a serial port, against RetroIO's own file
    /// server, both in this test process. The serial port is a pair of crossed in-memory streams
    /// (<see cref="CrossedStreams"/>), so no real port is opened; everything above the port is the
    /// real code: HDLC framing, LAPB, XMSG and the file-access conversation.
    /// </summary>
    public sealed class CosmosSerialLoopbackTests
    {
        private const ushort ClientSystem = 19999;
        private const ushort ServerSystem = 102;
        private const string ServerMachine = "D102";

        private readonly ITestOutputHelper _output;
        private readonly List<string> _lines = new List<string>();

        public CosmosSerialLoopbackTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public void SerialMode_TakesPortAndSpeed()
        {
            CosmosLinkConfig config = CosmosLinkSettings.Resolve(new Dictionary<string, string>
            {
                [CosmosLinkSettings.SystemId] = "19999",
                [CosmosLinkSettings.LinkId] = CosmosLinkSettings.LinkHdlc,
                [CosmosLinkSettings.HdlcModeId] = CosmosLinkSettings.HdlcSerial,
                [CosmosLinkSettings.SerialPortId] = "COM7",
                [CosmosLinkSettings.SerialSpeedId] = "921600",
            });

            Assert.Equal(CosmosLinkKind.HdlcSerial, config.Kind);
            Assert.True(config.IsHdlc);
            Assert.Equal("COM7", config.Host);
            Assert.Equal(921600, config.Port);
        }

        [Fact]
        public void SerialSpeeds_Are9600To921600_Default115200()
        {
            IReadOnlyList<OptionDescription> all = CosmosLinkSettings.Options;
            OptionDescription speed = Find(all, CosmosLinkSettings.SerialSpeedId);
            Assert.Equal(OptionKind.Choice, speed.Kind);
            Assert.Equal("115200", speed.Default);
            Assert.Equal(
                "9600,19200,38400,57600,115200,230400,460800,921600",
                string.Join(",", speed.Choices));

            OptionDescription port = Find(all, CosmosLinkSettings.SerialPortId);
            Assert.Equal(CosmosLinkSettings.HdlcModeId, port.ShownWhenId);
            Assert.False(string.IsNullOrEmpty(port.Description));
        }

        [Fact]
        public void SerialSpeed_OutsideTheList_IsRefused()
        {
            FileSourceException e = Assert.Throws<FileSourceException>(() => CosmosLinkSettings.Resolve(new Dictionary<string, string>
            {
                [CosmosLinkSettings.SystemId] = "19999",
                [CosmosLinkSettings.LinkId] = CosmosLinkSettings.LinkHdlc,
                [CosmosLinkSettings.HdlcModeId] = CosmosLinkSettings.HdlcSerial,
                [CosmosLinkSettings.SerialPortId] = "COM7",
                [CosmosLinkSettings.SerialSpeedId] = "300",
            }));
            Assert.Equal(FileSourceError.InvalidValue, e.Error);
        }

        [Fact]
        public async Task SerialLine_ListsTheServerNode_WritesAndReadsAFile()
        {
            using TempFolder served = new TempFolder();
            Directory.CreateDirectory(Path.Combine(served.Path, "SYSTEM"));
            File.WriteAllText(Path.Combine(served.Path, "SYSTEM", "HELLO.SYMB"), "hello from the server");

            using TempFolder clientState = new TempFolder();
            using TempFolder serverState = new TempFolder();
            CrossedStreams cable = new CrossedStreams();
            string? openedPort = null;
            int openedSpeed = 0;

            CosmosFileSourceKind kind = new CosmosFileSourceKind
            {
                StateFolder = clientState.Path,
                LinkSettings = new Dictionary<string, string>
                {
                    [CosmosLinkSettings.SystemId] = ClientSystem.ToString(),
                    [CosmosLinkSettings.LinkId] = CosmosLinkSettings.LinkHdlc,
                    [CosmosLinkSettings.HdlcModeId] = CosmosLinkSettings.HdlcSerial,
                    [CosmosLinkSettings.SerialPortId] = "COM42",
                    [CosmosLinkSettings.SerialSpeedId] = "115200",
                },
                SerialPortOpener = (name, speed) =>
                {
                    openedPort = name;
                    openedSpeed = speed;
                    return cable.A;
                },
            };
            kind.Log = line => Add("[client] " + line);

            // The served node on the other end of the cable.
            List<RoutingTableEntry> routes = new TopologyConfig
            {
                Self = ServerSystem,
                Nodes =
                {
                    new TopologyNode { Id = ServerSystem, Reach = "local" },
                    new TopologyNode { Id = ClientSystem, Reach = "neighbour", Link = 1 },
                },
            }.BuildRoutingEntries(ServerSystem);
            XmsgLogHandler serverLog = line => Add("[server] " + line);
            FaServer files = XmsgNodeBuilder.CreateFileServer(new FaUserFolders(served.Path), 0, serverState.Path, serverLog);
            using SerialBridgeTransport serverLine = new SerialBridgeTransport(cable.B);
            LapbLayer lapb = new LapbLayer(ServerSystem);
            using LapbLayerAdapter adapter = new LapbLayerAdapter("serial:loopback", serverLine, lapb) { Log = serverLog };
            XmsgHostedNode node = XmsgNodeBuilder.Build(
                adapter, ServerSystem, routes,
                new XmsgNodeOptions { StateDirectory = serverState.Path, FileServer = files, Log = serverLog });
            adapter.LoopTick += () => node.Host.Pump();
            adapter.Initiate();
            using CancellationTokenSource stop = new CancellationTokenSource();
            Task pump = adapter.RunAsync(stop.Token, TimeSpan.FromMilliseconds(20));

            try
            {
                using IFileSource source = await kind.OpenAsync(new Dictionary<string, string>()).WaitAsync(TimeSpan.FromSeconds(30));
                Assert.Equal("COM42", openedPort);
                Assert.Equal(115200, openedSpeed);

                IReadOnlyList<FileMetadata> machines = await source.ListAsync("/");
                Assert.Single(machines);
                Assert.Equal(ServerMachine, machines[0].Name);

                byte[] content = new byte[1500];
                for (int i = 0; i < content.Length; i++)
                {
                    content[i] = (byte)('A' + (i % 26));
                }

                string path = "/" + ServerMachine + "/RIOTEST:TXT";
                await source.WriteAsync(path, new MemoryStream(content));
                using (Stream read = await source.OpenReadAsync(path))
                {
                    MemoryStream copy = new MemoryStream();
                    await read.CopyToAsync(copy);
                    Assert.Equal(Convert.ToHexString(content), Convert.ToHexString(copy.ToArray()));
                }

                // Real bytes crossed the cable both ways.
                Assert.True(cable.A.Written > 1500, "the client wrote " + cable.A.Written + " bytes");
                Assert.True(cable.B.Written > 1500, "the server wrote " + cable.B.Written + " bytes");
            }
            finally
            {
                stop.Cancel();
                try
                {
                    await pump.WaitAsync(TimeSpan.FromSeconds(5));
                }
                catch (OperationCanceledException)
                {
                    // The pump ends by cancellation.
                }

                lock (_lines)
                {
                    for (int i = 0; i < _lines.Count; i++)
                    {
                        _output.WriteLine(_lines[i]);
                    }
                }
            }
        }

        private void Add(string line)
        {
            lock (_lines)
            {
                _lines.Add(line);
            }
        }

        private static OptionDescription Find(IReadOnlyList<OptionDescription> all, string id)
        {
            for (int i = 0; i < all.Count; i++)
            {
                if (all[i].Id == id)
                {
                    return all[i];
                }
            }

            throw new KeyNotFoundException(id);
        }
    }
}
