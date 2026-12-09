//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;

using RetroIO.Protocols.Xmsg.Live.Seam;
using RetroIO.Protocols.Xmsg.Node.Seam;

namespace RetroIO.Protocols.Xmsg.Plugins.Server
{
    /// <summary>
    /// The node's links to several machines: one <see cref="MultiPathLink"/> per machine, chosen for each datagram by
    /// the destination machine in its SINTRAN header.
    /// </summary>
    /// <remarks>
    /// <para><b>One node over many machines</b></para>
    /// <para>
    /// The node (<c>XmsgNodeHost</c>) sits on ONE link and keeps its datagram sequence, its sessions and its port
    /// numbers per remote machine already. So this table is that one link: a datagram going down is handed to the
    /// links of the machine named in its header, and what comes up from any machine goes to the node. The node's
    /// servers, its port allocator and its session numbers are therefore shared by every machine, which is what the
    /// RetroServer plan asks for ("one node number, many links"), without a second copy of the node.
    /// </para>
    /// <para><b>The destination is word 2 of the SINTRAN header</b></para>
    /// <para>
    /// Read with <see cref="SintranDatagramRelay.GetDestinationNode"/>. Checked on the wire 2026-12-06: our frame to
    /// D100 opens <c>2113 000E 0064 4E1F</c> (0x0064 = 100 at byte 4, 0x4E1F = 19999, us, at byte 6), and D100's
    /// acknowledgement back opens <c>2113 0003 4E1F 0064</c>.
    /// </para>
    /// <para><b>Machines reached through another</b></para>
    /// <para>
    /// A destination that is not a neighbour goes to the neighbour <see cref="SetRoute"/> names for it, unchanged:
    /// the neighbour relays it. A destination with neither is not sent, and the log says so.
    /// </para>
    /// <para><b>Passing datagrams on between machines</b></para>
    /// <para>
    /// With <see cref="LocalSystem"/> set, a datagram that arrives from one machine for ANOTHER machine the table has a
    /// way to is passed on to it and not given to the node: rewritten by SINTRAN's relay rule
    /// (<see cref="SintranDatagramRelay.MakeRelayed"/>: the hop count in byte 1 one lower, so <c>0x13</c> becomes
    /// <c>0x12</c> on the first hop, and the header checksum in bytes 12 and 13 computed again; Flags 1, the endpoints
    /// and the body unchanged, so acknowledgements stay between the two ends). A datagram with no hops left, or whose
    /// way leads back to the machine it came from, is dropped and logged. A datagram for us, or for a machine the
    /// table has no way to, goes to the node as before.
    /// </para>
    /// <para>
    /// The pass-on happens on the thread that received the datagram. That takes the arriving link's lock (an Ethernet
    /// link delivers under its own) and then the target's: no lock cycle, because every Ethernet link on one hub is
    /// delivered by that hub's one receive thread, and an HDLC line's path only queues what is sent to it
    /// (<see cref="MultiPathLink"/> sends it from the line's own loop).
    /// </para>
    /// </remarks>
    public sealed class PeerLinkTable : ILink
    {
        private readonly object _gate = new object();
        private readonly Dictionary<ushort, MultiPathLink> _peers = new Dictionary<ushort, MultiPathLink>();
        private readonly Dictionary<ushort, ushort> _via = new Dictionary<ushort, ushort>();
        private readonly string _name;
        private long _relayed;
        private long _relaysDropped;

        /// <summary>
        /// Initialises an empty table.
        /// </summary>
        /// <param name="name">
        /// The table's name, for the log.
        /// </param>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="name"/> is null.
        /// </exception>
        public PeerLinkTable(string name)
        {
            _name = name ?? throw new ArgumentNullException(nameof(name));
        }

        /// <inheritdoc/>
        public event LinkPayloadReceived? PayloadReceived;

        /// <inheritdoc/>
        public event LinkStatusChanged? StatusChanged;

        /// <summary>
        /// Gets or sets where the table's own lines go. Given to every machine's links as they are made.
        /// </summary>
        public XmsgLogHandler? Log { get; set; }

        /// <summary>
        /// Gets or sets our own system number; when not 0, datagrams between two other machines are passed on (see the
        /// remarks). 0, the default, gives every datagram to the node.
        /// </summary>
        public ushort LocalSystem { get; set; }

        /// <summary>
        /// Gets how many datagrams were passed on between machines.
        /// </summary>
        public long DatagramsRelayed
        {
            get { return Interlocked.Read(ref _relayed); }
        }

        /// <summary>
        /// Gets how many datagrams between machines were dropped: no hops left, or the way leads back.
        /// </summary>
        public long RelaysDropped
        {
            get { return Interlocked.Read(ref _relaysDropped); }
        }

        /// <summary>
        /// Gets or sets the frame log every machine's links record to.
        /// </summary>
        public XmsgFrameLog? FrameLog { get; set; }

        /// <inheritdoc/>
        public string Name
        {
            get { return _name; }
        }

        /// <summary>
        /// Gets <see cref="LinkStatus.Active"/> when a link to any machine is up, else <see cref="LinkStatus.Starting"/>.
        /// </summary>
        public LinkStatus Status
        {
            get
            {
                MultiPathLink[] peers = CopyLinks();
                for (int i = 0; i < peers.Length; i++)
                {
                    if (peers[i].Status == LinkStatus.Active)
                    {
                        return LinkStatus.Active;
                    }
                }

                return LinkStatus.Starting;
            }
        }

        /// <summary>
        /// Gets the links to a machine, making them the first time the machine is named.
        /// </summary>
        /// <param name="system">
        /// The machine's system number. Must not be 0.
        /// </param>
        /// <param name="capacity">
        /// How many paths the machine may have, used only when its links are made now.
        /// </param>
        /// <returns>
        /// The machine's links.
        /// </returns>
        /// <exception cref="ArgumentOutOfRangeException">
        /// Thrown when <paramref name="system"/> is 0.
        /// </exception>
        public MultiPathLink GetOrAddPeer(ushort system, int capacity)
        {
            if (system == 0)
            {
                throw new ArgumentOutOfRangeException(nameof(system), "System number 0 is no machine.");
            }

            MultiPathLink? made = null;
            lock (_gate)
            {
                if (_peers.TryGetValue(system, out MultiPathLink? existing))
                {
                    return existing;
                }

                made = new MultiPathLink("peer:" + system, capacity) { Log = Log, FrameLog = FrameLog };
                _peers.Add(system, made);
            }

            made.PayloadReceived += OnPayloadReceived;
            made.StatusChanged += OnStatusChanged;
            return made;
        }

        /// <summary>
        /// Gets the links to a machine when it has any.
        /// </summary>
        /// <param name="system">
        /// The machine's system number.
        /// </param>
        /// <param name="links">
        /// The machine's links, or null.
        /// </param>
        /// <returns>
        /// True when the machine is in the table.
        /// </returns>
        public bool TryGetPeer(ushort system, out MultiPathLink? links)
        {
            lock (_gate)
            {
                bool found = _peers.TryGetValue(system, out MultiPathLink? value);
                links = value;
                return found;
            }
        }

        /// <summary>
        /// Gets the system numbers of every machine in the table, in no set order.
        /// </summary>
        /// <returns>
        /// A fresh array.
        /// </returns>
        public ushort[] Peers()
        {
            lock (_gate)
            {
                ushort[] systems = new ushort[_peers.Count];
                _peers.Keys.CopyTo(systems, 0);
                return systems;
            }
        }

        /// <summary>
        /// Formats the link counters for the TAD terminal's <c>xmsg</c> command: one line per path to
        /// each machine, then the relay counts.
        /// </summary>
        /// <returns>
        /// The report lines (without a trailing prompt).
        /// </returns>
        /// <remarks>
        /// Only counters that exist are shown. Sent and Recv are frames handed to and taken from the
        /// line (<see cref="MultiPathLink"/>). Ack and Dup are the ND Ethernet link layer's own counts
        /// (acknowledgements received, data frames the peer sent again); Rsnd is LAPB's count of
        /// I-frames sent again after a REJ. A kind of link that keeps no such count shows a dash.
        /// </remarks>
        public string FormatStatisticsReport()
        {
            ushort[] systems = Peers();
            Array.Sort(systems);
            StringBuilder sb = new StringBuilder(256);
            sb.Append("  Sys  Link  State   Sent   Recv   Ack  Rsnd   Dup\r\n");
            for (int i = 0; i < systems.Length; i++)
            {
                if (!TryGetPeer(systems[i], out MultiPathLink? links) || links == null)
                {
                    continue;
                }

                MultiPathCounters[] paths = links.DescribePaths();
                for (int p = 0; p < paths.Length; p++)
                {
                    MultiPathCounters path = paths[p];
                    string ack = "-";
                    string resent = "-";
                    string duplicate = "-";
                    if (path.Link is EthernetLink ethernet)
                    {
                        ack = ethernet.AcknowledgementsReceived.ToString(CultureInfo.InvariantCulture);
                        duplicate = ethernet.DuplicateDataFramesReceived.ToString(CultureInfo.InvariantCulture);
                    }
                    else if (path.Link is LapbLayerAdapter lapb)
                    {
                        resent = lapb.Retransmissions.ToString(CultureInfo.InvariantCulture);
                    }

                    sb.Append("  ").Append(systems[i].ToString(CultureInfo.InvariantCulture).PadRight(5))
                      .Append(KindLabel(path.Kind).PadRight(6))
                      .Append((path.Up ? "up" : "down").PadRight(6))
                      .Append(path.FramesSent.ToString(CultureInfo.InvariantCulture).PadLeft(6))
                      .Append(path.FramesReceived.ToString(CultureInfo.InvariantCulture).PadLeft(7))
                      .Append(ack.PadLeft(6))
                      .Append(resent.PadLeft(6))
                      .Append(duplicate.PadLeft(6))
                      .Append("\r\n");
                }
            }

            sb.Append("  relayed ").Append(DatagramsRelayed.ToString(CultureInfo.InvariantCulture))
              .Append(", relay drops ").Append(RelaysDropped.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
            return sb.ToString();
        }

        /// <summary>
        /// Gives a kind of link a label of at most five letters for the statistics report.
        /// </summary>
        /// <param name="kind">
        /// The kind of link.
        /// </param>
        /// <returns>
        /// The label.
        /// </returns>
        private static string KindLabel(XmsgLinkKind kind)
        {
            switch (kind)
            {
                case XmsgLinkKind.Ethernet:
                    return "Eth";
                case XmsgLinkKind.HdlcTcp:
                    return "HDLC";
                case XmsgLinkKind.HdlcSerial:
                    return "Ser";
                default:
                    return "Other";
            }
        }

        /// <summary>
        /// Says which neighbour carries datagrams for a machine that is not a neighbour itself.
        /// </summary>
        /// <param name="destination">
        /// The machine reached through the neighbour.
        /// </param>
        /// <param name="neighbour">
        /// The neighbour that relays to it.
        /// </param>
        public void SetRoute(ushort destination, ushort neighbour)
        {
            lock (_gate)
            {
                _via[destination] = neighbour;
            }
        }

        /// <summary>
        /// Starts nothing: the service starts and stops each link itself.
        /// </summary>
        /// <returns>
        /// Always true.
        /// </returns>
        public bool Start()
        {
            return true;
        }

        /// <summary>
        /// Stops nothing: the service starts and stops each link itself.
        /// </summary>
        public void Stop()
        {
        }

        /// <summary>
        /// Sends a datagram on the links of the machine its header names, or of the neighbour that relays to it.
        /// </summary>
        /// <param name="payload">
        /// The datagram, starting at the SINTRAN header.
        /// </param>
        /// <returns>
        /// True when a link took it; false when the header cannot be read or no link leads to the machine.
        /// </returns>
        public bool SendData(ReadOnlySpan<byte> payload)
        {
            ushort destination = SintranDatagramRelay.GetDestinationNode(payload);
            if (destination == 0)
            {
                Log?.Invoke($"[link] {_name}: frame of {payload.Length} bytes not sent, its SINTRAN header cannot be read");
                return false;
            }

            MultiPathLink? links = FindWay(destination);
            if (links == null)
            {
                Log?.Invoke($"[link] {_name}: frame of {payload.Length} bytes for system {destination} not sent, no link leads to it");
                return false;
            }

            return links.SendData(payload);
        }

        /// <summary>
        /// Releases every machine's links.
        /// </summary>
        public void Dispose()
        {
            MultiPathLink[] peers = CopyLinks();
            for (int i = 0; i < peers.Length; i++)
            {
                peers[i].PayloadReceived -= OnPayloadReceived;
                peers[i].StatusChanged -= OnStatusChanged;
                peers[i].Dispose();
            }
        }

        /// <summary>
        /// Finds the links that lead to a machine: its own, or else those of the neighbour named for it.
        /// </summary>
        /// <param name="destination">
        /// The machine.
        /// </param>
        /// <returns>
        /// The links, or null when none lead to it.
        /// </returns>
        private MultiPathLink? FindWay(ushort destination)
        {
            lock (_gate)
            {
                if (_peers.TryGetValue(destination, out MultiPathLink? links))
                {
                    return links;
                }

                if (_via.TryGetValue(destination, out ushort neighbour) && _peers.TryGetValue(neighbour, out links))
                {
                    return links;
                }

                return null;
            }
        }

        /// <summary>
        /// Copies the machines' links out under the lock.
        /// </summary>
        /// <returns>
        /// A fresh array.
        /// </returns>
        private MultiPathLink[] CopyLinks()
        {
            lock (_gate)
            {
                MultiPathLink[] links = new MultiPathLink[_peers.Count];
                _peers.Values.CopyTo(links, 0);
                return links;
            }
        }

        /// <summary>
        /// Passes a datagram from any machine up to the node.
        /// </summary>
        /// <param name="link">
        /// The machine's links.
        /// </param>
        /// <param name="payload">
        /// The datagram.
        /// </param>
        /// <param name="length">
        /// The number of valid bytes.
        /// </param>
        private void OnPayloadReceived(ILink link, byte[] payload, int length)
        {
            if (TryRelay(link, payload, length))
            {
                return;
            }

            PayloadReceived?.Invoke(this, payload, length);
        }

        /// <summary>
        /// Passes a datagram between two other machines on, when it is one (see the remarks).
        /// </summary>
        /// <param name="from">
        /// The links of the machine it came from.
        /// </param>
        /// <param name="payload">
        /// The datagram.
        /// </param>
        /// <param name="length">
        /// The number of valid bytes.
        /// </param>
        /// <returns>
        /// True when the datagram was passed on or dropped here; false when it is for the node.
        /// </returns>
        private bool TryRelay(ILink from, byte[] payload, int length)
        {
            ushort self = LocalSystem;
            if (self == 0)
            {
                return false;
            }

            ReadOnlySpan<byte> datagram = new ReadOnlySpan<byte>(payload, 0, length);
            ushort destination = SintranDatagramRelay.GetDestinationNode(datagram);
            if (destination == 0 || destination == self)
            {
                return false;
            }

            MultiPathLink? to = FindWay(destination);
            if (to == null)
            {
                return false;
            }

            ushort source = SintranDatagramRelay.GetSourceNode(datagram);
            if (ReferenceEquals(to, from))
            {
                Interlocked.Increment(ref _relaysDropped);
                Log?.Invoke($"[link] {_name}: datagram from {source} for {destination} dropped, its way leads back to {from.Name}");
                return true;
            }

            byte[]? relayed = SintranDatagramRelay.ToRelayed(datagram);
            if (relayed == null)
            {
                Interlocked.Increment(ref _relaysDropped);
                Log?.Invoke($"[link] {_name}: datagram from {source} for {destination} dropped, no hops left");
                return true;
            }

            if (!to.SendData(relayed))
            {
                Interlocked.Increment(ref _relaysDropped);
                Log?.Invoke($"[link] {_name}: datagram from {source} for {destination} not passed on, no link to it is up");
                return true;
            }

            Interlocked.Increment(ref _relayed);
            return true;
        }

        /// <summary>
        /// Passes a status change of any machine's links on, naming the machine.
        /// </summary>
        /// <param name="link">
        /// The machine's links.
        /// </param>
        /// <param name="oldStatus">
        /// The status before.
        /// </param>
        /// <param name="newStatus">
        /// The status now.
        /// </param>
        /// <param name="reason">
        /// Why.
        /// </param>
        private void OnStatusChanged(ILink link, LinkStatus oldStatus, LinkStatus newStatus, string reason)
        {
            StatusChanged?.Invoke(this, oldStatus, newStatus, link.Name + ": " + reason);
        }
    }
}
