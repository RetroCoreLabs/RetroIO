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
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;

using RetroIO.Protocols.Xmsg.Live;
using RetroIO.Protocols.Xmsg.Live.Seam;
using RetroIO.Protocols.Xmsg.Node.Seam;
using RetroIO.Protocols.Xmsg.Plugins.Server;
using RetroIO.Telemetry;

using Xunit;
using Xunit.Abstractions;

namespace RetroIO.Protocols.Xmsg.Plugins.Tests
{
    /// <summary>
    /// Two of our nodes linked to each other over HDLC on TCP with the list of HDLC lines (setting <c>HdlcLinks</c>): one
    /// dials out, the other takes the call. The node that dials must start LAPB itself (send the first SABM); before
    /// 2026-12-09 neither side did, so the line stayed silent and both waited for ever.
    /// </summary>
    /// <remarks>
    /// <para>
    /// THE RULE (from the code and the measurements, 2026-12-09): a line the node opens itself gets the opening SABM at
    /// once, exactly as the older single HDLC line (<c>RunLineAsync</c>) and the COSMOS file source (<c>CosmosLink</c>)
    /// have always done toward D100. A line that called the node's listener is left to the caller, who starts it (real
    /// SINTRAN sends its own SABM when its line starts, lane 2 run, 2026-12-08). The SABM that kills a SINTRAN
    /// machine's XMSG is a different one: the one that would bring a dead link back after its retries are used up
    /// (LapbLayer, N2 case; LapbTimerTests), which the node never sends.
    /// </para>
    /// </remarks>
    public sealed class XmsgNodeToNodeTests
    {
        private const ushort NodeA = 102;
        private const ushort NodeB = 300;
        private const ushort StationOnA = 19999;
        private const ushort StationOnB = 19998;
        private const string CertificatePassword = "test-only";

        private readonly ITestOutputHelper _output;

        /// <summary>
        /// Initializes a new instance of the <see cref="XmsgNodeToNodeTests"/> class.
        /// </summary>
        /// <param name="output">
        /// Where the logs go.
        /// </param>
        public XmsgNodeToNodeTests(ITestOutputHelper output)
        {
            _output = output;
        }

        /// <summary>
        /// Node B dials node A (plain or TLS); the line between them comes up and a datagram from a machine on B
        /// reaches a machine on A through both nodes.
        /// </summary>
        /// <param name="tls">
        /// True for a TLS line between the nodes, false for a plain one.
        /// </param>
        /// <returns>
        /// The test.
        /// </returns>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task OneNodeDialsTheOther_TheLinkComesUpAndADatagramCrosses(bool tls)
        {
            string root = Path.Combine(Path.GetTempPath(), "xmsg-node-to-node-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            string certificateFile = Path.Combine(root, "node.pfx");
            byte[] pfx = MakePfx("node", CertificatePassword);
            File.WriteAllBytes(certificateFile, pfx);
            string pin;
            using (X509Certificate2 loaded = X509CertificateLoader.LoadPkcs12(pfx, CertificatePassword))
            {
                pin = XmsgTls.Sha256Thumbprint(loaded);
            }

            string security = tls ? " tls" : string.Empty;
            string dialSecurity = tls ? " tls:" + pin : string.Empty;
            using CancellationTokenSource stop = new CancellationTokenSource(TimeSpan.FromSeconds(90));

            // A takes calls from B and from its own machine (all dial-in lines on one port share plain or TLS); B dials A
            // and takes a plain call from its own machine.
            // Both listeners get port 0: the system picks a free port when each node binds it, and the node says which.
            // A port taken as free beforehand could be taken by another test process before the bind. B dials A, so B
            // is made once A's port is known.
            XmsgNodeService a = NewService(root, "a", NodeA, NodeB, 0,
                "in " + NodeB + security + ", in " + StationOnA + security, StationOnB + ":" + NodeB, certificateFile);
            XmsgNodeService? b = null;
            try
            {
                await a.StartAsync(CancellationToken.None);
                int portA = await ListenerPortAsync(a);
                b = NewService(root, "b", NodeB, NodeA, 0,
                    "out " + NodeA + " 127.0.0.1:" + portA + dialSecurity + ", in " + StationOnB, StationOnA + ":" + NodeA, certificateFile);
                await b.StartAsync(CancellationToken.None);
                int portB = await ListenerPortAsync(b);

                // THE POINT OF THE TEST: the line between the two nodes comes up on its own.
                await WaitForLogAsync(a, "LAPB is up to " + NodeB);
                await WaitForLogAsync(b, "LAPB is up to " + NodeA);

                TaskCompletionSource<byte[]> arrived = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
                IByteDuplex farLine = tls
                    ? await DialTlsWithRetryAsync(portA, pin, stop.Token)
                    : await ConnectWithRetryAsync(portA, stop.Token);
                Task farStation = RunStationAsync(farLine, StationOnA, null, arrived, null, stop.Token);
                await WaitForLogAsync(a, "LAPB is up to " + StationOnA);

                byte[] sent = Datagram(StationOnA, StationOnB);
                Task nearStation = RunStationAsync(await ConnectWithRetryAsync(portB, stop.Token), StationOnB, sent, null, null, stop.Token);

                byte[] got = await arrived.Task.WaitAsync(TimeSpan.FromSeconds(30));
                Assert.Equal(sent.Length, got.Length);
                Assert.True(SintranDatagramRelay.HasValidChecksum(got));
                Assert.Equal(sent[SintranDatagramRelay.HeaderSize], got[SintranDatagramRelay.HeaderSize]);
                Assert.Equal(sent[SintranDatagramRelay.HeaderSize + 3], got[SintranDatagramRelay.HeaderSize + 3]);

                stop.Cancel();
                await Task.WhenAll(farStation, nearStation);
            }
            finally
            {
                if (b != null)
                {
                    await StopAsync(b, "b");
                }

                await StopAsync(a, "a");
                Directory.Delete(root, true);
            }
        }

        /// <summary>
        /// On a line a machine dialled in on (as a SINTRAN machine does), the node does not send a SABM of its own: the
        /// caller starts LAPB, the node answers it, and nothing the node sends up to and after the link coming up is a
        /// SABM.
        /// </summary>
        /// <returns>
        /// The test.
        /// </returns>
        [Fact]
        public async Task ADialInLine_TheNodeSendsNoSabmOfItsOwn()
        {
            string root = Path.Combine(Path.GetTempPath(), "xmsg-node-to-node-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            using CancellationTokenSource stop = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            List<byte[]> heard = new List<byte[]>();
            TaskCompletionSource<bool> supervisoryHeard = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            XmsgNodeService a = NewService(root, "a", NodeA, StationOnA, 0, "in " + StationOnA, string.Empty, null);
            try
            {
                await a.StartAsync(CancellationToken.None);
                int port = await ListenerPortAsync(a);
                Task station = RunStationAsync(await ConnectWithRetryAsync(port, stop.Token), StationOnA, null, null,
                    delegate (string linkId, byte[] frame)
                    {
                        lock (heard)
                        {
                            heard.Add(frame);
                        }

                        // An RR (control 0000 0001 low bits, a supervisory frame) comes after the UA: by then the
                        // node has answered the caller, and any SABM of its own would have gone out before it.
                        if (frame.Length >= 2 && (frame[1] & 0x0F) == 0x01)
                        {
                            supervisoryHeard.TrySetResult(true);
                        }
                    },
                    stop.Token);

                await WaitForLogAsync(a, "LAPB is up to " + StationOnA);
                await supervisoryHeard.Task.WaitAsync(TimeSpan.FromSeconds(30));

                lock (heard)
                {
                    for (int i = 0; i < heard.Count; i++)
                    {
                        byte[] frame = heard[i];

                        // Control 0x2F with the P bit masked off is a SABM (LapbTimerTests uses the same test).
                        bool isSabm = frame.Length >= 2 && (frame[1] & 0xEF) == 0x2F;
                        Assert.False(isSabm, "the node sent a SABM of its own on a line that dialled in");
                    }
                }

                stop.Cancel();
                await station;
            }
            finally
            {
                await StopAsync(a, "a");
                Directory.Delete(root, true);
            }
        }

        /// <summary>
        /// Gives the port the node's HDLC listener got (the node is given port 0, so the system picks it at bind time).
        /// </summary>
        private static Task<int> ListenerPortAsync(XmsgNodeService service)
        {
            return service.HdlcListenerPortOpened.WaitAsync(TimeSpan.FromSeconds(30));
        }

        private static XmsgNodeService NewService(string root, string name, ushort self, ushort peer, int listenPort, string links, string through, string? certificateFile)
        {
            return new XmsgNodeService(
                new XmsgNodeServiceOptions
                {
                    SystemNumber = self,
                    PeerSystemNumber = peer,
                    EthernetEnabled = false,
                    HdlcLinks = links,
                    HdlcPort = listenPort,
                    HdlcIdleSeconds = 30,
                    ReachedThrough = through,
                    PluginPort = 0,
                    StateDirectory = Path.Combine(root, name),
                    TlsCertificatePath = certificateFile,
                    TlsCertificatePassword = certificateFile != null ? CertificatePassword : null,
                },
                null,
                null);
        }

        /// <summary>
        /// Makes a self-signed certificate with its private key, as the bytes of a .pfx file.
        /// </summary>
        private static byte[] MakePfx(string name, string? password)
        {
            using RSA key = RSA.Create(2048);
            CertificateRequest request = new CertificateRequest("CN=" + name, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using X509Certificate2 made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
            return made.Export(X509ContentType.Pkcs12, password);
        }

        /// <summary>
        /// A bare LAPB station of a machine on a line: starts LAPB as a SINTRAN machine does, sends one datagram once up
        /// when given one, hands the first datagram addressed to it to <paramref name="arrived"/>, and every frame it
        /// hears to <paramref name="heard"/>.
        /// </summary>
        private static async Task RunStationAsync(
            IByteDuplex line,
            ushort system,
            byte[]? send,
            TaskCompletionSource<byte[]>? arrived,
            LapbLayerAdapter.LinkRawFrameReceived? heard,
            CancellationToken token)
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
                if (heard != null)
                {
                    adapter.RawFrameReceived += heard;
                }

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

        private static async Task<XmsgStreamLine> DialTlsWithRetryAsync(int port, string pin, CancellationToken token)
        {
            DateTime giveUp = DateTime.UtcNow.AddSeconds(10);
            while (true)
            {
                try
                {
                    return await XmsgTls.DialAsync("127.0.0.1", port, pin, token);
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

        private async Task StopAsync(XmsgNodeService service, string name)
        {
            await service.StopAsync(CancellationToken.None);
            List<TelemetryLogRecord> nodeLog = new List<TelemetryLogRecord>();
            service.Telemetry.CollectLog(0, nodeLog);
            for (int i = 0; i < nodeLog.Count; i++)
            {
                _output.WriteLine("[node " + name + "] " + nodeLog[i].Message);
            }

            service.Dispose();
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
