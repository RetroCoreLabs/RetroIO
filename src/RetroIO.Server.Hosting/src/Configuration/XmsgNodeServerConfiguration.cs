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
/// (<see cref="EthernetEnabled"/>), and opens a port that client and server programs
/// connect to. Off by default.
/// </remarks>
public sealed class XmsgNodeServerConfiguration
{
    /// <summary>
    /// Gets or sets a value indicating whether the node runs. Default false.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// The node's own system number on a fresh install: 19998.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Ronny, 2026-12-25: the node needs its own number, and a default will do (he suggested about 9999). 9999 itself
    /// is refused by SINTRAN: <c>X-C:DEF-REMOTE,,D9999 9999</c> answered "Virtual system number not allowed" (noted in
    /// RetroXmsg's topology-d19999.json; the message is in the SINTRAN K-version release notes, ND-60230-5, and COSMOS
    /// gives network servers virtual numbers 9800 to 9803). The rule for which numbers are virtual is not known.
    /// </para>
    /// <para>
    /// 19998 is the number RetroIO's guides already give this node (docfx xmsg, programs-guide), and it is not a number
    /// any lab machine or another RetroIO program uses as its own: D100, D101, D102, D103 and D200 are 100 to 103 and
    /// 200, the COSMOS file source, xmsg tools and RetroCommander use 19999, ENNS network servers 9800. NOT measured:
    /// whether SINTRAN takes 19998 in DEF-REMOTE; 19999 is the only five-digit number seen taken.
    /// </para>
    /// </remarks>
    public const int DefaultSystemNumber = 19998;

    /// <summary>
    /// Gets or sets RetroServer's own XMSG system number. Zero means not set, and the node does not start. It must not
    /// be the number an <c>xmsgrunner</c> or another RetroIO program on the same network uses. Default
    /// <see cref="DefaultSystemNumber"/>; a file that names a number keeps it.
    /// </summary>
    public int SystemNumber { get; set; } = DefaultSystemNumber;

    /// <summary>
    /// Gets or sets the system number of a machine the node talks to, or zero (the default) for none. Not needed: a
    /// machine on an HDLC line says its own number in its link start, and one on the Ethernet hub is learned when it
    /// addresses the node. When set, the node makes that machine's links at start and opens its Ethernet connection
    /// before it has spoken.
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
    /// The <see cref="HdlcTcpMode"/> value for HDLC over TCP, the node dialling the line.
    /// </summary>
    public const string HdlcTcpConnect = "tcp_client";

    /// <summary>
    /// The <see cref="HdlcTcpMode"/> value for HDLC over TCP, the node waiting for the line to dial it.
    /// </summary>
    public const string HdlcTcpWait = "tcp_server";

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
    /// Gets or sets a value indicating whether the node sends the XMSG restart announcement when LAPB comes up on an
    /// HDLC line. Default true; the measurements are on <c>XmsgNodeServiceOptions.HdlcAnnounceRestart</c>.
    /// </summary>
    public bool HdlcAnnounceRestart { get; set; } = true;

    /// <summary>
    /// Gets or sets the machines reached through a neighbour: pairs <c>machine:neighbour</c> separated by commas, such as
    /// <c>102:100</c>. Empty for none.
    /// </summary>
    public string ReachedThrough { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the names of far machines: pairs <c>name:machine</c> separated by commas, such as
    /// <c>D102:102, ARCHIVE:102</c>; several names may point at one machine. Empty for none, and then a machine
    /// is named "D" and its number. The console's <c>connect</c> accepts these names, and the connect letter
    /// carries the name, as SINTRAN's DEF-REMOTE name table does.
    /// </summary>
    public string RemoteNames { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the list of HDLC lines over TCP: entries separated by commas, <c>in MACHINE [plain|tls]</c> (the
    /// machine dials in to <see cref="HdlcPort"/> on <see cref="HdlcBindAddress"/>) or
    /// <c>out MACHINE HOST:PORT [plain|tls|tls:PIN]</c> (the node dials out to it), such as
    /// <c>in 100, in 101, out 103 10.0.0.5:10362 tls</c>. Any number of both kinds run at once. Once a dial-in line is
    /// listed, only the listed machines may dial in. <c>plain</c> (the default) is HDLC over plain TCP; <c>tls</c> the
    /// same inside TLS, the far end's certificate checked; <c>tls:PIN</c> accepts exactly the certificate whose SHA-256
    /// thumbprint is PIN (64 hex digits), for a self-signed one. <c>ssh</c> and <c>telnet</c> are refused. Empty for none.
    /// </summary>
    public string HdlcLinks { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the address the HDLC listener listens on. Default <c>127.0.0.1</c>, this machine only. Another
    /// address (such as <c>0.0.0.0</c>) is taken only when every dial-in line says <c>tls</c>, a certificate is set and
    /// RetroServer has users; a line from another computer must then log in before its first HDLC byte.
    /// </summary>
    public string HdlcBindAddress { get; set; } = "127.0.0.1";

    /// <summary>
    /// Gets or sets the RetroServer user this node logs in as on its TLS dial-out lines (a user on the FAR server),
    /// or null for no login.
    /// </summary>
    public string? HdlcLoginUser { get; set; }

    /// <summary>
    /// Gets or sets the password of <see cref="HdlcLoginUser"/>.
    /// </summary>
    public string? HdlcLoginPassword { get; set; }

    /// <summary>
    /// Gets or sets the node's TLS certificate with its private key, a .pfx file, used by TLS dial-in lines and by the
    /// program port when <see cref="ProgramTlsEnabled"/> is on. Null for none.
    /// </summary>
    public string? TlsCertificatePath { get; set; }

    /// <summary>
    /// Gets or sets the password of <see cref="TlsCertificatePath"/>, or null for none.
    /// </summary>
    public string? TlsCertificatePassword { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the program port speaks TLS with <see cref="TlsCertificatePath"/>.
    /// Default false. Needed for <see cref="ProgramBindAddress"/> other than 127.0.0.1; a program on another computer
    /// then logs in with a RetroServer user that has the console right.
    /// </summary>
    public bool ProgramTlsEnabled { get; set; }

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
    /// Gets or sets the address programs connect to. Default <c>127.0.0.1</c>, this machine only. Another address is
    /// taken only with <see cref="ProgramTlsEnabled"/> on and RetroServer users to log in with.
    /// </summary>
    public string ProgramBindAddress { get; set; } = "127.0.0.1";

    /// <summary>
    /// Gets or sets the port programs connect to. Default 5011.
    /// </summary>
    public int ProgramPort { get; set; } = 5011;

    /// <summary>
    /// Gets or sets the telnet port of the login console, where a RetroServer user logs in and reaches the
    /// SINTRAN machines. 0, the default, means no console.
    /// </summary>
    public int ConsolePort { get; set; }

    /// <summary>
    /// Gets or sets the address the login console listens on. Default <c>127.0.0.1</c>, this machine only.
    /// </summary>
    public string ConsoleBindAddress { get; set; } = "127.0.0.1";

    /// <summary>
    /// Gets or sets how many console users may be connected at once. Default 8.
    /// </summary>
    public int ConsoleMaxUsers { get; set; } = 8;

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
    /// The folder in RetroServer's data folder the file server serves as PACK-ONE when no storage is set for it at
    /// all: no mount, no kind and place, no packs, and no shared folder layout (a fresh install).
    /// </summary>
    public const string DefaultFileServerFolder = "cosmos";

    /// <summary>
    /// Gets or sets the kind of storage the file server's files are in: <c>native</c> (a folder on this
    /// machine) or <c>tnfs</c> (a TNFS server). Null when <see cref="FileServerMountRef"/> is used. With this,
    /// the place, the mount and the packs all empty, the file server serves the
    /// <see cref="DefaultFileServerFolder"/> folder in the data folder.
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
    /// Makes the three link switches definite.
    /// </summary>
    /// <remarks>
    /// A file with none of the switches gets the defaults: Ethernet on, both HDLC lines off. When the file has at
    /// least one switch, a missing switch is off. A file with a list of HDLC lines (<see cref="HdlcLinks"/>) counts
    /// as having a link, so Ethernet is not switched on behind it.
    /// </remarks>
    public void ResolveLinks()
    {
        if (EthernetEnabled == null && HdlcTcpEnabled == null && HdlcSerialEnabled == null && string.IsNullOrWhiteSpace(HdlcLinks))
        {
            EthernetEnabled = true;
        }

        EthernetEnabled ??= false;
        HdlcTcpEnabled ??= false;
        HdlcSerialEnabled ??= false;
    }
}
