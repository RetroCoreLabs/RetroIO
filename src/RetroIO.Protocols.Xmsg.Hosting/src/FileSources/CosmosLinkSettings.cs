//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.Globalization;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;

namespace RetroIO.Protocols.Xmsg.Hosting.FileSources
{
    /// <summary>
    /// The one central setting for how COSMOS machines are reached: our own system number and the
    /// link to the nearest machine. Every COSMOS connection shares it.
    /// </summary>
    /// <remarks>
    /// <para><b>Separate from the connection</b></para>
    /// <para>
    /// A program keeps these values in one place and builds its settings window from
    /// <see cref="Options"/> alone. A choice opens its own fields through
    /// <see cref="OptionDescription.ShownWhenId"/>; an option under a choice that is not picked is
    /// not checked and not used. The COSMOS kind (<see cref="CosmosFileSourceKind"/>) takes the
    /// values when it opens, from its <see cref="CosmosFileSourceKind.LinkSettings"/>.
    /// </para>
    /// <para><b>What can be picked is what RetroIO can do today</b></para>
    ///  - Ethernet over UDP multicast (<c>UdpEthernetBackend</c>), as an emulated ND machine's
    ///    <c>udp:group:port</c> network;
    ///  - Ethernet over TCP to a hub or gateway, dialling out or waiting for one peer
    ///    (<c>TcpEthernetBackend</c>);
    ///  - HDLC over TCP, dialling out or waiting for one peer (<c>TcpBridgeTransport</c>), the
    ///    byte stream an emulated ND machine's HDLC line offers.
    /// <para>
    /// Not offered because RetroIO cannot do them yet: Ethernet straight on a network adapter (the
    /// adapter backend is not built, <c>EthernetBackendFactory</c> refuses <c>pcap:</c>), and HDLC
    /// on a serial port (there is no serial byte transport for the XMSG link).
    /// </para>
    /// <para><b>One link at a time</b></para>
    /// <para>
    /// The settings describe one link. Timeouts and retries are not settings.
    /// </para>
    /// </remarks>
    public static class CosmosLinkSettings
    {
        /// <summary>
        /// The id of our own system number.
        /// </summary>
        public const string SystemId = "system";

        /// <summary>
        /// The id of the link type choice.
        /// </summary>
        public const string LinkId = "link";

        /// <summary>
        /// The link type value for Ethernet.
        /// </summary>
        public const string LinkEthernet = "ethernet";

        /// <summary>
        /// The link type value for HDLC.
        /// </summary>
        public const string LinkHdlc = "hdlc";

        /// <summary>
        /// The id of the Ethernet way choice.
        /// </summary>
        public const string EthernetModeId = "ethernet_mode";

        /// <summary>
        /// Ethernet over UDP multicast.
        /// </summary>
        public const string EthernetUdp = "udp";

        /// <summary>
        /// Ethernet over TCP, dialling a hub or gateway.
        /// </summary>
        public const string EthernetTcpConnect = "tcp_connect";

        /// <summary>
        /// Ethernet over TCP, waiting for one peer.
        /// </summary>
        public const string EthernetTcpListen = "tcp_listen";

        /// <summary>
        /// The id of the multicast group.
        /// </summary>
        public const string UdpGroupId = "udp_group";

        /// <summary>
        /// The id of the UDP port.
        /// </summary>
        public const string UdpPortId = "udp_port";

        /// <summary>
        /// The id of the Ethernet TCP host to dial.
        /// </summary>
        public const string EthernetHostId = "ethernet_host";

        /// <summary>
        /// The id of the Ethernet TCP port.
        /// </summary>
        public const string EthernetPortId = "ethernet_port";

        /// <summary>
        /// The id of the nearest machine's system number, needed on Ethernet.
        /// </summary>
        public const string PeerSystemId = "peer_system";

        /// <summary>
        /// The id of the HDLC way choice.
        /// </summary>
        public const string HdlcModeId = "hdlc_mode";

        /// <summary>
        /// HDLC over TCP, dialling the machine's line.
        /// </summary>
        public const string HdlcTcpClient = "tcp_client";

        /// <summary>
        /// HDLC over TCP, waiting for the machine's line to dial us.
        /// </summary>
        public const string HdlcTcpServer = "tcp_server";

        /// <summary>
        /// The id of the HDLC TCP host to dial.
        /// </summary>
        public const string HdlcHostId = "hdlc_host";

        /// <summary>
        /// The id of the HDLC TCP port.
        /// </summary>
        public const string HdlcPortId = "hdlc_port";

        private static readonly string[] s_ethernetModes = { EthernetUdp, EthernetTcpConnect, EthernetTcpListen };
        private static readonly string[] s_hdlcModes = { HdlcTcpClient, HdlcTcpServer };

        private static readonly OptionDescription[] s_options =
        {
            new OptionDescription
            {
                Id = SystemId,
                Label = "Our system number",
                Description = "The COSMOS system number this program uses on the network, for example 19999. The machines must know it (DEF-REMOTE or a route to it).",
                Kind = OptionKind.Number,
                Minimum = 1,
                Maximum = 65535,
            },
            new OptionDescription
            {
                Id = LinkId,
                Label = "Link",
                Description = "How the nearest machine is reached.",
                Kind = OptionKind.Choice,
                Choices = new[] { LinkHdlc, LinkEthernet },
                ChoiceLabels = new[] { "HDLC", "Ethernet" },
                Default = LinkHdlc,
            },
            new OptionDescription
            {
                Id = EthernetModeId,
                Label = "Ethernet over",
                Description = "UDP multicast, the way emulated ND machines share a network; or TCP to a hub or gateway, dialling it or waiting for it to dial us.",
                Kind = OptionKind.Choice,
                Choices = s_ethernetModes,
                ChoiceLabels = new[] { "UDP multicast", "TCP, connect to a hub or gateway", "TCP, wait for one peer" },
                Default = EthernetTcpConnect,
                ShownWhenId = LinkId,
                ShownWhenValues = new[] { LinkEthernet },
            },
            new OptionDescription
            {
                Id = UdpGroupId,
                Label = "Multicast group",
                Description = "The multicast address the machines share.",
                Kind = OptionKind.Text,
                Default = "239.3.9.4",
                MinLength = 7,
                MaxLength = 15,
                PrintableAsciiOnly = true,
                FormCheck = CheckIpv4,
                ShownWhenId = EthernetModeId,
                ShownWhenValues = new[] { EthernetUdp },
            },
            Port(UdpPortId, "UDP port", "The UDP port of the multicast network.", 3094, EthernetModeId, new[] { EthernetUdp }),
            Host(EthernetHostId, "Hub host", "The hub or gateway to connect to.", EthernetModeId, new[] { EthernetTcpConnect }),
            Port(EthernetPortId, "Hub port", "The hub's TCP port when connecting, or the port to wait on.", 5010, EthernetModeId, new[] { EthernetTcpConnect, EthernetTcpListen }),
            new OptionDescription
            {
                Id = PeerSystemId,
                Label = "Nearest machine's system number",
                Description = "The system number of the machine this link talks to, for example 100. Ethernet frames are addressed by it; HDLC learns it from the link itself.",
                Kind = OptionKind.Number,
                Minimum = 1,
                Maximum = 65535,
                ShownWhenId = LinkId,
                ShownWhenValues = new[] { LinkEthernet },
            },
            new OptionDescription
            {
                Id = HdlcModeId,
                Label = "HDLC over",
                Description = "TCP to an HDLC line: connect to it, or wait for it to connect to us. A machine's line is a byte stream of HDLC frames.",
                Kind = OptionKind.Choice,
                Choices = s_hdlcModes,
                ChoiceLabels = new[] { "TCP, connect", "TCP, wait for the line" },
                Default = HdlcTcpClient,
                ShownWhenId = LinkId,
                ShownWhenValues = new[] { LinkHdlc },
            },
            Host(HdlcHostId, "Line host", "The computer with the HDLC line.", HdlcModeId, new[] { HdlcTcpClient }),
            Port(HdlcPortId, "Line port", "The TCP port of the HDLC line when connecting, or the port to wait on (only on this computer).", 10364, HdlcModeId, new[] { HdlcTcpClient, HdlcTcpServer }),
        };

        /// <summary>
        /// Gets the settings in the order a window shows them.
        /// </summary>
        public static IReadOnlyList<OptionDescription> Options => s_options;

        /// <summary>
        /// Checks the values and turns them into a link description.
        /// </summary>
        /// <param name="values">
        /// The values by option id, in text form.
        /// </param>
        /// <returns>
        /// The link.
        /// </returns>
        /// <exception cref="FileSourceException">
        /// Thrown with <see cref="FileSourceError.InvalidValue"/> when a value is missing or refused.
        /// </exception>
        public static CosmosLinkConfig Resolve(IReadOnlyDictionary<string, string> values)
        {
            Dictionary<string, string> v = ConnectionSettings.Resolve(s_options, values);
            ushort system = ushort.Parse(v[SystemId], CultureInfo.InvariantCulture);
            if (v[LinkId] == LinkHdlc)
            {
                bool listen = v[HdlcModeId] == HdlcTcpServer;
                return new CosmosLinkConfig(
                    system,
                    listen ? CosmosLinkKind.HdlcTcpServer : CosmosLinkKind.HdlcTcpClient,
                    listen ? string.Empty : v[HdlcHostId],
                    int.Parse(v[HdlcPortId], CultureInfo.InvariantCulture),
                    0);
            }

            ushort peer = ushort.Parse(v[PeerSystemId], CultureInfo.InvariantCulture);
            string mode = v[EthernetModeId];
            if (mode == EthernetUdp)
            {
                return new CosmosLinkConfig(system, CosmosLinkKind.EthernetUdp, v[UdpGroupId], int.Parse(v[UdpPortId], CultureInfo.InvariantCulture), peer);
            }

            bool tcpListen = mode == EthernetTcpListen;
            return new CosmosLinkConfig(
                system,
                tcpListen ? CosmosLinkKind.EthernetTcpListen : CosmosLinkKind.EthernetTcpConnect,
                tcpListen ? string.Empty : v[EthernetHostId],
                int.Parse(v[EthernetPortId], CultureInfo.InvariantCulture),
                peer);
        }

        private static OptionDescription Port(string id, string label, string description, int defaultPort, string shownWhenId, string[] shownWhen)
        {
            return new OptionDescription
            {
                Id = id,
                Label = label,
                Description = description,
                Kind = OptionKind.Number,
                Default = defaultPort.ToString(CultureInfo.InvariantCulture),
                Minimum = 1,
                Maximum = 65535,
                ShownWhenId = shownWhenId,
                ShownWhenValues = shownWhen,
            };
        }

        private static OptionDescription Host(string id, string label, string description, string shownWhenId, string[] shownWhen)
        {
            return new OptionDescription
            {
                Id = id,
                Label = label,
                Description = description,
                Kind = OptionKind.Text,
                Default = "127.0.0.1",
                MinLength = 1,
                MaxLength = 253,
                PrintableAsciiOnly = true,
                ForbiddenCharacters = " /\\@:",
                ShownWhenId = shownWhenId,
                ShownWhenValues = shownWhen,
            };
        }

        private static string? CheckIpv4(string value)
        {
            if (!System.Net.IPAddress.TryParse(value, out System.Net.IPAddress? address)
                || address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
            {
                return "is not an IPv4 address such as 239.3.9.4";
            }

            return null;
        }
    }

    /// <summary>
    /// Which transport a COSMOS link uses.
    /// </summary>
    public enum CosmosLinkKind
    {
        /// <summary>
        /// HDLC frames over TCP, dialling out.
        /// </summary>
        HdlcTcpClient = 0,

        /// <summary>
        /// HDLC frames over TCP, waiting for the line to dial us.
        /// </summary>
        HdlcTcpServer,

        /// <summary>
        /// Ethernet over UDP multicast.
        /// </summary>
        EthernetUdp,

        /// <summary>
        /// Ethernet over TCP, dialling a hub or gateway.
        /// </summary>
        EthernetTcpConnect,

        /// <summary>
        /// Ethernet over TCP, waiting for one peer.
        /// </summary>
        EthernetTcpListen,
    }

    /// <summary>
    /// A checked COSMOS link setting (<see cref="CosmosLinkSettings.Resolve"/>).
    /// </summary>
    /// <param name="System">
    /// Our own system number.
    /// </param>
    /// <param name="Kind">
    /// The transport.
    /// </param>
    /// <param name="Host">
    /// The host to dial, or the multicast group for UDP; empty when waiting.
    /// </param>
    /// <param name="Port">
    /// The TCP or UDP port.
    /// </param>
    /// <param name="PeerSystem">
    /// The nearest machine's system number on Ethernet; zero on HDLC, where the link learns it.
    /// </param>
    public sealed record CosmosLinkConfig(ushort System, CosmosLinkKind Kind, string Host, int Port, ushort PeerSystem)
    {
        /// <summary>
        /// Gets a value indicating whether the link is HDLC.
        /// </summary>
        public bool IsHdlc => Kind == CosmosLinkKind.HdlcTcpClient || Kind == CosmosLinkKind.HdlcTcpServer;
    }
}
