//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;

namespace RetroIO.Protocols.Xmsg.Ethernet
{
    /// <summary>
    /// Builds an <see cref="IEthernetBackend"/> from a spec string, so how a node reaches the
    /// segment is one configuration value rather than a code path.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The spec strings deliberately match RetroCore's
    /// <c>Emulated.HW.Common.Network.EthernetBackendFactory</c>, so the same value configures an
    /// emulated ND machine and this library and the two are guaranteed to meet on the same
    /// segment.
    /// </para>
    /// <para><b>Supported specs</b></para>
    /// Forms and what they do:
    ///  - <c>udp</c>, <c>udp:port</c>, <c>udp:group:port</c> - a multicast
    ///    segment, default <c>239.3.9.4:3094</c>. Any number of nodes. NOT capturable when peers
    ///    share a host.
    ///  - <c>listen[:port]</c>, <c>tcp-listen[:port]</c> - wait for ONE peer.
    ///  - <c>tcp:host[:port]</c>, <c>host:port</c> - dial out to a
    ///    peer, or to a central relay that joins many nodes.
    ///  - <c>null</c>, <c>none</c> - a backend that carries nothing, for tests and for a node
    ///    configured without a segment.
    /// <para>
    /// <c>pcap:adapter</c> - a real host network adapter - is not built in this library, because it
    /// needs the SharpPcap and Npcap (or libpcap) dependency. A program that carries that
    /// dependency registers the maker once with <see cref="RegisterAdapterBackend"/> (the COSMOS
    /// link in <c>RetroIO.Protocols.Xmsg.Hosting</c> does). Without one, <c>pcap:</c> gives null:
    /// a caller asking for a real adapter is never quietly given another transport.
    /// </para>
    /// </remarks>
    public static class EthernetBackendFactory
    {
        private static Func<string, IEthernetBackend>? s_adapterBackend;

        /// <summary>
        /// Registers how a backend on a real network adapter is made, for the <c>pcap:</c> spec.
        /// </summary>
        /// <param name="make">
        /// Makes a backend for the adapter name that follows <c>pcap:</c>; an empty name means the
        /// default adapter. Null removes the maker.
        /// </param>
        public static void RegisterAdapterBackend(Func<string, IEthernetBackend>? make)
        {
            s_adapterBackend = make;
        }

        /// <summary>
        /// Creates a backend for a spec.
        /// </summary>
        /// <param name="spec">
        /// The transport spec; see the remarks on <see cref="EthernetBackendFactory"/>.
        /// </param>
        /// <returns>
        /// The backend, or <c>null</c> when the spec is empty or unrecognised.
        /// </returns>
        public static IEthernetBackend? FromSpec(string? spec)
        {
            if (string.IsNullOrWhiteSpace(spec))
            {
                return null;
            }

            string s = spec.Trim();

            if (s.Equals("null", StringComparison.OrdinalIgnoreCase)
                || s.Equals("none", StringComparison.OrdinalIgnoreCase))
            {
                return new NullEthernetBackend();
            }

            if (s.Equals("udp", StringComparison.OrdinalIgnoreCase)
                || s.StartsWith("udp:", StringComparison.OrdinalIgnoreCase)
                || s.StartsWith("udp-mcast:", StringComparison.OrdinalIgnoreCase))
            {
                return UdpEthernetBackend.FromSpec(s);
            }

            if (s.StartsWith("pcap:", StringComparison.OrdinalIgnoreCase))
            {
                // Only through the registered maker: a caller asking for a real adapter must never
                // be quietly given a different transport.
                Func<string, IEthernetBackend>? make = s_adapterBackend;
                return make == null ? null : make(s.Substring("pcap:".Length).Trim());
            }

            return TcpEthernetBackend.FromSpec(s);
        }
    }
}
