//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

namespace RetroIO.Protocols.Xmsg.Plugins.Server
{
    /// <summary>
    /// Settings for <see cref="XmsgNodeService"/>: the XMSG node a server program runs, and the
    /// address client programs connect to.
    /// </summary>
    public sealed class XmsgNodeServiceOptions
    {
        /// <summary>
        /// Gets or sets this node's own system number. Required; zero is refused.
        /// </summary>
        /// <remarks>
        /// It must be a number no other machine uses on the same segment, and it must not be the
        /// number an <c>xmsgrunner</c> on this box uses: each node keeps its own sequence state with
        /// each peer, and two processes with one number break it for both.
        /// </remarks>
        public ushort SystemNumber { get; set; }

        /// <summary>
        /// Gets or sets the system number of a machine this node talks to, or 0 for none (Ronny, 2026-12-25).
        /// </summary>
        /// <remarks>
        /// One peer only for now: the Ethernet link binds a single peer (RetroIO <c>EthernetLink</c>).
        /// Many peers on one node is Phase 2 of the RetroServer XMSG plan. Every link that is on
        /// reaches this one peer. On HDLC the line itself
        /// tells the peer's number when it comes up; a number other than this one is logged as a
        /// warning, because the routes are built from this one. With 0 no machine is made at start: every machine,
        /// on every link, gets its entry when its link says who it is (an HDLC line's SABM, UA or RR carries the
        /// sender's number in its first two bytes), and on Ethernet nothing is sent to a machine before it has spoken.
        /// </remarks>
        public ushort PeerSystemNumber { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the node joins the Ethernet segment in
        /// <see cref="Ethernet"/>. Default true.
        /// </summary>
        /// <remarks>
        /// The three links (<see cref="EthernetEnabled"/>, <see cref="HdlcTcpEnabled"/>,
        /// <see cref="HdlcSerialEnabled"/>) are independent switches, and any number may be on at
        /// once. All of them reach the SAME peer, <see cref="PeerSystemNumber"/>: they are several
        /// paths to one machine, not links to several machines. With none on, the node does not
        /// start and says so in the log.
        /// </remarks>
        public bool EthernetEnabled { get; set; } = true;

        /// <summary>
        /// Gets or sets the Ethernet segment to join when <see cref="EthernetEnabled"/> is on, in
        /// the form <c>EthernetBackendFactory.FromSpec</c> takes. Default <c>tcp:127.0.0.1:5010</c>,
        /// the hub RetroServer itself runs.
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
        /// Gets or sets a value indicating whether the node runs an HDLC line over TCP, set by
        /// <see cref="HdlcTcpMode"/>, <see cref="HdlcHost"/> and <see cref="HdlcPort"/>. Default false.
        /// </summary>
        public bool HdlcTcpEnabled { get; set; }

        /// <summary>
        /// Gets or sets the way of the HDLC line over TCP: <c>tcp_client</c> (the node dials
        /// <see cref="HdlcHost"/>:<see cref="HdlcPort"/>, the default) or <c>tcp_server</c> (the
        /// node waits on <see cref="HdlcPort"/> of 127.0.0.1 for the line to dial it). Any other
        /// value is refused when the node starts, with a log line.
        /// </summary>
        public string HdlcTcpMode { get; set; } = HdlcTcpConnect;

        /// <summary>
        /// Gets or sets a value indicating whether the node runs an HDLC line on the serial port in
        /// <see cref="SerialPort"/> at <see cref="SerialSpeed"/>. Default false.
        /// </summary>
        public bool HdlcSerialEnabled { get; set; }

        /// <summary>
        /// Gets or sets the computer dialled for <c>tcp_client</c>. Default <c>127.0.0.1</c>.
        /// </summary>
        public string HdlcHost { get; set; } = "127.0.0.1";

        /// <summary>
        /// Gets or sets the TCP port dialled for <c>tcp_client</c>, or waited on (on 127.0.0.1) for
        /// <c>tcp_server</c>. Default 10362. For the listener of the list's dial-in lines (<see cref="HdlcLinks"/>)
        /// 0 has the system pick a free port; <see cref="XmsgNodeService.HdlcListenerPortOpened"/> gives it.
        /// </summary>
        public int HdlcPort { get; set; } = 10362;

        /// <summary>
        /// Gets or sets how many HDLC lines may call the listener (<c>tcp_server</c>) at once; a caller over the limit
        /// is closed at once and logged. Default 16.
        /// </summary>
        public int HdlcMaxLines { get; set; } = 16;

        /// <summary>
        /// Gets or sets how many seconds a line that called the listener has to bring LAPB up before it is closed.
        /// Default 60.
        /// </summary>
        public int HdlcIdleSeconds { get; set; } = 60;

        /// <summary>
        /// Gets or sets a value indicating whether the node sends the XMSG restart announcement (and counts its own
        /// messages from 0 again) when LAPB comes up on an HDLC line, as it always does on a new Ethernet connection.
        /// Default true (Ronny, 2026-12-07).
        /// </summary>
        /// <remarks>
        /// Measured on D100 over HDLC on 2026-12-06 with this node and an empty state folder: without the announcement,
        /// after an earlier run, D100 carried on at Flags1 0x0019, the node answered at 0x0000 and a copy ended
        /// "NO ANSWER FROM REMOTE SYSTEM"; with it, 2 of 2 runs, D100 counted from 0 and a 12,690-byte copy arrived
        /// with no error (XmsgNodeLiveD100Tests). The COSMOS file source sent it over HDLC in 3 of 3 runs the same day.
        /// The RetroXmsg runner saw the link go down 400 ms after an announcement over HDLC on 2026-08-04; that was not
        /// seen again. Switch it off if it is.
        /// </remarks>
        public bool HdlcAnnounceRestart { get; set; } = true;

        /// <summary>
        /// Gets or sets the list of HDLC lines over TCP: entries separated by commas, <c>in MACHINE [plain|tls]</c> (the
        /// machine dials in to <see cref="HdlcPort"/> on <see cref="HdlcBindAddress"/>) or
        /// <c>out MACHINE HOST:PORT [plain|tls|tls:PIN]</c> (the node dials out to it), such as
        /// <c>in 100, out 103 10.0.0.5:10362 tls</c>. Empty for none. Any number of lines of both
        /// kinds run at once, beside the older single line of <see cref="HdlcTcpEnabled"/>. Read by
        /// <see cref="XmsgHdlcLinks.TryParse"/>, whose remarks give the rules and the link security.
        /// </summary>
        public string HdlcLinks { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the address the HDLC listener of the list's dial-in lines listens on. Default <c>127.0.0.1</c>.
        /// </summary>
        /// <remarks>
        /// Any other address (another computer can then call) is taken ONLY when the dial-in lines say <c>tls</c>, a
        /// certificate is set (<see cref="TlsCertificatePath"/>) and RetroServer's users are there to check a login
        /// (<see cref="ConsoleLogin"/>); else the node does not start and says why. A line from another computer must log
        /// in before its first HDLC byte (<see cref="XmsgHdlcLogin"/>). Plain lines stay on this machine (RetroServer
        /// PLAN-XMSG-X25.md, Phase F: "no login on 127.0.0.1; TLS and login only for connections from other machines").
        /// </remarks>
        public string HdlcBindAddress { get; set; } = "127.0.0.1";

        /// <summary>
        /// Gets or sets the user name the node logs in with on its TLS dial-out lines, or null or empty for no login (a
        /// far node then takes the line only if it sees it coming from its own 127.0.0.1).
        /// </summary>
        public string? HdlcLoginUser { get; set; }

        /// <summary>
        /// Gets or sets the password for <see cref="HdlcLoginUser"/>.
        /// </summary>
        public string? HdlcLoginPassword { get; set; }

        /// <summary>
        /// Gets or sets the node's certificate with its private key, a PKCS#12 (.pfx) file, shown by the TLS HDLC
        /// listener and by the program port when <see cref="PluginTlsEnabled"/> is on. Null or empty for none; a TLS
        /// listener without one stops the node at start.
        /// </summary>
        /// <remarks>
        /// RetroServer's management API has no certificate setting of its own to share (its https address uses
        /// ASP.NET's development certificate; checked 2026-12-09 in RetroServer Program.cs), so the node has this one.
        /// </remarks>
        public string? TlsCertificatePath { get; set; }

        /// <summary>
        /// Gets or sets the password of <see cref="TlsCertificatePath"/>, or null or empty for none.
        /// </summary>
        public string? TlsCertificatePassword { get; set; }

        /// <summary>
        /// Gets or sets the machines reached through a neighbour: pairs <c>machine:neighbour</c> separated by commas, such
        /// as <c>102:100</c>. Empty for none. Read by <see cref="XmsgReachedThrough.TryParse"/>.
        /// </summary>
        public string ReachedThrough { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the names of far machines: pairs <c>name:machine</c> separated by commas, such as
        /// <c>D102:102, ARCHIVE:102</c>; several names may point at one machine. Empty for none. The console's
        /// <c>connect</c> takes a name from it, and the connect letter carries it, as SINTRAN's DEF-REMOTE table
        /// does. Read by <see cref="XmsgRemoteNames.TryParse"/>.
        /// </summary>
        public string RemoteNames { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the serial port of the serial HDLC line, such as <c>COM3</c>.
        /// </summary>
        public string? SerialPort { get; set; }

        /// <summary>
        /// Gets or sets the speed of the serial HDLC line, in bits per second: 8N1, no flow control.
        /// Default 115200.
        /// </summary>
        public int SerialSpeed { get; set; } = 115200;

        /// <summary>
        /// Gets or sets what opens the serial port of the serial HDLC line, or null for the real port
        /// (<c>SerialBridgeTransport.OpenPort</c>). Tests give a stream that is not a port.
        /// </summary>
        public RetroIO.Protocols.Xmsg.Hosting.FileSources.SerialPortOpener? SerialPortOpener { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether every raw frame the node sends and receives, on
        /// every link, is written to <see cref="FrameLogPath"/> (see <see cref="XmsgFrameLog"/>).
        /// Default false: nothing is recorded and nothing is opened.
        /// </summary>
        public bool FrameLogEnabled { get; set; }

        /// <summary>
        /// Gets or sets the file the frame log is written to. A relative path, or null or empty, is
        /// taken inside <see cref="StateDirectory"/>; null or empty means <c>xmsg-frames.log</c> there.
        /// </summary>
        public string? FrameLogPath { get; set; }

        /// <summary>
        /// Gets or sets the most bytes in one frame log file before it is rolled over. Default
        /// 10 MiB; at least <see cref="XmsgFrameLog.MinMaxBytes"/>.
        /// </summary>
        public long FrameLogMaxBytes { get; set; } = 10L * 1024 * 1024;

        /// <summary>
        /// Gets or sets how many rolled-over frame log files are kept beside the one being written.
        /// Default 3, at least 1. The disc holds at most this plus one times <see cref="FrameLogMaxBytes"/>.
        /// </summary>
        public int FrameLogFiles { get; set; } = 3;

        /// <summary>
        /// Gets or sets the address the client-program port listens on. Default <c>127.0.0.1</c>: this machine only.
        /// </summary>
        /// <remarks>
        /// Any other address is taken ONLY with <see cref="PluginTlsEnabled"/> on, a certificate set and RetroServer's
        /// users there (<see cref="ConsoleLogin"/>); else the node does not start and says why. A program connecting
        /// from another computer must then give a user name and password in its Hello; one from 127.0.0.1 need not.
        /// </remarks>
        public string PluginBindAddress { get; set; } = "127.0.0.1";

        /// <summary>
        /// Gets or sets the port client programs connect to (gRPC over HTTP/2; TLS when
        /// <see cref="PluginTlsEnabled"/> is on). Default 5011.
        /// </summary>
        public int PluginPort { get; set; } = 5011;

        /// <summary>
        /// Gets or sets a value indicating whether the program port speaks TLS, with the certificate of
        /// <see cref="TlsCertificatePath"/>. Default false. When on, every program uses TLS, also from 127.0.0.1.
        /// </summary>
        public bool PluginTlsEnabled { get; set; }

        /// <summary>
        /// Gets or sets the TCP port of the login console (telnet); 0, the default, means no console.
        /// </summary>
        public int ConsolePort { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the login console listens on a port the system picks, whatever
        /// <see cref="ConsolePort"/> says. Default false. The port it got is given by
        /// <see cref="XmsgNodeService.ConsolePortOpened"/>.
        /// </summary>
        /// <remarks>
        /// Needed because 0 in <see cref="ConsolePort"/> already means "no console". A port taken as free beforehand
        /// can be taken by another program before the node binds it, so tests use this instead.
        /// </remarks>
        public bool ConsoleAnyPort { get; set; }

        /// <summary>
        /// Gets or sets the address the login console listens on; this machine only by default.
        /// </summary>
        public string ConsoleBindAddress { get; set; } = "127.0.0.1";

        /// <summary>
        /// Gets or sets how many console users may be connected at once.
        /// </summary>
        public int ConsoleMaxUsers { get; set; } = 8;

        /// <summary>
        /// Gets or sets how the console checks a user name and password (RetroServer's users). Without
        /// it the console is not started, whatever <see cref="ConsolePort"/> says.
        /// </summary>
        public XmsgConsole.LoginCheck? ConsoleLogin { get; set; }

        /// <summary>
        /// Gets or sets the secret every program must send when it connects, or null or empty for
        /// none (insecure mode). When set it is always checked, also on 127.0.0.1.
        /// </summary>
        public string? ProgramToken { get; set; }

        /// <summary>
        /// Gets or sets the lowest level kept from the programs' log lines. Default Information.
        /// </summary>
        public Microsoft.Extensions.Logging.LogLevel ProgramLogMinimum { get; set; } = Microsoft.Extensions.Logging.LogLevel.Information;

        /// <summary>
        /// Gets or sets the folder for the node's state files. Required.
        /// </summary>
        public string? StateDirectory { get; set; }

        /// <summary>
        /// Gets or sets the middle line of the TAD login banner, or null for the built-in one.
        /// </summary>
        public string? Motd { get; set; }

        /// <summary>
        /// Gets or sets the files the node serves as <c>*FA-SERVER</c>, built from the settings by the host,
        /// or null for no file server.
        /// </summary>
        public RetroIO.Protocols.Xmsg.Ndfs.FaUserFolders? FileStore { get; set; }

        /// <summary>
        /// Gets or sets the packs the node serves as <c>*FA-SERVER</c>, built from the settings by the host.
        /// When set, it is used in place of <see cref="FileStore"/>; null uses <see cref="FileStore"/>.
        /// </summary>
        public RetroIO.Protocols.Xmsg.Ndfs.FaPackSet? FilePacks { get; set; }

        /// <summary>
        /// Gets or sets where the node asks for its packs each time it starts, or null to use <see cref="FilePacks"/>.
        /// </summary>
        /// <remarks>
        /// RetroServer sets it, so a file server switched on while RetroServer runs is served from the node's next
        /// start (2026-12-25). A null answer means no file server for that run. When set, it is used in place of
        /// <see cref="FilePacks"/> and <see cref="FileStore"/>.
        /// </remarks>
        public System.Func<RetroIO.Protocols.Xmsg.Ndfs.FaPackSet?>? FilePacksSource { get; set; }

        /// <summary>
        /// Gets or sets where the node asks why <see cref="FilePacksSource"/> gave no packs, or null. A reason that is
        /// new is logged into the node's telemetry once (the make is tried again each second while the file server is on).
        /// </summary>
        public System.Func<string>? FilePacksProblem { get; set; }

        /// <summary>
        /// Gets the warnings found while these settings were made (a value that could not be used, so the default was
        /// kept). The node logs them into its telemetry when it starts with these settings.
        /// </summary>
        public System.Collections.Generic.List<string> SettingsWarnings { get; } = new System.Collections.Generic.List<string>();
    }
}
