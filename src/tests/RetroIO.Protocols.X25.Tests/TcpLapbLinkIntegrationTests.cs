//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Threading;
using Microsoft.Extensions.Logging;
using NUnit.Framework;
using RetroIO.Protocols.Link;
using RetroIO.Protocols.Link.Lapb;
using RetroIO.Protocols.Link.Lines;
using RetroIO.Protocols.Link.Models;
using RetroIO.Protocols.X25.Layers;
using RetroIO.Protocols.X25.Models;
using RetroIO.Protocols.X25.Runtime.Layers;
using RetroIO.Protocols.X25.Runtime.Models;

namespace RetroIO.Protocols.X25.Tests
{
    /// <summary>
    /// Integration tests for TcpLapbLink - loopback communication tests
    /// </summary>
    [TestFixture]
    public class TcpLapbLinkIntegrationTests
    {
        private ILogger _logger = null!;
        private ILoggerFactory _loggerFactory = null!;

        [SetUp]
        public void Setup()
        {
            _loggerFactory = LoggerFactory.Create(builder =>
            {
                builder.AddConsole();
                builder.SetMinimumLevel(LogLevel.Debug);
            });
            _logger = _loggerFactory.CreateLogger<TcpLapbLinkIntegrationTests>();
        }

        [TearDown]
        public void TearDown()
        {
            _loggerFactory?.Dispose();
        }

        #region Connection Tests

        [Test]
        public void TcpLapbLink_ServerMode_StartsListening()
        {
            // Arrange
            var config = new TcpLapbLinkConfig
            {
                Name = "Server0",
                Mode = TcpMode.Server,
                Port = 0,
                RemoteMachineId = "REMOTE"
            };

            using var server = new TcpLapbLink(_logger, config);

            // Act
            bool started = server.Start();

            // Assert
            Assert.That(started, Is.True);
            Assert.That(server.Status, Is.EqualTo(LinkStatus.Active));
        }

        [Test]
        public void TcpLapbLink_ClientServerLoopback_Connects()
        {
            // Arrange
            var serverConfig = new TcpLapbLinkConfig
            {
                Name = "Server0",
                Mode = TcpMode.Server,
                Port = 0,
                RemoteMachineId = "SERVER"
            };

            var clientConfig = new TcpLapbLinkConfig
            {
                Name = "Client0",
                Mode = TcpMode.Client,
                RemoteAddress = "127.0.0.1",
                Port = 0, // set from server.BoundPort once it listens
                ConnectTimeoutMs = 5000,
                RemoteMachineId = "CLIENT"
            };

            using var server = new TcpLapbLink(_logger, serverConfig);
            using var client = new TcpLapbLink(_logger, clientConfig);

            // Act
            server.Start();
            clientConfig.Port = server.BoundPort;

            client.Start();
            SpinWait.SpinUntil(() => client.Status == LinkStatus.Active, 5000);

            // Assert
            Assert.That(server.Status, Is.EqualTo(LinkStatus.Active));
            Assert.That(client.Status, Is.EqualTo(LinkStatus.Active));
        }

        [Test]
        public void TcpLapbLink_ClientServerLoopback_LapbConnects()
        {
            // Arrange
            var serverConfig = new TcpLapbLinkConfig
            {
                Name = "Server0",
                Mode = TcpMode.Server,
                Port = 0,
                RemoteMachineId = "SERVER",
                T1TimeoutMs = 1000,
                T2TimeoutMs = 500
            };

            var clientConfig = new TcpLapbLinkConfig
            {
                Name = "Client0",
                Mode = TcpMode.Client,
                RemoteAddress = "127.0.0.1",
                Port = 0, // set from server.BoundPort once it listens
                ConnectTimeoutMs = 5000,
                RemoteMachineId = "CLIENT",
                T1TimeoutMs = 1000,
                T2TimeoutMs = 500
            };

            using var server = new TcpLapbLink(_logger, serverConfig);
            using var client = new TcpLapbLink(_logger, clientConfig);

            LapbState? serverLapbState = null;
            LapbState? clientLapbState = null;

            server.LapbStateChanged += (s, e) => serverLapbState = e.NewState;
            client.LapbStateChanged += (s, e) => clientLapbState = e.NewState;

            // Act
            server.Start();
            clientConfig.Port = server.BoundPort;

            client.Start();
            SpinWait.SpinUntil(() => client.Status == LinkStatus.Active, 5000);

            // Initiate LAPB connection from client
            client.Connect();
            SpinWait.SpinUntil(() => client.LapbState == LapbState.DataTransfer && server.LapbState == LapbState.DataTransfer, 5000);

            // Assert
            Assert.That(client.LapbState, Is.EqualTo(LapbState.DataTransfer));
            Assert.That(server.LapbState, Is.EqualTo(LapbState.DataTransfer));
        }

        #endregion

        #region Data Transfer Tests

        [Test]
        public void TcpLapbLink_DataTransfer_SendsAndReceives()
        {
            // Arrange
            var serverConfig = new TcpLapbLinkConfig
            {
                Name = "Server0",
                Mode = TcpMode.Server,
                Port = 0,
                RemoteMachineId = "SERVER",
                T1TimeoutMs = 1000,
                T2TimeoutMs = 500
            };

            var clientConfig = new TcpLapbLinkConfig
            {
                Name = "Client0",
                Mode = TcpMode.Client,
                RemoteAddress = "127.0.0.1",
                Port = 0, // set from server.BoundPort once it listens
                ConnectTimeoutMs = 5000,
                RemoteMachineId = "CLIENT",
                T1TimeoutMs = 1000,
                T2TimeoutMs = 500
            };

            using var server = new TcpLapbLink(_logger, serverConfig);
            using var client = new TcpLapbLink(_logger, clientConfig);

            X25Packet? receivedPacket = null;
            var packetReceived = new ManualResetEvent(false);

            server.PayloadReceived += (link, payload, length) =>
            {
                receivedPacket = new X25Packet(payload);
                packetReceived.Set();
            };

            // Act - Start and connect
            server.Start();
            clientConfig.Port = server.BoundPort;

            client.Start();
            SpinWait.SpinUntil(() => client.Status == LinkStatus.Active, 5000);

            client.Connect();
            SpinWait.SpinUntil(() => client.LapbState == LapbState.DataTransfer && server.LapbState == LapbState.DataTransfer, 5000);

            // Verify LAPB is connected
            Assert.That(client.LapbState, Is.EqualTo(LapbState.DataTransfer), "Client LAPB should be connected");

            // Create a simple X.25 Data packet
            // GFI=0x10 (modulo 8), LCN=1, PTI=0x00 (Data P(S)=0, P(R)=0)
            byte[] x25Packet = new byte[] { 0x10, 0x01, 0x00, 0x48, 0x65, 0x6C, 0x6C, 0x6F }; // "Hello"
            bool sent = client.SendData(x25Packet);

            // Wait for packet
            bool received = packetReceived.WaitOne(2000);

            // Assert
            Assert.That(sent, Is.True, "Packet should be sent");
            Assert.That(received, Is.True, "Packet should be received within timeout");
            Assert.That(receivedPacket, Is.Not.Null, "Received packet should not be null");
            Assert.That(receivedPacket!.LCN, Is.EqualTo(1), "LCN should match");
        }

        #endregion

        #region Sequence Number Tests

        [Test]
        public void TcpLapbLink_MultiplePackets_SequenceNumbersIncrement()
        {
            // Arrange
            var serverConfig = new TcpLapbLinkConfig
            {
                Name = "Server0",
                Mode = TcpMode.Server,
                Port = 0,
                RemoteMachineId = "SERVER",
                T1TimeoutMs = 1000,
                T2TimeoutMs = 0
            };

            var clientConfig = new TcpLapbLinkConfig
            {
                Name = "Client0",
                Mode = TcpMode.Client,
                RemoteAddress = "127.0.0.1",
                Port = 0, // set from server.BoundPort once it listens
                ConnectTimeoutMs = 5000,
                RemoteMachineId = "CLIENT",
                T1TimeoutMs = 1000,
                T2TimeoutMs = 0
            };

            using var server = new TcpLapbLink(_logger, serverConfig);
            using var client = new TcpLapbLink(_logger, clientConfig);

            // Act - Connect
            server.Start();
            clientConfig.Port = server.BoundPort;
            client.Start();
            SpinWait.SpinUntil(() => client.Status == LinkStatus.Active, 5000);
            client.Connect();
            SpinWait.SpinUntil(() => client.LapbState == LapbState.DataTransfer && server.LapbState == LapbState.DataTransfer, 5000);

            // Get initial sequence numbers
            var (initialVS, _, _) = client.GetSequenceNumbers();

            // Send multiple packets
            byte[] x25Packet = new byte[] { 0x10, 0x01, 0x00, 0x41 };
            client.SendData(x25Packet);
            client.SendData(x25Packet);
            client.SendData(x25Packet);

            // Wait for the three frames to have gone out rather than sleeping a fixed time.
            byte expectedVS = (byte)((initialVS + 3) % 8);
            SpinWait.SpinUntil(() => client.GetSequenceNumbers().Item1 == expectedVS, 5000);

            // Get final sequence numbers
            var (finalVS, _, _) = client.GetSequenceNumbers();

            // Assert - V(S) should have incremented by 3
            Assert.That(finalVS, Is.EqualTo(expectedVS), "V(S) should increment for each I-frame sent");
        }

        #endregion

        #region LAPB Statistics Tests

        [Test]
        public void TcpLapbLink_AfterDataTransfer_StatisticsUpdated()
        {
            // Arrange
            var serverConfig = new TcpLapbLinkConfig
            {
                Name = "Server0",
                Mode = TcpMode.Server,
                Port = 0,
                RemoteMachineId = "SERVER"
            };

            var clientConfig = new TcpLapbLinkConfig
            {
                Name = "Client0",
                Mode = TcpMode.Client,
                RemoteAddress = "127.0.0.1",
                Port = 0, // set from server.BoundPort once it listens
                ConnectTimeoutMs = 5000,
                RemoteMachineId = "CLIENT"
            };

            using var server = new TcpLapbLink(_logger, serverConfig);
            using var client = new TcpLapbLink(_logger, clientConfig);

            // Act
            server.Start();
            clientConfig.Port = server.BoundPort;
            client.Start();
            SpinWait.SpinUntil(() => client.Status == LinkStatus.Active, 5000);
            client.Connect();
            SpinWait.SpinUntil(() => client.LapbState == LapbState.DataTransfer && server.LapbState == LapbState.DataTransfer, 5000);

            // Send a packet
            byte[] x25Packet = new byte[] { 0x10, 0x01, 0x00, 0x42 };
            client.SendData(x25Packet);
            SpinWait.SpinUntil(() => server.GetLapbStatistics().IFramesReceived > 0, 5000);

            // Get statistics
            var clientStats = client.GetLapbStatistics();
            var serverStats = server.GetLapbStatistics();

            // Assert
            Assert.That(clientStats.IFramesSent, Is.GreaterThan(0), "Client should have sent I-frames");
            Assert.That(serverStats.IFramesReceived, Is.GreaterThan(0), "Server should have received I-frames");
        }

        #endregion

        #region Hang-up Tests

        /// <summary>
        /// The machine at the other end of a server-mode link goes away (a D100 closed to swap its
        /// program, 2026-12-23): the link must see the TCP close or reset as a hang-up and take LAPB
        /// down, then take the next connection and bring LAPB up again.
        /// </summary>
        /// <remarks>
        /// The receive loop used to read only when DataAvailable was true. A closed or reset socket
        /// never makes that true, so the loop slept forever, LAPB stayed in data transfer and the far
        /// end looked up long after it had gone.
        /// </remarks>
        [TestCase(false, TestName = "TcpLapbLink_ServerMode_PeerClosesTcp_LapbGoesDown_AndReconnects")]
        [TestCase(true, TestName = "TcpLapbLink_ServerMode_PeerResetsTcp_LapbGoesDown_AndReconnects")]
        public void TcpLapbLink_ServerMode_PeerHangsUp(bool reset)
        {
            var serverConfig = new TcpLapbLinkConfig
            {
                Name = "Server0",
                Mode = TcpMode.Server,
                Port = 0,
                RemoteMachineId = "PEER",
                T1TimeoutMs = 1000,
                T2TimeoutMs = 100
            };

            using var server = new TcpLapbLink(_logger, serverConfig);
            Assert.That(server.Start(), Is.True);

            using (RawLapbPeer first = new RawLapbPeer(_logger, server.BoundPort))
            {
                Assert.That(SpinWait.SpinUntil(() => server.LapbState == LapbState.DataTransfer
                    && first.Line.State == LapbState.DataTransfer, 5000), Is.True, "LAPB did not come up the first time");

                first.HangUp(reset);

                Assert.That(SpinWait.SpinUntil(() => server.LapbState != LapbState.DataTransfer, 3000), Is.True,
                    "the hang-up was not seen: LAPB still in data transfer 3 s after the peer's TCP went away");
            }

            using (RawLapbPeer second = new RawLapbPeer(_logger, server.BoundPort))
            {
                Assert.That(SpinWait.SpinUntil(() => server.LapbState == LapbState.DataTransfer
                    && second.Line.State == LapbState.DataTransfer, 5000), Is.True, "LAPB did not come up after the reconnect");
            }
        }

        /// <summary>
        /// A far end made of a plain TCP socket and its own LAPB line (the DCE side), so a test can drop
        /// the TCP connection without a LAPB DISC first, as a machine that is shut down does.
        /// </summary>
        private sealed class RawLapbPeer : IDisposable
        {
            private readonly System.Net.Sockets.TcpClient _tcp;
            private readonly System.Net.Sockets.NetworkStream _stream;
            private readonly Thread _reader;
            private readonly Timer _ticker;

            public RawLapbPeer(ILogger logger, int port)
            {
                _tcp = new System.Net.Sockets.TcpClient();
                _tcp.NoDelay = true;
                _tcp.Connect("127.0.0.1", port);
                _stream = _tcp.GetStream();

                HdlcLapbLineOptions options = new HdlcLapbLineOptions(HdlcLapbLineRole.Dce, initiateLinkSetup: false)
                {
                    EscapeControlOctets = true,
                    T1Ms = 500,
                    T2Ms = 100,
                    T3Ms = int.MaxValue,
                };
                Line = new HdlcLapbLine(logger, "Peer", options, Write);
                _reader = new Thread(ReadLoop) { IsBackground = true, Name = "RawLapbPeer-Read" };
                _reader.Start();
                _ticker = new Timer(_ => Line.Tick(), null, 50, 50);
                Line.Connect();
            }

            public HdlcLapbLine Line { get; }

            /// <summary>
            /// Drops the TCP connection with no LAPB DISC: a clean close (FIN), or a reset (RST) when
            /// <paramref name="reset"/> is true.
            /// </summary>
            public void HangUp(bool reset)
            {
                _ticker.Change(Timeout.Infinite, Timeout.Infinite);
                if (reset)
                {
                    _tcp.Client.LingerState = new System.Net.Sockets.LingerOption(true, 0);
                }
                _tcp.Close();
            }

            public void Dispose()
            {
                _ticker.Dispose();
                _tcp.Close();
                _reader.Join(2000);
                Line.Dispose();
            }

            private bool Write(byte[] data)
            {
                try
                {
                    _stream.Write(data, 0, data.Length);
                    return true;
                }
                catch (Exception)
                {
                    // The peer hung up on purpose; a frame the line still sends after that has nowhere to go.
                    return false;
                }
            }

            private void ReadLoop()
            {
                byte[] buffer = new byte[4096];
                try
                {
                    int read;
                    while ((read = _stream.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        Line.Feed(buffer, read);
                    }
                }
                catch (Exception)
                {
                    // The socket was closed by HangUp or Dispose: the read ends there.
                }
            }
        }

        #endregion
    }
}
