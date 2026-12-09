//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//
using System;
using System.Collections.Generic;
using System.Globalization;

namespace RetroIO.Protocols.Xmsg.Plugins.Server
{
    /// <summary>
    /// Which end of an HDLC line over TCP opens the connection.
    /// </summary>
    public enum XmsgHdlcLinkDirection
    {
        /// <summary>
        /// The machine dials in to the node's HDLC listener.
        /// </summary>
        DialIn,

        /// <summary>
        /// The node dials out to the machine's host and port.
        /// </summary>
        DialOut,
    }

    /// <summary>
    /// One HDLC line over TCP in the node's list of lines (<see cref="XmsgHdlcLinks"/>).
    /// </summary>
    public sealed class XmsgHdlcLink
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="XmsgHdlcLink"/> class.
        /// </summary>
        /// <param name="machine">
        /// The system number of the machine on the line.
        /// </param>
        /// <param name="direction">
        /// Which end opens the connection.
        /// </param>
        /// <param name="host">
        /// The computer dialled, for a dial-out line; empty for a dial-in line.
        /// </param>
        /// <param name="port">
        /// The TCP port dialled, for a dial-out line; 0 for a dial-in line.
        /// </param>
        public XmsgHdlcLink(ushort machine, XmsgHdlcLinkDirection direction, string host, int port)
        {
            Machine = machine;
            Direction = direction;
            Host = host;
            Port = port;
        }

        /// <summary>
        /// Gets the system number of the machine on the line. A line whose LAPB names another machine is closed.
        /// </summary>
        public ushort Machine { get; }

        /// <summary>
        /// Gets which end opens the connection.
        /// </summary>
        public XmsgHdlcLinkDirection Direction { get; }

        /// <summary>
        /// Gets the computer dialled, for a dial-out line; empty for a dial-in line.
        /// </summary>
        public string Host { get; }

        /// <summary>
        /// Gets the TCP port dialled, for a dial-out line; 0 for a dial-in line.
        /// </summary>
        public int Port { get; }
    }

    /// <summary>
    /// The node's list of HDLC lines over TCP, read from the setting <c>HdlcLinks</c>: entries separated by commas,
    /// each <c>in MACHINE</c> (the machine dials in to us) or <c>out MACHINE HOST:PORT [plain]</c> (we dial out to
    /// it), such as <c>in 100, in 101, out 102 10.0.0.5:10362</c>.
    /// </summary>
    /// <remarks>
    /// <para><b>Why a list</b></para>
    /// <para>
    /// The older settings give ONE HDLC line over TCP that either dials or waits (<c>HdlcTcpMode</c>), so a relay -
    /// wait for one machine, dial another - could not be set up (Ronny, 2026-12-09). The list holds any number of
    /// lines of both kinds at once. All of them meet the one node, as the listener's lines always did.
    /// </para>
    /// <para><b>Dial-in lines</b></para>
    /// <para>
    /// A dial-in entry switches the HDLC listener on (port <c>HdlcPort</c>, on 127.0.0.1 only, as before) and names a
    /// machine that may call it. Once any dial-in entry is given, ONLY the listed machines may call; a caller whose
    /// LAPB names another machine is closed. With no dial-in entry the listener, when switched on by the older
    /// <c>HdlcTcpMode = tcp_server</c>, still takes any machine.
    /// </para>
    /// <para><b>Link security</b></para>
    /// <para>
    /// The last word of a dial-out entry says how the line is secured. Only <c>plain</c> (raw HDLC bytes over TCP,
    /// what nd100x's <c>--hdlc</c> line speaks) is built, and it is the default. <c>tls</c>, <c>ssh</c> and
    /// <c>telnet</c> are refused when the setting is read, by name, because nothing carries an HDLC line over them yet:
    /// TLS on the HDLC listener is planned (RetroServer PLAN-XMSG-X25.md, Phase F); TLS on a dial-out line, SSH and
    /// telnet for a line are not planned anywhere. A word that does nothing must not be accepted.
    /// </para>
    /// <para>
    /// OUR OWN RULES, NOT MEASURED: a machine may appear once in the list; machine 0 is refused.
    /// </para>
    /// </remarks>
    public static class XmsgHdlcLinks
    {
        /// <summary>
        /// The one link security that is built: raw HDLC bytes over plain TCP.
        /// </summary>
        public const string SecurityPlain = "plain";

        /// <summary>
        /// Reads the setting.
        /// </summary>
        /// <param name="text">
        /// The setting; null or blank means no lines.
        /// </param>
        /// <param name="links">
        /// The lines in the order given; empty when the text is refused.
        /// </param>
        /// <param name="error">
        /// What is wrong, in plain words, when the text is refused; else null.
        /// </param>
        /// <returns>
        /// True when the text is good.
        /// </returns>
        public static bool TryParse(string? text, out List<XmsgHdlcLink> links, out string? error)
        {
            links = new List<XmsgHdlcLink>();
            error = null;
            if (string.IsNullOrWhiteSpace(text))
            {
                return true;
            }

            List<XmsgHdlcLink> read = new List<XmsgHdlcLink>();
            string[] items = text.Split(',');
            for (int i = 0; i < items.Length; i++)
            {
                string item = items[i].Trim();
                if (item.Length == 0)
                {
                    continue;
                }

                string[] words = item.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                XmsgHdlcLink? link = ReadEntry(item, words, out error);
                if (link == null)
                {
                    return false;
                }

                for (int j = 0; j < read.Count; j++)
                {
                    if (read[j].Machine == link.Machine)
                    {
                        error = $"Machine {link.Machine} is given twice; a machine has one line in the list.";
                        return false;
                    }
                }

                read.Add(link);
            }

            links = read;
            return true;
        }

        /// <summary>
        /// Reads one entry.
        /// </summary>
        /// <param name="item">
        /// The entry as written, for the error text.
        /// </param>
        /// <param name="words">
        /// The entry's words.
        /// </param>
        /// <param name="error">
        /// What is wrong when the entry is refused; else null.
        /// </param>
        /// <returns>
        /// The line, or null when the entry is refused.
        /// </returns>
        private static XmsgHdlcLink? ReadEntry(string item, string[] words, out string? error)
        {
            error = null;
            if (words.Length < 2)
            {
                error = $"'{item}' is not 'in MACHINE' or 'out MACHINE HOST:PORT'.";
                return null;
            }

            if (!ushort.TryParse(words[1], NumberStyles.None, CultureInfo.InvariantCulture, out ushort machine) || machine == 0)
            {
                error = $"'{item}': '{words[1]}' is not a system number 1 to 65535.";
                return null;
            }

            if (string.Equals(words[0], "in", StringComparison.OrdinalIgnoreCase))
            {
                if (words.Length != 2)
                {
                    error = $"'{item}': a dial-in line is only 'in MACHINE'; the machine dials our HDLC port (HdlcPort).";
                    return null;
                }

                return new XmsgHdlcLink(machine, XmsgHdlcLinkDirection.DialIn, string.Empty, 0);
            }

            if (!string.Equals(words[0], "out", StringComparison.OrdinalIgnoreCase))
            {
                error = $"'{item}': '{words[0]}' is not 'in' (the machine dials us) or 'out' (we dial it).";
                return null;
            }

            if (words.Length < 3 || words.Length > 4)
            {
                error = $"'{item}': a dial-out line is 'out MACHINE HOST:PORT', optionally followed by the link security.";
                return null;
            }

            string address = words[2];
            int colon = address.LastIndexOf(':');
            if (colon <= 0
                || !int.TryParse(address.AsSpan(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out int port)
                || port < 1 || port > 65535)
            {
                error = $"'{item}': '{address}' is not HOST:PORT with a port 1 to 65535.";
                return null;
            }

            string host = address.Substring(0, colon);
            if (host.Length > 2 && host[0] == '[' && host[host.Length - 1] == ']')
            {
                // An IPv6 address is written in brackets, so its own colons are not read as the port's.
                host = host.Substring(1, host.Length - 2);
            }

            if (words.Length == 4 && !string.Equals(words[3], SecurityPlain, StringComparison.OrdinalIgnoreCase))
            {
                error = $"'{item}': the link security '{words[3]}' is not built; only '{SecurityPlain}' (HDLC over plain TCP) is. "
                    + "TLS on HDLC lines is planned (RetroServer PLAN-XMSG-X25.md, Phase F); SSH and telnet for a line are not.";
                return null;
            }

            return new XmsgHdlcLink(machine, XmsgHdlcLinkDirection.DialOut, host, port);
        }
    }
}
