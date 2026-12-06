//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;

using RetroIO.Protocols.Xmsg.Ethernet;
using RetroIO.Protocols.Xmsg.Live.Seam;
using RetroIO.Protocols.Xmsg.Node.Seam;
using RetroIO.Protocols.Xmsg.Plugins.Server;

using Xunit;

namespace RetroIO.Protocols.Xmsg.Plugins.Tests
{
    /// <summary>
    /// Several machines on one Ethernet hub (<see cref="EthernetHubMachines"/>): each station that addresses us gets its
    /// own link on the shared hub connection, datagrams go only to the machine they name, and the frame that made a
    /// link is not lost.
    /// </summary>
    public sealed class EthernetHubMachinesTests
    {
        /// <summary>
        /// Our system number in these tests, 19999 as in the live tests.
        /// </summary>
        private const ushort Self = 19999;

        /// <summary>
        /// Two machines open connections to us over one hub: each gets its own link, the connection request that made
        /// the link is answered (the remote ends come up), and each datagram goes only to the machine it names.
        /// </summary>
        [Fact]
        public void TwoMachinesOnOneHub_EachGetsItsOwnLink()
        {
            InProcessEthernetSegment segment = new InProcessEthernetSegment();
            using PeerLinkTable table = new PeerLinkTable("node");
            using EthernetHubMachines hub = new EthernetHubMachines(segment.CreatePort("us"), Self, table, 4, 8, "Ethernet hub");
            List<ushort> added = new List<ushort>();
            hub.MachineAdded += (system, link) => added.Add(system);
            hub.Start();
            hub.StartLearning();

            using EthernetLink d100 = RemoteStation(segment, 100);
            using EthernetLink d102 = RemoteStation(segment, 102);
            List<byte[]> at100 = Collect(d100);
            List<byte[]> at102 = Collect(d102);

            d100.Reopen();
            d102.Reopen();

            Assert.Equal(new ushort[] { 100, 102 }, added.ToArray());
            Assert.Equal(LinkStatus.Active, d100.Status);
            Assert.Equal(LinkStatus.Active, d102.Status);

            Assert.True(table.SendData(Datagram(102, Self)));
            Assert.True(table.SendData(Datagram(100, Self)));
            Assert.True(table.SendData(Datagram(102, Self)));

            Assert.Single(at100);
            Assert.Equal(2, at102.Count);
            Assert.Equal(100, SintranDatagramRelay.GetDestinationNode(at100[0]));
        }

        /// <summary>
        /// Datagrams from every machine on the hub reach the node.
        /// </summary>
        [Fact]
        public void DatagramsFromEveryMachineOnTheHub_ReachTheNode()
        {
            InProcessEthernetSegment segment = new InProcessEthernetSegment();
            using PeerLinkTable table = new PeerLinkTable("node");
            using EthernetHubMachines hub = new EthernetHubMachines(segment.CreatePort("us"), Self, table, 4, 8, "Ethernet hub");
            hub.Start();
            hub.StartLearning();
            List<ushort> heardFrom = new List<ushort>();
            table.PayloadReceived += (link, payload, length) => heardFrom.Add(SintranDatagramRelay.GetSourceNode(payload.AsSpan(0, length)));

            using EthernetLink d100 = RemoteStation(segment, 100);
            using EthernetLink d102 = RemoteStation(segment, 102);
            d100.Reopen();
            d102.Reopen();

            Assert.True(d100.SendData(Datagram(Self, 100)));
            Assert.True(d102.SendData(Datagram(Self, 102)));

            Assert.Equal(new ushort[] { 100, 102 }, heardFrom.ToArray());
        }

        /// <summary>
        /// A station talking to another station, not to us, makes no link.
        /// </summary>
        [Fact]
        public void AStationTalkingToAnother_MakesNoLink()
        {
            InProcessEthernetSegment segment = new InProcessEthernetSegment();
            using PeerLinkTable table = new PeerLinkTable("node");
            using EthernetHubMachines hub = new EthernetHubMachines(segment.CreatePort("us"), Self, table, 4, 8, "Ethernet hub");
            hub.Start();
            hub.StartLearning();

            // 100 opens a connection to 102, not to us.
            using EthernetLink d100To102 = new EthernetLink("100 to 102", 100, 102, segment.CreatePort("d100"));
            Assert.True(d100To102.Start());
            d100To102.Reopen();

            Assert.Empty(hub.Links());
            Assert.Empty(table.Peers());
        }

        /// <summary>
        /// The machine over the limit gets no link, and the log says so once.
        /// </summary>
        [Fact]
        public void AMachineOverTheLimit_GetsNoLink()
        {
            InProcessEthernetSegment segment = new InProcessEthernetSegment();
            using PeerLinkTable table = new PeerLinkTable("node");
            List<string> log = new List<string>();
            using EthernetHubMachines hub = new EthernetHubMachines(segment.CreatePort("us"), Self, table, 4, 1, "Ethernet hub") { Log = log.Add };
            hub.Start();
            hub.StartLearning();

            using EthernetLink d100 = RemoteStation(segment, 100);
            using EthernetLink d102 = RemoteStation(segment, 102);
            d100.Reopen();
            d102.Reopen();
            d102.Reopen();

            Assert.Equal(new ushort[] { 100 }, table.Peers());
            Assert.Equal(LinkStatus.Active, d100.Status);
            Assert.NotEqual(LinkStatus.Active, d102.Status);
            int refusals = 0;
            for (int i = 0; i < log.Count; i++)
            {
                if (log[i].Contains("system 102 addressed us, but 1 machines", StringComparison.Ordinal))
                {
                    refusals++;
                }
            }

            Assert.Equal(1, refusals);
        }

        /// <summary>
        /// The configured machine's link is made before any frame, and a frame from it makes no second link.
        /// </summary>
        [Fact]
        public void TheConfiguredMachine_GetsNoSecondLink()
        {
            InProcessEthernetSegment segment = new InProcessEthernetSegment();
            using PeerLinkTable table = new PeerLinkTable("node");
            using EthernetHubMachines hub = new EthernetHubMachines(segment.CreatePort("us"), Self, table, 4, 8, "Ethernet hub");
            EthernetLink configured = hub.AddConfigured(100);
            MultiPathLink paths = table.GetOrAddPeer(100, 4);
            paths.Attach(paths.AddPath("Ethernet hub", XmsgLinkKind.Ethernet, false, null), configured);
            hub.Start();
            Assert.True(configured.Start());
            int added = 0;
            hub.MachineAdded += (system, link) => added++;
            hub.StartLearning();

            using EthernetLink d100 = RemoteStation(segment, 100);
            d100.Reopen();

            Assert.Equal(0, added);
            Assert.Single(hub.Links());
            Assert.Equal(LinkStatus.Active, configured.Status);
            Assert.Throws<InvalidOperationException>(() => hub.AddConfigured(100));
        }

        /// <summary>
        /// Makes a remote station on the hub: its own port and its own link to us, started.
        /// </summary>
        /// <param name="segment">
        /// The hub.
        /// </param>
        /// <param name="system">
        /// The station's system number.
        /// </param>
        /// <returns>
        /// The station's link to us.
        /// </returns>
        private static EthernetLink RemoteStation(InProcessEthernetSegment segment, ushort system)
        {
            EthernetLink link = new EthernetLink("station " + system, system, Self, segment.CreatePort("d" + system));
            Assert.True(link.Start());
            return link;
        }

        /// <summary>
        /// Records every datagram a station receives.
        /// </summary>
        /// <param name="station">
        /// The station's link.
        /// </param>
        /// <returns>
        /// The list the datagrams go into.
        /// </returns>
        private static List<byte[]> Collect(EthernetLink station)
        {
            List<byte[]> seen = new List<byte[]>();
            station.PayloadReceived += (link, payload, length) => seen.Add(payload.AsSpan(0, length).ToArray());
            return seen;
        }

        /// <summary>
        /// Builds a datagram: a SINTRAN header with the destination and the source, and a byte of body.
        /// </summary>
        /// <param name="destination">
        /// The machine it is for.
        /// </param>
        /// <param name="source">
        /// The machine it is from.
        /// </param>
        /// <returns>
        /// The datagram.
        /// </returns>
        private static byte[] Datagram(ushort destination, ushort source)
        {
            byte[] datagram = new byte[SintranDatagramRelay.HeaderSize + 1];
            datagram[0] = SintranDatagramRelay.VersionProtocolValue;
            datagram[1] = SintranDatagramRelay.InitialHopCount;
            datagram[4] = (byte)(destination >> 8);
            datagram[5] = (byte)destination;
            datagram[6] = (byte)(source >> 8);
            datagram[7] = (byte)source;
            return datagram;
        }
    }
}
