//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;

using RetroIO.Protocols.Xmsg.Node.Seam;
using RetroIO.Protocols.Xmsg.Plugins.Server;

using Xunit;

namespace RetroIO.Protocols.Xmsg.Plugins.Tests
{
    /// <summary>
    /// The node's links to several machines (<see cref="PeerLinkTable"/>): each datagram goes to the machine its SINTRAN
    /// header names, or to the neighbour that relays to it; datagrams from every machine reach the node.
    /// </summary>
    public sealed class PeerLinkTableTests
    {
        /// <summary>
        /// Our system number in these tests, 19999 as in the live tests.
        /// </summary>
        private const ushort Self = 19999;

        /// <summary>
        /// Two machines, two links: each datagram goes only to the machine its header names.
        /// </summary>
        [Fact]
        public void EachDatagram_GoesToTheMachineItsHeaderNames()
        {
            using PeerLinkTable table = new PeerLinkTable("node");
            FakeLink d100 = AddUpMachine(table, 100);
            FakeLink sintranx = AddUpMachine(table, 200);

            Assert.True(table.SendData(Datagram(100)));
            Assert.True(table.SendData(Datagram(200)));
            Assert.True(table.SendData(Datagram(200)));

            Assert.Single(d100.Sent);
            Assert.Equal(2, sintranx.Sent.Count);
            Assert.Equal(100, SintranDatagramRelay.GetDestinationNode(d100.Sent[0]));
        }

        /// <summary>
        /// The <c>xmsg</c> report has one line per path to each machine, in machine order, with the frames each
        /// way; counters a kind of link does not keep show a dash, never a made-up zero.
        /// </summary>
        [Fact]
        public void StatisticsReport_HasOneLinePerPath_WithTheFramesEachWay()
        {
            using PeerLinkTable table = new PeerLinkTable("node");
            FakeLink sintranx = AddUpMachine(table, 200);
            FakeLink d100 = AddUpMachine(table, 100);

            table.SendData(Datagram(100));
            table.SendData(Datagram(200));
            table.SendData(Datagram(200));
            d100.Deliver(new byte[] { 1 });

            string report = table.FormatStatisticsReport();

            Assert.Equal(
                "  Sys  Link  State   Sent   Recv   Ack  Rsnd   Dup\r\n"
                + "  100  Other up         1      1     -     -     -\r\n"
                + "  200  Other up         2      0     -     -     -\r\n"
                + "  relayed 0, relay drops 0\r\n",
                report);
            Assert.Equal(2, sintranx.Sent.Count);
        }

        /// <summary>
        /// A machine that is not a neighbour is reached through the neighbour named for it, with the datagram unchanged.
        /// </summary>
        [Fact]
        public void AMachineBehindANeighbour_GoesToThatNeighbour_Unchanged()
        {
            using PeerLinkTable table = new PeerLinkTable("node");
            FakeLink d100 = AddUpMachine(table, 100);
            table.SetRoute(102, 100);

            byte[] datagram = Datagram(102);
            Assert.True(table.SendData(datagram));

            Assert.Single(d100.Sent);
            Assert.Equal(datagram, d100.Sent[0]);
        }

        /// <summary>
        /// A datagram for a machine with no link and no route is not sent, and the log says which machine.
        /// </summary>
        [Fact]
        public void AMachineWithNoLink_IsNotSent_AndTheLogSaysWhich()
        {
            List<string> log = new List<string>();
            using PeerLinkTable table = new PeerLinkTable("node") { Log = log.Add };
            FakeLink d100 = AddUpMachine(table, 100);

            Assert.False(table.SendData(Datagram(300)));

            Assert.Empty(d100.Sent);
            Assert.Contains(log, line => line.Contains("system 300", StringComparison.Ordinal));
        }

        /// <summary>
        /// A frame whose SINTRAN header cannot be read goes nowhere.
        /// </summary>
        [Fact]
        public void AnUnreadableHeader_IsNotSent()
        {
            using PeerLinkTable table = new PeerLinkTable("node");
            FakeLink d100 = AddUpMachine(table, 100);

            Assert.False(table.SendData(new byte[] { 0x21, 0x13, 0x00 }));
            Assert.Empty(d100.Sent);
        }

        /// <summary>
        /// Datagrams from every machine reach the node, and the table is up while any machine's link is.
        /// </summary>
        [Fact]
        public void DatagramsFromEveryMachine_ReachTheNode()
        {
            using PeerLinkTable table = new PeerLinkTable("node");
            Assert.Equal(LinkStatus.Starting, table.Status);

            FakeLink d100 = AddUpMachine(table, 100);
            FakeLink sintranx = AddUpMachine(table, 200);
            Assert.Equal(LinkStatus.Active, table.Status);

            List<ushort> heardFrom = new List<ushort>();
            table.PayloadReceived += delegate (ILink link, byte[] payload, int length)
            {
                Assert.Same(table, link);
                heardFrom.Add(SintranDatagramRelay.GetSourceNode(payload.AsSpan(0, length)));
            };

            d100.Deliver(Datagram(Self, 100));
            sintranx.Deliver(Datagram(Self, 200));

            Assert.Equal(new ushort[] { 100, 200 }, heardFrom.ToArray());
        }

        /// <summary>
        /// Naming a machine twice gives its same links, so a second line from it becomes a second path, not a second machine.
        /// </summary>
        [Fact]
        public void NamingAMachineTwice_GivesItsSameLinks()
        {
            using PeerLinkTable table = new PeerLinkTable("node");
            MultiPathLink first = table.GetOrAddPeer(100, 3);
            MultiPathLink second = table.GetOrAddPeer(100, 3);

            Assert.Same(first, second);
            Assert.Equal(new ushort[] { 100 }, table.Peers());
            Assert.Throws<ArgumentOutOfRangeException>(() => table.GetOrAddPeer(0, 3));
        }

        /// <summary>
        /// A datagram from one machine for another is passed on there by the relay rule (hop count one lower, header
        /// checksum new, Flags 1 and the rest unchanged) and does not reach the node.
        /// </summary>
        [Fact]
        public void ADatagramBetweenTwoMachines_IsPassedOn_ByTheRelayRule()
        {
            using PeerLinkTable table = new PeerLinkTable("node") { LocalSystem = Self };
            FakeLink d100 = AddUpMachine(table, 100);
            FakeLink d102 = AddUpMachine(table, 102);
            int toNode = 0;
            table.PayloadReceived += (link, payload, length) => toNode++;

            byte[] sent = Datagram(102, 100);
            sent[8] = 0x00;
            sent[9] = 0x10;
            SintranDatagramRelay.WriteChecksum(sent);
            d100.Deliver(sent);

            Assert.Equal(0, toNode);
            Assert.Single(d102.Sent);
            Assert.Empty(d100.Sent);
            byte[] relayed = d102.Sent[0];
            Assert.Equal(SintranDatagramRelay.InitialHopCount - 1, relayed[1]);
            Assert.True(SintranDatagramRelay.HasValidChecksum(relayed));
            for (int i = 0; i < relayed.Length; i++)
            {
                if (i != 1 && i != 12 && i != 13)
                {
                    Assert.Equal(sent[i], relayed[i]);
                }
            }

            Assert.Equal(1, table.DatagramsRelayed);
        }

        /// <summary>
        /// A datagram for a machine behind the neighbour it came from is dropped, not sent back.
        /// </summary>
        [Fact]
        public void ADatagramWhoseWayLeadsBack_IsDropped()
        {
            using PeerLinkTable table = new PeerLinkTable("node") { LocalSystem = Self };
            FakeLink d100 = AddUpMachine(table, 100);
            table.SetRoute(103, 100);

            d100.Deliver(WithChecksum(Datagram(103, 100)));

            Assert.Empty(d100.Sent);
            Assert.Equal(1, table.RelaysDropped);
        }

        /// <summary>
        /// A datagram with no hops left is dropped, not passed on.
        /// </summary>
        [Fact]
        public void ADatagramOutOfHops_IsDropped()
        {
            using PeerLinkTable table = new PeerLinkTable("node") { LocalSystem = Self };
            FakeLink d100 = AddUpMachine(table, 100);
            FakeLink d102 = AddUpMachine(table, 102);
            byte[] datagram = Datagram(102, 100);
            datagram[1] = 0;

            d100.Deliver(WithChecksum(datagram));

            Assert.Empty(d102.Sent);
            Assert.Equal(1, table.RelaysDropped);
        }

        /// <summary>
        /// Datagrams for us, and for machines the table has no way to, go to the node; with no local system set, every
        /// datagram does.
        /// </summary>
        [Fact]
        public void DatagramsForUs_OrWithNoWay_GoToTheNode()
        {
            using PeerLinkTable table = new PeerLinkTable("node") { LocalSystem = Self };
            FakeLink d100 = AddUpMachine(table, 100);
            FakeLink d102 = AddUpMachine(table, 102);
            int toNode = 0;
            table.PayloadReceived += (link, payload, length) => toNode++;

            d100.Deliver(WithChecksum(Datagram(Self, 100)));
            d100.Deliver(WithChecksum(Datagram(500, 100)));
            Assert.Equal(2, toNode);

            table.LocalSystem = 0;
            d100.Deliver(WithChecksum(Datagram(102, 100)));
            Assert.Equal(3, toNode);
            Assert.Empty(d102.Sent);
        }

        /// <summary>
        /// Writes a datagram's header checksum.
        /// </summary>
        /// <param name="datagram">
        /// The datagram.
        /// </param>
        /// <returns>
        /// The same datagram.
        /// </returns>
        private static byte[] WithChecksum(byte[] datagram)
        {
            SintranDatagramRelay.WriteChecksum(datagram);
            return datagram;
        }

        /// <summary>
        /// Adds a machine with one link that is up.
        /// </summary>
        /// <param name="table">
        /// The table.
        /// </param>
        /// <param name="system">
        /// The machine's system number.
        /// </param>
        /// <returns>
        /// The machine's link.
        /// </returns>
        private static FakeLink AddUpMachine(PeerLinkTable table, ushort system)
        {
            MultiPathLink paths = table.GetOrAddPeer(system, 3);
            FakeLink link = new FakeLink("line to " + system) { Status = LinkStatus.Active };
            int path = paths.AddPath("line", false, null);
            paths.Attach(path, link);
            return link;
        }

        /// <summary>
        /// Builds a datagram from us to a machine: a SINTRAN header with the destination and the source, and a byte of
        /// body.
        /// </summary>
        /// <param name="destination">
        /// The machine it is for.
        /// </param>
        /// <param name="source">
        /// The machine it is from; us when left out.
        /// </param>
        /// <returns>
        /// The datagram.
        /// </returns>
        private static byte[] Datagram(ushort destination, ushort source = Self)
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

        /// <summary>
        /// A stand-in link whose status the test sets and whose sends it records.
        /// </summary>
        private sealed class FakeLink : ILink
        {
            public FakeLink(string name)
            {
                Name = name;
            }

            public event LinkPayloadReceived? PayloadReceived;

            public event LinkStatusChanged? StatusChanged;

            public string Name { get; }

            public LinkStatus Status { get; set; } = LinkStatus.Starting;

            public List<byte[]> Sent { get; } = new List<byte[]>();

            public bool Start()
            {
                return true;
            }

            public void Stop()
            {
                StatusChanged?.Invoke(this, Status, LinkStatus.Stopped, "stopped");
            }

            public bool SendData(ReadOnlySpan<byte> payload)
            {
                if (Status != LinkStatus.Active)
                {
                    return false;
                }

                Sent.Add(payload.ToArray());
                return true;
            }

            public void Deliver(byte[] payload)
            {
                PayloadReceived?.Invoke(this, payload, payload.Length);
            }

            public void Dispose()
            {
            }
        }
    }
}
