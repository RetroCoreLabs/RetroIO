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
/// hub), or takes one HDLC line to its peer (<see cref="Link"/>), and opens a port that client and server programs (<c>retro-chat</c>, <c>retro-chat-server</c>)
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
    /// Gets or sets the Ethernet segment to join when <see cref="Link"/> is <c>ethernet</c>. Default
    /// <c>tcp:127.0.0.1:5010</c>, RetroServer's own hub.
    /// </summary>
    public string Ethernet { get; set; } = "tcp:127.0.0.1:5010";

    /// <summary>
    /// The <see cref="Link"/> value for Ethernet, the setting in <see cref="Ethernet"/>.
    /// </summary>
    public const string LinkEthernet = "ethernet";

    /// <summary>
    /// The <see cref="Link"/> value for one HDLC line, set by <see cref="HdlcMode"/> and the fields under it.
    /// </summary>
    public const string LinkHdlc = "hdlc";

    /// <summary>
    /// The <see cref="HdlcMode"/> value for HDLC over TCP, the node dialling the line.
    /// </summary>
    public const string HdlcTcpConnect = "tcp_client";

    /// <summary>
    /// The <see cref="HdlcMode"/> value for HDLC over TCP, the node waiting for the line to dial it.
    /// </summary>
    public const string HdlcTcpWait = "tcp_server";

    /// <summary>
    /// The <see cref="HdlcMode"/> value for HDLC on a serial port of this computer.
    /// </summary>
    public const string HdlcSerial = "serial";

    /// <summary>
    /// The serial speeds the node takes, in bits per second. The same list as RetroIO's serial HDLC
    /// line (<c>SerialBridgeTransport.Speeds</c>); a test checks the two agree.
    /// </summary>
    public static readonly int[] SerialSpeeds = { 9600, 19200, 38400, 57600, 115200, 230400, 460800, 921600 };

    /// <summary>
    /// Gets or sets how the node reaches its peer: <c>ethernet</c> (the default, and what a file
    /// written before this setting existed means) or <c>hdlc</c>.
    /// </summary>
    public string Link { get; set; } = LinkEthernet;

    /// <summary>
    /// Gets or sets the way of the HDLC line when <see cref="Link"/> is <c>hdlc</c>:
    /// <c>tcp_client</c> (the node dials a TCP port that carries the line, the default),
    /// <c>tcp_server</c> (the node waits on a TCP port of this computer for the line to dial it) or
    /// <c>serial</c> (a serial port of this computer cabled to the machine's line). The same three
    /// ways as the COSMOS file source's link setting.
    /// </summary>
    public string HdlcMode { get; set; } = HdlcTcpConnect;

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
    /// Gets or sets the serial port for <c>serial</c>, such as <c>COM3</c> or <c>/dev/ttyUSB0</c>, or null.
    /// </summary>
    public string? SerialPort { get; set; }

    /// <summary>
    /// Gets or sets the serial speed for <c>serial</c>, in bits per second; one of
    /// <see cref="SerialSpeeds"/>. Always 8 data bits, no parity, 1 stop bit, no flow control.
    /// Default 115200.
    /// </summary>
    public int SerialSpeed { get; set; } = 115200;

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
        return new XmsgNodeServerConfiguration();
    }
}
