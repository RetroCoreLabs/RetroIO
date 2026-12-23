//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using RetroIO.Protocols.Xmsg.Hosting.FileSources;
using Xunit;

namespace RetroIO.Protocols.Xmsg.Hosting.Tests
{
    /// <summary>
    /// C7 (Ronny, 2026-12-12): "The COSMOS link did not come up" now says how far it got, so a user can tell a machine
    /// that is not there from a line that is open to a machine that does not answer.
    /// </summary>
    public sealed class CosmosLinkNotUpTests
    {
        /// <summary>
        /// An HDLC line to a port that takes the connection and never answers: the line opened, LAPB never came up.
        /// </summary>
        /// <returns>
        /// The test.
        /// </returns>
        [Fact]
        public async Task AnHdlcLineToASilentPeer_SaysTheLineOpenedButLapbNeverCameUp()
        {
            TcpListener silent = new TcpListener(IPAddress.Loopback, 0);
            silent.Start();
            int port = ((IPEndPoint)silent.LocalEndpoint).Port;
            try
            {
                using TempFolder state = new TempFolder();
                CosmosLinkConfig config = CosmosLinkSettings.Resolve(new Dictionary<string, string>
                {
                    [CosmosLinkSettings.SystemId] = "19999",
                    [CosmosLinkSettings.LinkId] = CosmosLinkSettings.LinkHdlc,
                    [CosmosLinkSettings.HdlcModeId] = CosmosLinkSettings.HdlcTcpClient,
                    [CosmosLinkSettings.HdlcHostId] = "127.0.0.1",
                    [CosmosLinkSettings.HdlcPortId] = port.ToString(CultureInfo.InvariantCulture),
                });

                TimeoutException ex = await Assert.ThrowsAsync<TimeoutException>(() =>
                    CosmosLink.OpenAsync(config, state.Path, null, TimeSpan.FromSeconds(2), CancellationToken.None));
                Assert.Contains("LAPB never came up", ex.Message, StringComparison.Ordinal);
            }
            finally
            {
                silent.Stop();
            }
        }

        /// <summary>
        /// An Ethernet link to a hub port where nothing listens: the connection to the hub was never made.
        /// </summary>
        /// <returns>
        /// The test.
        /// </returns>
        /// <summary>
        /// A machine that takes the link but whose XMSG never answers our restart announcement: the open
        /// runs out of time and says so, instead of handing back a link on which every job waits for ever.
        /// </summary>
        /// <remarks>
        /// MEASURED 2026-12-23 on the real D100's HDLC line 1 (port 10364): it answered our SABM with
        /// <c>7e 01 73 00 64 fb aa 7e</c> (UA, node 100) and our first I frame, the restart announcement, with
        /// <c>7e 09 21 00 64 78 79 7e</c> (RR, N(R)=1), and then nothing. The link was handed back as up, the
        /// name-table walk waited for the announcement's answer, and the command line hung until killed.
        /// The fake peer here sends exactly those bytes.
        /// </remarks>
        [Fact]
        public async Task AMachineWhoseXmsgNeverAnswers_RunsOutOfTime_AndSaysXmsgDidNotAnswer()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            using CancellationTokenSource stop = new CancellationTokenSource();
            Task peer = Task.Run(async () =>
            {
                using TcpClient client = await listener.AcceptTcpClientAsync(stop.Token);
                NetworkStream stream = client.GetStream();
                byte[] ua = { 0x7e, 0x01, 0x73, 0x00, 0x64, 0xfb, 0xaa, 0x7e };
                byte[] rr = { 0x7e, 0x09, 0x21, 0x00, 0x64, 0x78, 0x79, 0x7e };
                byte[] buffer = new byte[4096];
                List<byte> frame = new List<byte>();
                bool sentRr = false;
                while (!stop.IsCancellationRequested)
                {
                    int n = await stream.ReadAsync(buffer, stop.Token);
                    if (n <= 0)
                    {
                        return;
                    }

                    for (int i = 0; i < n; i++)
                    {
                        if (buffer[i] != 0x7e)
                        {
                            frame.Add(buffer[i]);
                            continue;
                        }

                        if (frame.Count >= 2)
                        {
                            byte control = frame[1];
                            if (control == 0x3f)
                            {
                                await stream.WriteAsync(ua, stop.Token);
                            }
                            else if ((control & 1) == 0 && !sentRr)
                            {
                                sentRr = true;
                                await stream.WriteAsync(rr, stop.Token);
                            }
                        }

                        frame.Clear();
                    }
                }
            });

            try
            {
                using TempFolder state = new TempFolder();
                CosmosLinkConfig config = CosmosLinkSettings.Resolve(new Dictionary<string, string>
                {
                    [CosmosLinkSettings.SystemId] = "19999",
                    [CosmosLinkSettings.LinkId] = CosmosLinkSettings.LinkHdlc,
                    [CosmosLinkSettings.HdlcModeId] = CosmosLinkSettings.HdlcTcpClient,
                    [CosmosLinkSettings.HdlcHostId] = "127.0.0.1",
                    [CosmosLinkSettings.HdlcPortId] = port.ToString(CultureInfo.InvariantCulture),
                });

                Task<CosmosLink> open = CosmosLink.OpenAsync(config, state.Path, null, TimeSpan.FromSeconds(3), CancellationToken.None);
                Task first = await Task.WhenAny(open, Task.Delay(TimeSpan.FromSeconds(20)));
                Assert.True(first == open, "the open neither ended nor ran out of time");
                TimeoutException ex = await Assert.ThrowsAsync<TimeoutException>(() => open);
                Assert.Contains("never answered our XMSG restart announcement", ex.Message, StringComparison.Ordinal);
            }
            finally
            {
                stop.Cancel();
                listener.Stop();
                try
                {
                    await peer;
                }
                catch (OperationCanceledException)
                {
                    // The fake peer ends by cancellation.
                }
                catch (System.IO.IOException)
                {
                    // Or by the client closing the connection.
                }
                catch (SocketException)
                {
                    // Or by the listener stopping.
                }
            }
        }

        [Fact]
        public async Task AnEthernetLinkToNoHub_SaysTheHubWasNotReached()
        {
            TcpListener probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();

            using TempFolder state = new TempFolder();
            CosmosLinkConfig config = CosmosLinkSettings.Resolve(new Dictionary<string, string>
            {
                [CosmosLinkSettings.SystemId] = "19999",
                [CosmosLinkSettings.LinkId] = CosmosLinkSettings.LinkEthernet,
                [CosmosLinkSettings.EthernetModeId] = CosmosLinkSettings.EthernetTcpConnect,
                [CosmosLinkSettings.EthernetHostId] = "127.0.0.1",
                [CosmosLinkSettings.EthernetPortId] = port.ToString(CultureInfo.InvariantCulture),
                [CosmosLinkSettings.PeerSystemId] = "100",
            });

            TimeoutException ex = await Assert.ThrowsAsync<TimeoutException>(() =>
                CosmosLink.OpenAsync(config, state.Path, null, TimeSpan.FromSeconds(2), CancellationToken.None));
            Assert.Contains("never reached", ex.Message, StringComparison.Ordinal);
        }
    }
}
