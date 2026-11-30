//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.Globalization;
using RetroIO.Network.Pcap;
using RetroIO.Protocols.Xmsg.Live;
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
    ///    byte stream an emulated ND machine's HDLC line offers;
    ///  - HDLC on a serial port of this computer (<c>SerialBridgeTransport</c>), the same byte
    ///    stream on a cable: only the port and the speed are chosen, always 8N1, no flow control.
    ///  - Ethernet straight on a network adapter of this computer through Npcap
    ///    (<c>AdapterEthernetBackend</c>, the <c>pcap:</c> spec); without Npcap, opening the link
    ///    fails with a message that says where to get it.
    /// <para>
    /// The adapter and the serial port are each a choice of what is present on this computer when
    /// <see cref="Options"/> is read, or a text field when nothing can be listed.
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
        /// Ethernet straight on a network adapter of this computer, through Npcap.
        /// </summary>
        public const string EthernetAdapter = "adapter";

        /// <summary>
        /// The id of the network adapter.
        /// </summary>
        public const string AdapterId = "ethernet_adapter";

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
        /// HDLC on a serial port of this computer.
        /// </summary>
        public const string HdlcSerial = "serial";

        /// <summary>
        /// The id of the serial port name.
        /// </summary>
        public const string SerialPortId = "serial_port";

        /// <summary>
        /// The id of the serial speed.
        /// </summary>
        public const string SerialSpeedId = "serial_speed";

        /// <summary>
        /// The id of the HDLC TCP host to dial.
        /// </summary>
        public const string HdlcHostId = "hdlc_host";

        /// <summary>
        /// The id of the HDLC TCP port.
        /// </summary>
        public const string HdlcPortId = "hdlc_port";

        private static readonly string[] s_ethernetModes = { EthernetUdp, EthernetTcpConnect, EthernetTcpListen, EthernetAdapter };
        private static readonly string[] s_hdlcModes = { HdlcTcpClient, HdlcTcpServer, HdlcSerial };

        // Everything but the serial port, which is made fresh each time (see Build).
        private static readonly OptionDescription[] s_fixed =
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
                Description = "UDP multicast, the way emulated ND machines share a network; TCP to a hub or gateway, dialling it or waiting for it to dial us; or straight on a network adapter of this computer, which needs Npcap (https://npcap.com).",
                Kind = OptionKind.Choice,
                Choices = s_ethernetModes,
                ChoiceLabels = new[] { "UDP multicast", "TCP, connect to a hub or gateway", "TCP, wait for one peer", "A network adapter (Npcap)" },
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
                Description = "TCP to an HDLC line: connect to it, or wait for it to connect to us; or a serial port of this computer, cabled to the machine's HDLC line. Either way the line carries a byte stream of HDLC frames.",
                Kind = OptionKind.Choice,
                Choices = s_hdlcModes,
                ChoiceLabels = new[] { "TCP, connect", "TCP, wait for the line", "Serial port" },
                Default = HdlcTcpClient,
                ShownWhenId = LinkId,
                ShownWhenValues = new[] { LinkHdlc },
            },
            Host(HdlcHostId, "Line host", "The computer with the HDLC line.", HdlcModeId, new[] { HdlcTcpClient }),
            Port(HdlcPortId, "Line port", "The TCP port of the HDLC line when connecting, or the port to wait on (only on this computer).", 10364, HdlcModeId, new[] { HdlcTcpClient, HdlcTcpServer }),
            new OptionDescription
            {
                Id = SerialSpeedId,
                Label = "Speed",
                Description = "The serial speed in bits per second; the machine's line must be set to the same. Always 8 data bits, no parity, 1 stop bit, no flow control. 115200 is the usual speed of a USB serial adapter.",
                Kind = OptionKind.Choice,
                Choices = SpeedTexts(),
                ChoiceLabels = SpeedTexts(),
                Default = SerialBridgeTransport.DefaultSpeed.ToString(CultureInfo.InvariantCulture),
                ShownWhenId = HdlcModeId,
                ShownWhenValues = new[] { HdlcSerial },
            },
        };

        // Where the serial port goes among the fixed options: just before the speed.
        private static readonly int s_serialPortAt = IndexOf(SerialSpeedId);

        // Where the adapter goes: just before the nearest machine's system number.
        private static readonly int s_adapterAt = IndexOf(PeerSystemId);

        /// <summary>
        /// Gets the settings in the order a window shows them.
        /// </summary>
        /// <remarks>
        /// Made fresh on each call, because the serial port and the network adapter are choices of
        /// what is present on this computer at that moment. When nothing can be listed, the field
        /// is text.
        /// </remarks>
        public static IReadOnlyList<OptionDescription> Options => Build(SerialBridgeTransport.ListPorts(), AdapterEthernetBackend.ListAdapters());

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
            // The port is checked as a name, not against the ports present now: a port chosen
            // earlier may be unplugged, and opening the link then says so plainly.
            Dictionary<string, string> v = ConnectionSettings.Resolve(Build(Array.Empty<string>(), Array.Empty<PcapAdapter>()), values);
            ushort system = ushort.Parse(v[SystemId], CultureInfo.InvariantCulture);
            if (v[LinkId] == LinkHdlc)
            {
                if (v[HdlcModeId] == HdlcSerial)
                {
                    return new CosmosLinkConfig(
                        system,
                        CosmosLinkKind.HdlcSerial,
                        v[SerialPortId],
                        int.Parse(v[SerialSpeedId], CultureInfo.InvariantCulture),
                        0);
                }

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

            if (mode == EthernetAdapter)
            {
                return new CosmosLinkConfig(system, CosmosLinkKind.EthernetAdapter, v[AdapterId], 0, peer);
            }

            bool tcpListen = mode == EthernetTcpListen;
            return new CosmosLinkConfig(
                system,
                tcpListen ? CosmosLinkKind.EthernetTcpListen : CosmosLinkKind.EthernetTcpConnect,
                tcpListen ? string.Empty : v[EthernetHostId],
                int.Parse(v[EthernetPortId], CultureInfo.InvariantCulture),
                peer);
        }

        private static OptionDescription[] Build(string[] ports, PcapAdapter[] adapters)
        {
            OptionDescription port;
            if (ports.Length > 0)
            {
                port = new OptionDescription
                {
                    Id = SerialPortId,
                    Label = "Serial port",
                    Description = "The serial port of this computer that is cabled to the machine's HDLC line. These are the ports present now; a port another program has open cannot be used.",
                    Kind = OptionKind.Choice,
                    Choices = ports,
                    ChoiceLabels = ports,
                    Default = ports[0],
                    ShownWhenId = HdlcModeId,
                    ShownWhenValues = new[] { HdlcSerial },
                };
            }
            else
            {
                port = new OptionDescription
                {
                    Id = SerialPortId,
                    Label = "Serial port",
                    Description = "The name of the serial port cabled to the machine's HDLC line, such as COM3 on Windows or /dev/ttyUSB0 on Linux. A port another program has open cannot be used.",
                    Kind = OptionKind.Text,
                    MinLength = 1,
                    MaxLength = 64,
                    PrintableAsciiOnly = true,
                    ForbiddenCharacters = " ",
                    ShownWhenId = HdlcModeId,
                    ShownWhenValues = new[] { HdlcSerial },
                };
            }

            OptionDescription adapter = AdapterOption(adapters);

            // The adapter comes before the serial port in the list (s_adapterAt < s_serialPortAt).
            OptionDescription[] all = new OptionDescription[s_fixed.Length + 2];
            int to = 0;
            for (int i = 0; i < s_fixed.Length; i++)
            {
                if (i == s_adapterAt)
                {
                    all[to++] = adapter;
                }

                if (i == s_serialPortAt)
                {
                    all[to++] = port;
                }

                all[to++] = s_fixed[i];
            }

            return all;
        }

        private static OptionDescription AdapterOption(PcapAdapter[] adapters)
        {
            string[] shown = { EthernetAdapter };
            if (adapters.Length == 0)
            {
                return new OptionDescription
                {
                    Id = AdapterId,
                    Label = "Network adapter",
                    Description = "The network adapter the machine's Ethernet is on, by its name as Windows shows it (such as Ethernet 2) or its description. No adapter could be listed: Npcap (https://npcap.com) may not be installed, and the link cannot open without it.",
                    Kind = OptionKind.Text,
                    MinLength = 1,
                    MaxLength = 200,
                    PrintableAsciiOnly = true,
                    ShownWhenId = EthernetModeId,
                    ShownWhenValues = shown,
                };
            }

            string[] names = new string[adapters.Length];
            string[] labels = new string[adapters.Length];
            for (int i = 0; i < adapters.Length; i++)
            {
                PcapAdapter a = adapters[i];
                names[i] = a.PcapName;
                string what = a.Description.Length == 0 ? a.PcapName : a.Description;
                labels[i] = a.ConnectionName != null ? a.ConnectionName + ": " + what : what;
            }

            return new OptionDescription
            {
                Id = AdapterId,
                Label = "Network adapter",
                Description = "The network adapter of this computer the machine's Ethernet is on, as Npcap lists them. Raw Ethernet frames are sent and received on it.",
                Kind = OptionKind.Choice,
                Choices = names,
                ChoiceLabels = labels,
                Default = names[0],
                ShownWhenId = EthernetModeId,
                ShownWhenValues = shown,
            };
        }

        private static int IndexOf(string id)
        {
            for (int i = 0; i < s_fixed.Length; i++)
            {
                if (s_fixed[i].Id == id)
                {
                    return i;
                }
            }

            throw new InvalidOperationException("No option " + id + ".");
        }

        private static string[] SpeedTexts()
        {
            int[] speeds = SerialBridgeTransport.Speeds;
            string[] texts = new string[speeds.Length];
            for (int i = 0; i < speeds.Length; i++)
            {
                texts[i] = speeds[i].ToString(CultureInfo.InvariantCulture);
            }

            return texts;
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

        /// <summary>
        /// HDLC frames on a serial port; the host is the port name and the port is the speed.
        /// </summary>
        HdlcSerial,

        /// <summary>
        /// Ethernet straight on a network adapter through Npcap; the host is the adapter.
        /// </summary>
        EthernetAdapter,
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
    /// The host to dial, the multicast group for UDP, or the port name for serial; empty when waiting.
    /// </param>
    /// <param name="Port">
    /// The TCP or UDP port, or the speed in bits per second for serial.
    /// </param>
    /// <param name="PeerSystem">
    /// The nearest machine's system number on Ethernet; zero on HDLC, where the link learns it.
    /// </param>
    public sealed record CosmosLinkConfig(ushort System, CosmosLinkKind Kind, string Host, int Port, ushort PeerSystem)
    {
        /// <summary>
        /// Gets a value indicating whether the link is HDLC.
        /// </summary>
        public bool IsHdlc => Kind == CosmosLinkKind.HdlcTcpClient || Kind == CosmosLinkKind.HdlcTcpServer || Kind == CosmosLinkKind.HdlcSerial;
    }
}
