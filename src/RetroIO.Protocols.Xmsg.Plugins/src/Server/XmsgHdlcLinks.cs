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
            : this(machine, direction, host, port, XmsgLinkSecurity.Plain, null)
        {
        }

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
        /// <param name="security">
        /// How the line is carried.
        /// </param>
        /// <param name="pin">
        /// For a TLS dial-out line, the SHA-256 thumbprint the far end's certificate must have; null to trust the
        /// operating system's check.
        /// </param>
        public XmsgHdlcLink(ushort machine, XmsgHdlcLinkDirection direction, string host, int port, XmsgLinkSecurity security, string? pin)
        {
            Machine = machine;
            Direction = direction;
            Host = host;
            Port = port;
            Security = security;
            Pin = pin;
        }

        /// <summary>
        /// Gets how the line is carried: plain TCP or TLS.
        /// </summary>
        public XmsgLinkSecurity Security { get; }

        /// <summary>
        /// Gets, for a TLS dial-out line, the SHA-256 thumbprint the far end's certificate must have (64 hex digits,
        /// upper case); null to trust the operating system's check of the certificate.
        /// </summary>
        public string? Pin { get; }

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
    /// each <c>in MACHINE [plain|tls]</c> (the machine dials in to us) or <c>out MACHINE HOST:PORT [plain|tls|tls:PIN]</c>
    /// (we dial out to it), such as <c>in 100, in 101, out 102 10.0.0.5:10362 tls</c>.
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
    /// A dial-in entry switches the HDLC listener on (port <c>HdlcPort</c> on <c>HdlcBindAddress</c>, 127.0.0.1 by
    /// default) and names a machine that may call it. Once any dial-in entry is given, ONLY the listed machines may call; a caller whose
    /// LAPB names another machine is closed. With no dial-in entry the listener, when switched on by the older
    /// <c>HdlcTcpMode = tcp_server</c>, still takes any machine.
    /// </para>
    /// <para><b>Link security</b></para>
    /// <para>
    /// The last word of an entry says how the line is carried. <c>plain</c> (raw HDLC bytes over TCP, what nd100x's
    /// <c>--hdlc</c> line speaks) is the default. <c>tls</c> carries the same bytes inside TLS (Ronny, 2026-12-09: "do
    /// tls now and add an option for ssh later"). On a dial-out line the far end's certificate is checked by the
    /// operating system (trusted issuer, the host's name, in date); <c>tls:PIN</c>, with PIN the certificate's SHA-256
    /// thumbprint in 64 hex digits, accepts exactly that certificate instead, for a self-signed one. On the listener
    /// the dial-in entries must all say the same, because one port speaks one way: all <c>plain</c> or all
    /// <c>tls</c>. <c>ssh</c> and <c>telnet</c> are refused when the setting is read, by name, because nothing carries
    /// an HDLC line over them: SSH is a named plan item (RetroServer PLAN-XMSG-X25.md, Phase F), telnet is not planned.
    /// A word that does nothing must not be accepted.
    /// </para>
    /// <para>
    /// OUR OWN RULES, NOT MEASURED: a machine may appear once in the list; machine 0 is refused.
    /// </para>
    /// </remarks>
    public static class XmsgHdlcLinks
    {
        /// <summary>
        /// The link security word for raw HDLC bytes over plain TCP.
        /// </summary>
        public const string SecurityPlain = "plain";

        /// <summary>
        /// The link security word for HDLC bytes inside TLS.
        /// </summary>
        public const string SecurityTls = "tls";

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
                if (words.Length > 3)
                {
                    error = $"'{item}': a dial-in line is 'in MACHINE', optionally followed by the link security; the machine dials our HDLC port (HdlcPort).";
                    return null;
                }

                XmsgLinkSecurity inSecurity = XmsgLinkSecurity.Plain;
                string? inPin = null;
                if (words.Length == 3 && !ReadSecurity(item, words[2], false, out inSecurity, out inPin, out error))
                {
                    return null;
                }

                return new XmsgHdlcLink(machine, XmsgHdlcLinkDirection.DialIn, string.Empty, 0, inSecurity, inPin);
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

            XmsgLinkSecurity security = XmsgLinkSecurity.Plain;
            string? pin = null;
            if (words.Length == 4 && !ReadSecurity(item, words[3], true, out security, out pin, out error))
            {
                return null;
            }

            return new XmsgHdlcLink(machine, XmsgHdlcLinkDirection.DialOut, host, port, security, pin);
        }

        /// <summary>
        /// Reads the link security word of an entry.
        /// </summary>
        /// <param name="item">
        /// The entry as written, for the error text.
        /// </param>
        /// <param name="word">
        /// The word: <c>plain</c>, <c>tls</c>, or on a dial-out line <c>tls:PIN</c>.
        /// </param>
        /// <param name="dialOut">
        /// True for a dial-out line, the only kind a pin belongs to.
        /// </param>
        /// <param name="security">
        /// The security read.
        /// </param>
        /// <param name="pin">
        /// The pinned thumbprint in upper case, or null.
        /// </param>
        /// <param name="error">
        /// What is wrong when the word is refused; else null.
        /// </param>
        /// <returns>
        /// True when the word is good.
        /// </returns>
        private static bool ReadSecurity(string item, string word, bool dialOut, out XmsgLinkSecurity security, out string? pin, out string? error)
        {
            security = XmsgLinkSecurity.Plain;
            pin = null;
            error = null;
            if (string.Equals(word, SecurityPlain, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (string.Equals(word, SecurityTls, StringComparison.OrdinalIgnoreCase))
            {
                security = XmsgLinkSecurity.Tls;
                return true;
            }

            if (word.StartsWith(SecurityTls + ":", StringComparison.OrdinalIgnoreCase))
            {
                if (!dialOut)
                {
                    error = $"'{item}': a pin belongs on a dial-out line; a dial-in line is 'in MACHINE tls' and shows the node's own certificate.";
                    return false;
                }

                string given = word.Substring(SecurityTls.Length + 1);
                if (given.Length != 64 || !IsHex(given))
                {
                    error = $"'{item}': the pin '{given}' is not a SHA-256 thumbprint of 64 hex digits.";
                    return false;
                }

                security = XmsgLinkSecurity.Tls;
                pin = given.ToUpperInvariant();
                return true;
            }

            if (string.Equals(word, "ssh", StringComparison.OrdinalIgnoreCase))
            {
                error = $"'{item}': SSH as the carrier of an HDLC line is not built; it is a plan item (RetroServer PLAN-XMSG-X25.md, Phase F, "
                    + "\"SSH carrier for host links\"). Use '{SecurityTls}' or '{SecurityPlain}'.";
                return false;
            }

            error = $"'{item}': the link security '{word}' is not built; '{SecurityPlain}' (HDLC over plain TCP) and '{SecurityTls}' "
                + "(HDLC inside TLS, 'tls:PIN' to pin a certificate) are.";
            return false;
        }

        /// <summary>
        /// Tells whether every character is a hex digit.
        /// </summary>
        /// <param name="text">
        /// The text.
        /// </param>
        /// <returns>
        /// True when it is all hex digits.
        /// </returns>
        private static bool IsHex(string text)
        {
            for (int i = 0; i < text.Length; i++)
            {
                if (!Uri.IsHexDigit(text[i]))
                {
                    return false;
                }
            }

            return true;
        }
    }
}
