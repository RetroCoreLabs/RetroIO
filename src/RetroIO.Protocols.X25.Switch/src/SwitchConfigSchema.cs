//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;

namespace RetroIO.Protocols.X25.Switch
{
    /// <summary>
    /// What kind of value a key in the switch configuration file holds, so an editor can show the right field.
    /// </summary>
    public enum SwitchConfigValueKind
    {
        /// <summary>
        /// Free text.
        /// </summary>
        Text,

        /// <summary>
        /// A whole number.
        /// </summary>
        Number,

        /// <summary>
        /// yes or no.
        /// </summary>
        YesNo,

        /// <summary>
        /// One of a fixed list of words (see <see cref="SwitchConfigKey.Choices"/>).
        /// </summary>
        Choice,

        /// <summary>
        /// A port, by its name or number.
        /// </summary>
        PortRef,

        /// <summary>
        /// A comma-separated list.
        /// </summary>
        List,
    }

    /// <summary>
    /// One key of the switch configuration file: what it is called, what it means, and what it may hold.
    /// </summary>
    public sealed class SwitchConfigKey
    {
        /// <summary>
        /// Initialises the key.
        /// </summary>
        /// <param name="key">
        /// The key as written in the file.
        /// </param>
        /// <param name="title">
        /// A short label for an editor.
        /// </param>
        /// <param name="description">
        /// What the key does, in plain words.
        /// </param>
        /// <param name="kind">
        /// What kind of value it holds.
        /// </param>
        /// <param name="defaultValue">
        /// The value the switch uses when the key is not in the file, or empty when there is none.
        /// </param>
        /// <param name="choices">
        /// The allowed words for a <see cref="SwitchConfigValueKind.Choice"/>, otherwise null.
        /// </param>
        /// <param name="secret">
        /// True for a password: an editor never shows the stored value.
        /// </param>
        public SwitchConfigKey(string key, string title, string description, SwitchConfigValueKind kind,
            string defaultValue = "", string[]? choices = null, bool secret = false)
        {
            Key = key ?? throw new ArgumentNullException(nameof(key));
            Title = title ?? throw new ArgumentNullException(nameof(title));
            Description = description ?? throw new ArgumentNullException(nameof(description));
            Kind = kind;
            DefaultValue = defaultValue ?? string.Empty;
            Choices = choices ?? Array.Empty<string>();
            Secret = secret;
        }

        /// <summary>
        /// Gets the key as written in the file.
        /// </summary>
        public string Key { get; }

        /// <summary>
        /// Gets a short label for an editor.
        /// </summary>
        public string Title { get; }

        /// <summary>
        /// Gets what the key does, in plain words.
        /// </summary>
        public string Description { get; }

        /// <summary>
        /// Gets what kind of value the key holds.
        /// </summary>
        public SwitchConfigValueKind Kind { get; }

        /// <summary>
        /// Gets the value the switch uses when the key is not in the file, or empty when there is none.
        /// </summary>
        public string DefaultValue { get; }

        /// <summary>
        /// Gets the allowed words for a choice; empty for every other kind.
        /// </summary>
        public string[] Choices { get; }

        /// <summary>
        /// Gets whether the key holds a password that is never shown.
        /// </summary>
        public bool Secret { get; }
    }

    /// <summary>
    /// One kind of section in the switch configuration file, such as <c>[switch]</c> or <c>[port.N]</c>.
    /// </summary>
    public sealed class SwitchConfigSectionKind
    {
        /// <summary>
        /// Initialises the section kind.
        /// </summary>
        /// <param name="kind">
        /// The section name, or for a numbered section the part before the dot (<c>port</c> for <c>[port.3]</c>).
        /// </param>
        /// <param name="title">
        /// A short label for an editor.
        /// </param>
        /// <param name="description">
        /// What the section is for, in plain words.
        /// </param>
        /// <param name="maxCount">
        /// How many numbered sections the switch reads (numbers 0 to one less than this); 1 for a single section.
        /// </param>
        /// <param name="keys">
        /// The keys the switch reads in this section.
        /// </param>
        public SwitchConfigSectionKind(string kind, string title, string description, int maxCount, SwitchConfigKey[] keys)
        {
            Kind = kind ?? throw new ArgumentNullException(nameof(kind));
            Title = title ?? throw new ArgumentNullException(nameof(title));
            Description = description ?? throw new ArgumentNullException(nameof(description));
            MaxCount = maxCount;
            Keys = keys ?? throw new ArgumentNullException(nameof(keys));
        }

        /// <summary>
        /// Gets the section name, or for a numbered section the part before the dot.
        /// </summary>
        public string Kind { get; }

        /// <summary>
        /// Gets a short label for an editor.
        /// </summary>
        public string Title { get; }

        /// <summary>
        /// Gets what the section is for, in plain words.
        /// </summary>
        public string Description { get; }

        /// <summary>
        /// Gets how many numbered sections the switch reads; 1 means a single section with no number.
        /// </summary>
        public int MaxCount { get; }

        /// <summary>
        /// Gets whether the section is numbered (<c>[port.0]</c>, <c>[port.1]</c> ...).
        /// </summary>
        public bool Numbered => MaxCount > 1;

        /// <summary>
        /// Gets the keys the switch reads in this section.
        /// </summary>
        public SwitchConfigKey[] Keys { get; }

        /// <summary>
        /// Finds a key by name.
        /// </summary>
        /// <param name="key">
        /// The key as written in the file.
        /// </param>
        /// <returns>
        /// The key, or null when the switch does not read it in this section.
        /// </returns>
        public SwitchConfigKey? Find(string key)
        {
            for (int i = 0; i < Keys.Length; i++)
            {
                if (Keys[i].Key == key)
                {
                    return Keys[i];
                }
            }

            return null;
        }
    }

    /// <summary>
    /// Every section and key the switch reads from its configuration file, with plain-words descriptions, so an
    /// editor (RetroAdmin) can be built from this list instead of knowing the file itself.
    /// </summary>
    /// <remarks>
    /// <see cref="SwitchConfigLoader"/> is the authority on what each key does; this list describes it. The
    /// test <c>SwitchConfigSchemaTests</c> fails when the loader reads a key that is not listed here, so a new
    /// key cannot be added to the loader without its description.
    /// </remarks>
    public static class SwitchConfigSchema
    {
        private static readonly string[] s_yesNo = { "yes", "no" };

        /// <summary>
        /// Gets every section kind, in the order an editor shows them.
        /// </summary>
        public static IReadOnlyList<SwitchConfigSectionKind> Sections { get; } = Build();

        /// <summary>
        /// Finds the kind of a section from its name in the file.
        /// </summary>
        /// <param name="sectionName">
        /// The name between the brackets, such as <c>switch</c> or <c>port.3</c>.
        /// </param>
        /// <param name="number">
        /// The section's number for a numbered section, otherwise -1.
        /// </param>
        /// <returns>
        /// The section kind, or null when the switch does not read such a section (or its number is out of range).
        /// </returns>
        public static SwitchConfigSectionKind? FindSection(string sectionName, out int number)
        {
            number = -1;
            if (sectionName == null)
            {
                return null;
            }

            int dot = sectionName.IndexOf('.');
            string kind = dot < 0 ? sectionName : sectionName.Substring(0, dot);
            for (int i = 0; i < Sections.Count; i++)
            {
                SwitchConfigSectionKind s = Sections[i];
                if (s.Kind != kind)
                {
                    continue;
                }

                if (!s.Numbered)
                {
                    return dot < 0 ? s : null;
                }

                if (dot < 0 || !int.TryParse(sectionName.Substring(dot + 1), System.Globalization.NumberStyles.None,
                        System.Globalization.CultureInfo.InvariantCulture, out int n) || n >= s.MaxCount)
                {
                    return null;
                }

                number = n;
                return s;
            }

            return null;
        }

        private static SwitchConfigSectionKind[] Build()
        {
            return new[]
            {
                new SwitchConfigSectionKind("switch", "Switch", "The switch itself: its name, its address and its management and monitoring ports.", 1, new[]
                {
                    new SwitchConfigKey("name", "Name", "The switch's name, shown on the console and the network map.", SwitchConfigValueKind.Text),
                    new SwitchConfigKey("dnic", "DNIC", "The four-digit network number at the start of the switch's own X.121 addresses. [network] own_dnic, when set, replaces it.", SwitchConfigValueKind.Text, "2342"),
                    new SwitchConfigKey("max_hops", "Most hops", "How many switches a call may pass through before it is cleared, so a routing loop ends.", SwitchConfigValueKind.Number, "15"),
                    new SwitchConfigKey("max_calls", "Most calls", "How many calls may be up at once; 0 means no limit.", SwitchConfigValueKind.Number, "0"),
                    new SwitchConfigKey("mgmt_port", "Console port", "The TCP port of the telnet management console.", SwitchConfigValueKind.Number, "9000"),
                    new SwitchConfigKey("mgmt_open", "Console without login", "yes lets the telnet console run commands with no login, at full rights (meant for a demonstration); no asks for a login from the [user.N] sections.", SwitchConfigValueKind.YesNo, "no", s_yesNo),
                    new SwitchConfigKey("mgmt_addr", "Management address", "The X.121 address kept for management calls over X.25 (from a PAD); empty turns that off.", SwitchConfigValueKind.Text),
                    new SwitchConfigKey("monitor_port", "Monitor port", "The TCP port of the monitoring stream that monitor programs connect to; 0 means off.", SwitchConfigValueKind.Number, "0"),
                    new SwitchConfigKey("cdr_file", "Call record file", "A file that gets one line per finished call; empty means no file.", SwitchConfigValueKind.Text),
                    new SwitchConfigKey("tariff_file", "Tariff file", "The price list the console's show x25 invoice command prices the call records with; empty means no bills. Read when the command runs.", SwitchConfigValueKind.Text),
                    new SwitchConfigKey("pvc_record_minutes", "PVC record minutes", "How often, in minutes, each permanent circuit writes a call record line; 0 turns the regular line off.", SwitchConfigValueKind.Number, "15"),
                    new SwitchConfigKey("segment_size", "Segment size", "How many data bytes make one charging segment, 1 to 4096.", SwitchConfigValueKind.Number, Model.SegmentCounter.SegmentOctets.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                    new SwitchConfigKey("location", "Location", "Where the switch is, shown on the network map.", SwitchConfigValueKind.Text),
                    new SwitchConfigKey("coordinates", "Coordinates", "The switch's map position, shown on the network map.", SwitchConfigValueKind.Text),
                    new SwitchConfigKey("contact", "Contact", "Who runs the switch.", SwitchConfigValueKind.Text),
                    new SwitchConfigKey("config_dir", "Configuration folder", "Where the console's write memory command saves files; empty means the folder this file is in.", SwitchConfigValueKind.Text),
                }),
                new SwitchConfigSectionKind("network", "Network", "Which addresses belong to this network, for the address forms on calls.", 1, new[]
                {
                    new SwitchConfigKey("own_dnic", "Own DNICs", "The network numbers that are this network's own, comma-separated; the first one becomes the switch's DNIC.", SwitchConfigValueKind.List),
                    new SwitchConfigKey("international_prefix", "International prefix", "The digit a national caller puts in front of an international address.", SwitchConfigValueKind.Text),
                }),
                new SwitchConfigSectionKind("port", "Ports", "The lines the switch has: a TCP link (XOT or HDLC over TCP), a PPP link or a serial cable.", SwitchConfigLoader.MaxPorts, new[]
                {
                    new SwitchConfigKey("name", "Name", "The port's name, used in routes; not only digits, not 'local', and different for every port.", SwitchConfigValueKind.Text),
                    new SwitchConfigKey("type", "Type", "access is a line to a computer or a PAD; trunk is a line to another switch.", SwitchConfigValueKind.Choice, "access", new[] { "access", "trunk" }),
                    new SwitchConfigKey("transport", "Transport", "How the line is carried: xot (X.25 over TCP), hdlc-tcp, hdlc-ppp or hdlc-serial (a COM port).", SwitchConfigValueKind.Choice, "xot", new[] { "xot", "hdlc-tcp", "hdlc-ppp", "hdlc-serial" }),
                    new SwitchConfigKey("mode", "Mode", "dce means the switch is the network end of the line; dte means it acts as a computer.", SwitchConfigValueKind.Choice, "dce", new[] { "dce", "dte" }),
                    new SwitchConfigKey("trunk_kind", "Trunk kind", "On a trunk only: internal is a switch in the same network; network is a gateway to another network (X.75).", SwitchConfigValueKind.Choice, "internal", new[] { "internal", "network" }),
                    new SwitchConfigKey("tcp", "TCP role", "Which end opens the TCP connection: listen waits for the other end; dial connects to it; empty follows the mode (dce listens, dte dials).", SwitchConfigValueKind.Choice, "", new[] { "", "listen", "dial" }),
                    new SwitchConfigKey("host", "Host", "The address to dial, or to listen on.", SwitchConfigValueKind.Text),
                    new SwitchConfigKey("port", "TCP port", "The TCP port to dial or listen on.", SwitchConfigValueKind.Number, "1998"),
                    new SwitchConfigKey("device", "Serial device", "The COM port or device for hdlc-serial, such as COM3 or /dev/ttyUSB0.", SwitchConfigValueKind.Text),
                    new SwitchConfigKey("baud", "Baud", "The serial line's speed.", SwitchConfigValueKind.Number, "9600"),
                    new SwitchConfigKey("databits", "Data bits", "The serial line's data bits.", SwitchConfigValueKind.Number, "8"),
                    new SwitchConfigKey("parity", "Parity", "The serial line's parity.", SwitchConfigValueKind.Text, "none"),
                    new SwitchConfigKey("stopbits", "Stop bits", "The serial line's stop bits.", SwitchConfigValueKind.Number, "1"),
                    new SwitchConfigKey("flow", "Flow control", "The serial line's flow control.", SwitchConfigValueKind.Text, "rtscts"),
                    new SwitchConfigKey("starts_link", "Starts the link", "yes: this end sends the first SABM to bring the line up; no: it waits for the other end. Required on a serial line.", SwitchConfigValueKind.YesNo, "", s_yesNo),
                    new SwitchConfigKey("escape_control", "Escape control bytes", "Serial lines only: yes escapes every byte below 0x20 as well as 0x7E and 0x7D; no escapes only those two. Required on a serial line.", SwitchConfigValueKind.YesNo, "", s_yesNo),
                    new SwitchConfigKey("lapb_t1", "LAPB T1 (ms)", "How long to wait for an answer before sending again; 0 means 3000.", SwitchConfigValueKind.Number, "0"),
                    new SwitchConfigKey("lapb_t2", "LAPB T2 (ms)", "How long an acknowledgement may be held back; 0 means every frame is acknowledged at once. Must be less than T1.", SwitchConfigValueKind.Number, "0"),
                    new SwitchConfigKey("lapb_t3", "LAPB T3 (ms)", "How long a quiet line waits before it is checked; 0 means 30000.", SwitchConfigValueKind.Number, "0"),
                    new SwitchConfigKey("lapb_n2", "LAPB N2", "How many times a frame is sent again before the line counts as failed; 0 means 10.", SwitchConfigValueKind.Number, "0"),
                    new SwitchConfigKey("lapb_k", "LAPB k", "How many frames may be unacknowledged at once, 1 to 7; 0 means 7.", SwitchConfigValueKind.Number, "0"),
                    new SwitchConfigKey("packet_size", "Packet size", "The packet size a call gets when it asks for none.", SwitchConfigValueKind.Number, "128"),
                    new SwitchConfigKey("window_size", "Window size", "The window a call gets when it asks for none.", SwitchConfigValueKind.Number, "2"),
                    new SwitchConfigKey("max_packet_size", "Most packet size", "The largest packet size a call may agree.", SwitchConfigValueKind.Number, "1024"),
                    new SwitchConfigKey("max_window_size", "Most window size", "The largest window a call may agree.", SwitchConfigValueKind.Number, "7"),
                    new SwitchConfigKey("lci_base", "First channel", "The first logical channel number for calls (1 to 4095).", SwitchConfigValueKind.Number, "1"),
                    new SwitchConfigKey("lci_count", "Channels", "How many channels calls may use; empty means up to channel 4095.", SwitchConfigValueKind.Number),
                    new SwitchConfigKey("pvc_base", "First PVC channel", "The first channel of the permanent circuits.", SwitchConfigValueKind.Number, "1"),
                    new SwitchConfigKey("pvc_count", "PVC channels", "How many permanent circuit channels; they must not overlap the call channels.", SwitchConfigValueKind.Number, "0"),
                    new SwitchConfigKey("iface_name", "Interface name", "This port's interface name, sent when an XOT permanent circuit is set up and checked against the far end's.", SwitchConfigValueKind.Text),
                    new SwitchConfigKey("xot_pvc_role", "XOT PVC role", "For an XOT port with permanent circuits: initiator opens the TCP connection and sends the setup packet; responder waits, checks it and answers.", SwitchConfigValueKind.Choice, "", new[] { "", "initiator", "responder" }),
                    new SwitchConfigKey("called_address", "Called address form", "How the called address is written on calls sent out of this port: as received, international or national.", SwitchConfigValueKind.Choice, "international", new[] { "", "as_received", "international", "national" }),
                    new SwitchConfigKey("calling_address_base", "Calling address base", "Gives every call arriving on this port a calling address: this number plus the call's channel number, replacing what the caller sent; empty keeps the caller's address. Up to 15 digits.", SwitchConfigValueKind.Text),
                    new SwitchConfigKey("addr_start", "Addresses from", "The first local X.121 address reachable on this port.", SwitchConfigValueKind.Text),
                    new SwitchConfigKey("addr_end", "Addresses to", "The last local X.121 address reachable on this port.", SwitchConfigValueKind.Text),
                    new SwitchConfigKey("nui_required", "NUI required", "yes means every call arriving on this port must name a user identity (NUI); one without, and with no default NUI, is cleared.", SwitchConfigValueKind.YesNo, "no", s_yesNo),
                    new SwitchConfigKey("charging_info", "Charging info", "Access ports only: yes gives the computer on this port the call's charge at the end of every call it pays for.", SwitchConfigValueKind.YesNo, "no", s_yesNo),
                    new SwitchConfigKey("default_nui", "Default NUI", "The account charged when a call carries no NUI; must be an [account.N] name.", SwitchConfigValueKind.Text),
                    new SwitchConfigKey("peer_name", "Neighbour name", "The name of the switch at the other end, for the network map.", SwitchConfigValueKind.Text),
                    new SwitchConfigKey("peer_monitor_host", "Neighbour monitor host", "Where the neighbour's monitoring stream is; empty means the port's host.", SwitchConfigValueKind.Text),
                    new SwitchConfigKey("peer_monitor_port", "Neighbour monitor port", "The neighbour's monitoring stream port; 0 means unknown.", SwitchConfigValueKind.Number, "0"),
                    new SwitchConfigKey("peer_mgmt_addr", "Neighbour management address", "The neighbour's management X.121 address.", SwitchConfigValueKind.Text),
                }),
                new SwitchConfigSectionKind("route", "Routes", "Where calls go: which called addresses are sent to which port.", SwitchConfigLoader.MaxRoutes, new[]
                {
                    new SwitchConfigKey("name", "Name", "A name for the route.", SwitchConfigValueKind.Text),
                    new SwitchConfigKey("note", "Note", "A note for people; the switch does not use it.", SwitchConfigValueKind.Text),
                    new SwitchConfigKey("number", "Number", "Matches one whole address exactly. Use only one of the match keys in a route.", SwitchConfigValueKind.Text),
                    new SwitchConfigKey("exact", "Exact", "The same as number: one whole address.", SwitchConfigValueKind.Text),
                    new SwitchConfigKey("prefix", "Prefix", "Matches every address that starts with these digits.", SwitchConfigValueKind.Text),
                    new SwitchConfigKey("dnic", "DNIC", "Matches every address in this four-digit network.", SwitchConfigValueKind.Text),
                    new SwitchConfigKey("dcc", "Country code", "Matches every address in this three-digit country.", SwitchConfigValueKind.Text),
                    new SwitchConfigKey("default", "Default", "yes matches every call no other route takes.", SwitchConfigValueKind.YesNo, "", s_yesNo),
                    new SwitchConfigKey("regex", "Pattern", "Matches addresses by a regular expression.", SwitchConfigValueKind.Text),
                    new SwitchConfigKey("hunt", "Hunt address", "Matches this address and sends it to a hunt group (set hunt_group).", SwitchConfigValueKind.Text),
                    new SwitchConfigKey("type", "Type (old form)", "The old way to say what the route matches, with address, prefix_len, dnic or dcc; leave empty when a match key above is used.", SwitchConfigValueKind.Choice, "", new[] { "", "exact", "prefix", "dnic", "dcc", "default", "hunt", "regex" }),
                    new SwitchConfigKey("address", "Address (old form)", "The address for the old type form.", SwitchConfigValueKind.Text),
                    new SwitchConfigKey("prefix_len", "Prefix length (old form)", "How many digits of address count, for the old prefix type.", SwitchConfigValueKind.Number),
                    new SwitchConfigKey("port", "Port", "The port the call goes out on, by name or number.", SwitchConfigValueKind.PortRef),
                    new SwitchConfigKey("backup_port", "Backup port", "The port tried when the first one is out of order.", SwitchConfigValueKind.PortRef),
                    new SwitchConfigKey("backup_ports", "Backup ports", "More ports to try, in order, comma-separated.", SwitchConfigValueKind.List),
                    new SwitchConfigKey("hunt_group", "Hunt group", "The hunt group number for a hunt route.", SwitchConfigValueKind.Number),
                    new SwitchConfigKey("enabled", "Enabled", "no keeps the route in the file but unused.", SwitchConfigValueKind.YesNo, "yes", s_yesNo),
                    new SwitchConfigKey("direction", "Direction", "Which calls the route is for: both, incoming or outgoing.", SwitchConfigValueKind.Choice, "both", new[] { "both", "incoming", "outgoing" }),
                }),
                new SwitchConfigSectionKind("hunt", "Hunt groups", "Groups of ports that a hunt route shares its calls across, in turn.", SwitchConfigLoader.MaxHuntGroups, new[]
                {
                    new SwitchConfigKey("members", "Members", "The ports in the group, by name or number, comma-separated (at most " + SwitchConfigLoader.MaxHuntMembers.ToString(System.Globalization.CultureInfo.InvariantCulture) + ").", SwitchConfigValueKind.List),
                }),
                new SwitchConfigSectionKind("pvc", "Permanent circuits", "Circuits that are always up between two port channels, with no call.", SwitchConfigLoader.MaxStitches, new[]
                {
                    new SwitchConfigKey("src_port", "From port", "The first end's port.", SwitchConfigValueKind.PortRef),
                    new SwitchConfigKey("src_lci", "From channel", "The first end's channel.", SwitchConfigValueKind.Number, "1"),
                    new SwitchConfigKey("dst_port", "To port", "The other end's port.", SwitchConfigValueKind.PortRef, "0"),
                    new SwitchConfigKey("dst_lci", "To channel", "The other end's channel.", SwitchConfigValueKind.Number, "1"),
                    new SwitchConfigKey("account", "Account", "The account the circuit is charged to.", SwitchConfigValueKind.Text),
                    new SwitchConfigKey("remote_host", "Remote host", "For a circuit over XOT: the host at the far end.", SwitchConfigValueKind.Text),
                    new SwitchConfigKey("remote_iface", "Remote interface", "For a circuit over XOT: the interface name at the far end.", SwitchConfigValueKind.Text),
                    new SwitchConfigKey("remote_lci", "Remote channel", "For a circuit over XOT: the channel at the far end.", SwitchConfigValueKind.Number),
                }),
                new SwitchConfigSectionKind("account", "Accounts", "Who calls are charged to, by their user identity (NUI).", SwitchConfigLoader.MaxAccounts, new[]
                {
                    new SwitchConfigKey("name", "Name", "The account's name.", SwitchConfigValueKind.Text),
                    new SwitchConfigKey("nui", "NUI", "The user identity a call carries to be charged to this account.", SwitchConfigValueKind.Text),
                    new SwitchConfigKey("addr_start", "Addresses from", "The first calling address charged to this account.", SwitchConfigValueKind.Text),
                    new SwitchConfigKey("addr_end", "Addresses to", "The last calling address charged to this account.", SwitchConfigValueKind.Text),
                }),
                new SwitchConfigSectionKind("user", "Console users", "Who may log in to the telnet management console.", SwitchConfigLoader.MaxUsers, new[]
                {
                    new SwitchConfigKey("name", "Name", "The login name.", SwitchConfigValueKind.Text),
                    new SwitchConfigKey("password", "Password", "The password; it is kept in the file as written.", SwitchConfigValueKind.Text, "", null, true),
                    new SwitchConfigKey("level", "Level", "0 may only look (show, help); 1 or more may also change things.", SwitchConfigValueKind.Number, "0"),
                }),
            };
        }
    }
}
