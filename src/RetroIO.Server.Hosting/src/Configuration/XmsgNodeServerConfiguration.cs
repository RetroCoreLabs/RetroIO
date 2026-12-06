//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

namespace RetroIO.Server.Hosting.Configuration;

/// <summary>
/// Settings for RetroServer's own XMSG node, read from <c>xmsgnode-config.json</c> in the RetroFS data
/// folder.
/// </summary>
/// <remarks>
/// The node makes RetroServer an XMSG machine: it joins an Ethernet segment (normally RetroServer's own
/// hub), an HDLC line over TCP, an HDLC line on a serial port, or any of these at once as several paths to its one peer
/// (<see cref="EthernetEnabled"/>), and opens a port that client and server programs (<c>retro-chat</c>, <c>retro-chat-server</c>)
/// connect to. Off by default.
/// </remarks>
public sealed class XmsgNodeServerConfiguration
{
    /// <summary>
    /// Gets or sets a value indicating whether the node runs. Default false.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// Gets or sets RetroServer's own XMSG system number. Zero (the default) means not set, and the
    /// node does not start. It must not be the number an <c>xmsgrunner</c> on this machine uses.
    /// </summary>
    public int SystemNumber { get; set; }

    /// <summary>
    /// Gets or sets the system number of the one machine the node talks to. Zero means not set.
    /// </summary>
    public int PeerSystemNumber { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the node joins the Ethernet segment in <see cref="Ethernet"/>,
    /// or null when the file does not say (see <see cref="ResolveLinks"/>).
    /// </summary>
    /// <remarks>
    /// The three links (<see cref="EthernetEnabled"/>, <see cref="HdlcTcpEnabled"/>, <see cref="HdlcSerialEnabled"/>) are
    /// independent switches, and any number may be on at once. All of them reach the same peer,
    /// <see cref="PeerSystemNumber"/>: several paths to one machine. The node sends on one of them at a time (the first
    /// that is up, in the order Ethernet, HDLC over TCP, HDLC on a serial port, kept until it goes down), takes frames
    /// from all of them, and moves to the next one that is up when the one it sends on goes down. With none on, the
    /// node does not start and says so in the log.
    /// </remarks>
    public bool? EthernetEnabled { get; set; }

    /// <summary>
    /// Gets or sets the Ethernet segment to join when <see cref="EthernetEnabled"/> is on. Default
    /// <c>tcp:127.0.0.1:5010</c>, RetroServer's own hub. Kept while Ethernet is off.
    /// </summary>
    public string Ethernet { get; set; } = "tcp:127.0.0.1:5010";

    /// <summary>
    /// The old <see cref="Link"/> value for Ethernet.
    /// </summary>
    public const string LinkEthernet = "ethernet";

    /// <summary>
    /// The old <see cref="Link"/> value for one HDLC line, set by <see cref="HdlcMode"/>.
    /// </summary>
    public const string LinkHdlc = "hdlc";

    /// <summary>
    /// The <see cref="HdlcTcpMode"/> value for HDLC over TCP, the node dialling the line.
    /// </summary>
    public const string HdlcTcpConnect = "tcp_client";

    /// <summary>
    /// The <see cref="HdlcTcpMode"/> value for HDLC over TCP, the node waiting for the line to dial it.
    /// </summary>
    public const string HdlcTcpWait = "tcp_server";

    /// <summary>
    /// The old <see cref="HdlcMode"/> value for HDLC on a serial port of this computer.
    /// </summary>
    public const string HdlcSerial = "serial";

    /// <summary>
    /// The serial speeds the node takes, in bits per second. The same list as RetroIO's serial HDLC
    /// line (<c>SerialBridgeTransport.Speeds</c>); a test checks the two agree.
    /// </summary>
    public static readonly int[] SerialSpeeds = { 9600, 19200, 38400, 57600, 115200, 230400, 460800, 921600 };

    /// <summary>
    /// Gets or sets a value indicating whether the node runs an HDLC line over TCP (<see cref="HdlcTcpMode"/>,
    /// <see cref="HdlcHost"/>, <see cref="HdlcPort"/>), or null when the file does not say.
    /// </summary>
    public bool? HdlcTcpEnabled { get; set; }

    /// <summary>
    /// Gets or sets the way of the HDLC line over TCP: <c>tcp_client</c> (the node dials a TCP port that carries the
    /// line, the default) or <c>tcp_server</c> (the node waits on a TCP port of this computer for the line to dial it).
    /// </summary>
    public string HdlcTcpMode { get; set; } = HdlcTcpConnect;

    /// <summary>
    /// Gets or sets a value indicating whether the node runs an HDLC line on the serial port in <see cref="SerialPort"/>,
    /// or null when the file does not say.
    /// </summary>
    public bool? HdlcSerialEnabled { get; set; }

    /// <summary>
    /// Gets or sets the OLD single link choice, <c>ethernet</c> or <c>hdlc</c>, read from a file written before the
    /// three switches existed, or null. Never written: <see cref="ResolveLinks"/> turns it into the switches.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Link { get; set; }

    /// <summary>
    /// Gets or sets the OLD way of the one HDLC line, <c>tcp_client</c>, <c>tcp_server</c> or <c>serial</c>, read
    /// from a file written before the three switches existed, or null. Never written: <see cref="ResolveLinks"/> turns
    /// it into the switches.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? HdlcMode { get; set; }

    /// <summary>
    /// Gets or sets the computer the node dials for <c>tcp_client</c>. Default <c>127.0.0.1</c>.
    /// </summary>
    public string HdlcHost { get; set; } = "127.0.0.1";

    /// <summary>
    /// Gets or sets the TCP port of the line: the one dialled for <c>tcp_client</c>, or the one waited
    /// on for <c>tcp_server</c>. Default 10362.
    /// </summary>
    public int HdlcPort { get; set; } = 10362;

    /// <summary>
    /// Gets or sets how many HDLC lines may call the node at once when it waits (<c>tcp_server</c>). Default 16.
    /// </summary>
    public int HdlcMaxLines { get; set; } = 16;

    /// <summary>
    /// Gets or sets how many seconds a line that called the node has to bring LAPB up before it is closed. Default 60.
    /// </summary>
    public int HdlcIdleSeconds { get; set; } = 60;

    /// <summary>
    /// Gets or sets the machines reached through a neighbour: pairs <c>machine:neighbour</c> separated by commas, such as
    /// <c>102:100</c>. Empty for none.
    /// </summary>
    public string ReachedThrough { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the serial port of the serial HDLC line, such as <c>COM3</c> or <c>/dev/ttyUSB0</c>, or null.
    /// </summary>
    public string? SerialPort { get; set; }

    /// <summary>
    /// Gets or sets the speed of the serial HDLC line, in bits per second; one of
    /// <see cref="SerialSpeeds"/>. Always 8 data bits, no parity, 1 stop bit, no flow control.
    /// Default 115200.
    /// </summary>
    public int SerialSpeed { get; set; } = 115200;

    /// <summary>
    /// Gets or sets a value indicating whether the node writes every raw frame it sends and receives, on every link
    /// (Ethernet, HDLC over TCP, HDLC on a serial port), to <see cref="FrameLogPath"/>: one line per frame with the
    /// time, the link, the direction and the bytes in hex. Default false.
    /// </summary>
    public bool FrameLogEnabled { get; set; }

    /// <summary>
    /// Gets or sets the frame log file. Null (the default) means <c>xmsg-frames.log</c> in the node's state folder
    /// (<c>xmsg</c> in the server's data folder); a relative path is taken inside that folder too.
    /// </summary>
    public string? FrameLogPath { get; set; }

    /// <summary>
    /// Gets or sets the most bytes in one frame log file before it is renamed to <c>.1</c> and a new one started.
    /// Default 10485760 (10 MiB); at least 4096.
    /// </summary>
    public long FrameLogMaxBytes { get; set; } = 10L * 1024 * 1024;

    /// <summary>
    /// Gets or sets how many old frame log files (<c>.1</c>, <c>.2</c>, ...) are kept; the oldest beyond that is
    /// deleted. Default 3, at least 1. The disc holds at most this plus one times <see cref="FrameLogMaxBytes"/>.
    /// </summary>
    public int FrameLogFiles { get; set; } = 3;

    /// <summary>
    /// Gets or sets the address programs connect to. Default <c>127.0.0.1</c>, this machine only: the
    /// connection has no login yet.
    /// </summary>
    public string ProgramBindAddress { get; set; } = "127.0.0.1";

    /// <summary>
    /// Gets or sets the port programs connect to. Default 5011.
    /// </summary>
    public int ProgramPort { get; set; } = 5011;

    /// <summary>
    /// Gets or sets the secret every connecting program must send (in its own config file), or null or empty for
    /// insecure mode, where any program that reaches the port may connect. When set it is always checked, also for a
    /// program on the same machine (Ronny, 2026-11-10).
    /// </summary>
    public string? ProgramToken { get; set; }

    /// <summary>
    /// Gets or sets the lowest level of log line kept from the connected programs, by the names RetroServer's own
    /// logging uses: Trace, Debug, Information, Warning, Error, Critical, or None for no program lines at all.
    /// Default Information. Each program is told it when it connects, so it does not send lines that would be dropped.
    /// </summary>
    public string ProgramLogMinimum { get; set; } = "Information";

    /// <summary>
    /// Gets or sets the middle line of the TAD login banner, or null for the built-in one.
    /// </summary>
    public string? Motd { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the node serves files as <c>*FA-SERVER</c>, the COSMOS file
    /// server SINTRAN's <c>@LIST-FILES</c>, <c>@COPY-FILE</c> and friends talk to. Default false.
    /// </summary>
    public bool FileServerEnabled { get; set; }

    /// <summary>
    /// Gets or sets the kind of storage the file server's files are in: <c>native</c> (a folder on this
    /// machine) or <c>tnfs</c> (a TNFS server). Null when <see cref="FileServerMountRef"/> is used.
    /// </summary>
    public string? FileServerProvider { get; set; }

    /// <summary>
    /// Gets or sets where the files are: a folder for <c>native</c>, a <c>tnfs://host:port/path</c> address
    /// for <c>tnfs</c>. Null when <see cref="FileServerMountRef"/> is used.
    /// </summary>
    public string? FileServerUri { get; set; }

    /// <summary>
    /// Gets or sets the volume id of an entry in <c>mounts.json</c> to serve instead of an inline
    /// provider and URI, or null.
    /// </summary>
    public string? FileServerMountRef { get; set; }

    /// <summary>
    /// Gets or sets more packs (SINTRAN directories) for the file server to offer beside the one above.
    /// A client picks one by writing its name before the user: <c>(PACK-TWO:BOB)FILE:SYMB</c>. The
    /// pack set above, when there is one, is always named PACK-ONE and is the default pack; with none,
    /// the first pack here is the default. Empty by default, which keeps every setup as it was.
    /// </summary>
    public System.Collections.Generic.List<XmsgPackSetting> Packs { get; set; } = new System.Collections.Generic.List<XmsgPackSetting>();

    /// <summary>
    /// Gets or sets the folder where packed images (<c>.img.gz</c>) are unpacked, once each, before
    /// they are served. Null (the default) means a folder inside the server's data folder.
    /// </summary>
    public string? ImageCacheFolder { get; set; }

    /// <summary>
    /// Returns the defaults: node off.
    /// </summary>
    /// <returns>
    /// A new configuration.
    /// </returns>
    public static XmsgNodeServerConfiguration GetDefault()
    {
        XmsgNodeServerConfiguration config = new XmsgNodeServerConfiguration();
        config.ResolveLinks();
        return config;
    }

    /// <summary>
    /// Makes the three link switches definite, and turns the old single link choice into them.
    /// </summary>
    /// <remarks>
    /// When the file has none of the switches it is a file from before them: <see cref="Link"/> <c>hdlc</c> means the
    /// one HDLC line named by <see cref="HdlcMode"/> (serial on for <c>serial</c>, otherwise HDLC over TCP in that way),
    /// and <c>ethernet</c> or no <see cref="Link"/> at all means Ethernet only - the same behaviour as before. A
    /// <see cref="Link"/> that is neither turns every link off, so the node refuses to start and says so, as it did.
    /// When the file has at least one switch, a missing switch is off and the old fields are ignored. Afterwards
    /// <see cref="Link"/> and <see cref="HdlcMode"/> are null, so a save writes only the switches.
    /// </remarks>
    public void ResolveLinks()
    {
        if (EthernetEnabled == null && HdlcTcpEnabled == null && HdlcSerialEnabled == null)
        {
            EthernetEnabled = true;
            HdlcTcpEnabled = false;
            HdlcSerialEnabled = false;
            ApplyOldLinkChoice(Link, HdlcMode);
        }

        EthernetEnabled ??= false;
        HdlcTcpEnabled ??= false;
        HdlcSerialEnabled ??= false;
        Link = null;
        HdlcMode = null;
    }

    /// <summary>
    /// Sets the three link switches from the old single link choice: what an old file or an old override
    /// (<c>--XmsgNode:Link</c>, <c>--XmsgNode:HdlcMode</c>) meant.
    /// </summary>
    /// <param name="link">
    /// <c>ethernet</c>, <c>hdlc</c>, or null to keep what the switches say now (HDLC when an HDLC line is on).
    /// </param>
    /// <param name="hdlcMode">
    /// <c>tcp_client</c>, <c>tcp_server</c> or <c>serial</c>, or null to keep the way the switches say now.
    /// </param>
    /// <remarks>
    /// The old choice was one link only, so exactly one switch is on afterwards, or none for a link value that is
    /// neither (the node then refuses to start). A way that is not understood is kept in <see cref="HdlcTcpMode"/>, so
    /// the node refuses it with a log line rather than guessing.
    /// </remarks>
    public void ApplyOldLinkChoice(string? link, string? hdlcMode)
    {
        bool hdlcNow = HdlcTcpEnabled == true || HdlcSerialEnabled == true;
        string chosen = (link ?? (hdlcNow ? LinkHdlc : LinkEthernet)).Trim().ToLowerInvariant();
        string way = (hdlcMode ?? (HdlcSerialEnabled == true && HdlcTcpEnabled != true ? HdlcSerial : HdlcTcpMode)).Trim().ToLowerInvariant();

        EthernetEnabled = chosen == LinkEthernet;
        HdlcSerialEnabled = chosen == LinkHdlc && way == HdlcSerial;
        HdlcTcpEnabled = chosen == LinkHdlc && way != HdlcSerial;
        if (HdlcTcpEnabled == true)
        {
            HdlcTcpMode = way;
        }
    }
}
