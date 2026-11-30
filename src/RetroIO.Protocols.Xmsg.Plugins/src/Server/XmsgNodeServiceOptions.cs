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
        /// Gets or sets the system number of the one machine this node talks to. Required.
        /// </summary>
        /// <remarks>
        /// One peer only for now: the Ethernet link binds a single peer (RetroIO <c>EthernetLink</c>).
        /// Many peers on one node is Phase 2 of the RetroServer XMSG plan. On HDLC the line itself
        /// tells the peer's number when it comes up; a number other than this one is logged as a
        /// warning, because the routes are built from this one.
        /// </remarks>
        public ushort PeerSystemNumber { get; set; }

        /// <summary>
        /// Gets or sets the Ethernet segment to join, in the form
        /// <c>EthernetBackendFactory.FromSpec</c> takes. Default <c>tcp:127.0.0.1:5010</c>, the hub
        /// RetroServer itself runs.
        /// </summary>
        public string Ethernet { get; set; } = "tcp:127.0.0.1:5010";

        /// <summary>
        /// The <see cref="Link"/> value for Ethernet, the setting in <see cref="Ethernet"/>.
        /// </summary>
        public const string LinkEthernet = "ethernet";

        /// <summary>
        /// The <see cref="Link"/> value for one HDLC line.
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
        /// The <see cref="HdlcMode"/> value for HDLC on a serial port.
        /// </summary>
        public const string HdlcSerial = "serial";

        /// <summary>
        /// Gets or sets how the node reaches its peer: <c>ethernet</c> (the default) or <c>hdlc</c>.
        /// Any other value is refused when the node starts, with a log line.
        /// </summary>
        public string Link { get; set; } = LinkEthernet;

        /// <summary>
        /// Gets or sets the way of the HDLC line: <c>tcp_client</c>, <c>tcp_server</c> or
        /// <c>serial</c>. Used only when <see cref="Link"/> is <c>hdlc</c>.
        /// </summary>
        public string HdlcMode { get; set; } = HdlcTcpConnect;

        /// <summary>
        /// Gets or sets the computer dialled for <c>tcp_client</c>. Default <c>127.0.0.1</c>.
        /// </summary>
        public string HdlcHost { get; set; } = "127.0.0.1";

        /// <summary>
        /// Gets or sets the TCP port dialled for <c>tcp_client</c>, or waited on (on 127.0.0.1) for
        /// <c>tcp_server</c>. Default 10362.
        /// </summary>
        public int HdlcPort { get; set; } = 10362;

        /// <summary>
        /// Gets or sets the serial port for <c>serial</c>, such as <c>COM3</c>.
        /// </summary>
        public string? SerialPort { get; set; }

        /// <summary>
        /// Gets or sets the serial speed for <c>serial</c>, in bits per second: 8N1, no flow control.
        /// Default 115200.
        /// </summary>
        public int SerialSpeed { get; set; } = 115200;

        /// <summary>
        /// Gets or sets what opens the serial port for <c>serial</c>, or null for the real port
        /// (<c>SerialBridgeTransport.OpenPort</c>). Tests give a stream that is not a port.
        /// </summary>
        public RetroIO.Protocols.Xmsg.Hosting.FileSources.SerialPortOpener? SerialPortOpener { get; set; }

        /// <summary>
        /// Gets or sets the address the client-program port listens on. Default <c>127.0.0.1</c>:
        /// this machine only, because the connection has no login yet.
        /// </summary>
        public string PluginBindAddress { get; set; } = "127.0.0.1";

        /// <summary>
        /// Gets or sets the port client programs connect to (gRPC over HTTP/2 without TLS).
        /// Default 5011.
        /// </summary>
        public int PluginPort { get; set; } = 5011;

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
    }
}
