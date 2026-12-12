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
