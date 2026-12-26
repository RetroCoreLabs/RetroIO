//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

namespace RetroIO.Management.Contracts;

/// <summary>
/// The DriveWire settings, as stored in drivewire-config.json. Read at start: a change applies after a restart.
/// </summary>
public class DriveWireSettingsDto
{
    /// <summary>
    /// Gets or sets whether the DriveWire server runs.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// Gets or sets the TCP port (default 65504).
    /// </summary>
    public int Port { get; set; }

    /// <summary>
    /// Gets or sets the address to listen on (default 127.0.0.1, this computer only).
    /// </summary>
    public string BindAddress { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the byte time limit inside a transaction, in milliseconds (default 250).
    /// </summary>
    public int TransactionTimeoutMilliseconds { get; set; }

    /// <summary>
    /// Gets or sets the drives to mount.
    /// </summary>
    public List<DriveWireDriveSettingDto> Drives { get; set; } = new();

    /// <summary>
    /// Gets or sets the folder named objects are mounted from, or null for none.
    /// </summary>
    public string? NamedObjectDirectory { get; set; }

    /// <summary>
    /// Gets or sets the folder print jobs are written to, or null for none.
    /// </summary>
    public string? PrintDirectory { get; set; }
}

/// <summary>
/// One DriveWire drive in the settings.
/// </summary>
public class DriveWireDriveSettingDto
{
    /// <summary>
    /// Gets or sets the drive number, 0 to 255.
    /// </summary>
    public int Drive { get; set; }

    /// <summary>
    /// Gets or sets the image file.
    /// </summary>
    public string Path { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets whether writes are refused.
    /// </summary>
    public bool ReadOnly { get; set; }
}

/// <summary>
/// The dial-up settings, as stored in dialup-config.json. Read at start: a change applies after a restart.
/// </summary>
/// <remarks>
/// None of the keys is a secret: callers log in with their own RetroServer user name and password.
/// </remarks>
public class DialUpSettingsDto
{
    /// <summary>
    /// Gets or sets whether the dial-up service runs.
    /// </summary>
    [System.ComponentModel.Description("Switches the dial-up service on or off. It lets an old or emulated computer dial in over TCP with its virtual modem, log in as a RetroServer user, and reach the internet over SLIP. Off by default. Applies after RetroServer restarts.")]
    public bool Enabled { get; set; }

    /// <summary>
    /// Gets or sets the TCP port a caller's modem dials (default 6400).
    /// </summary>
    [System.ComponentModel.Description("The TCP port a caller's modem dials, 1 to 65535. The default is 6400. Applies after RetroServer restarts.")]
    public int Port { get; set; }

    /// <summary>
    /// Gets or sets the address to listen on (default 127.0.0.1, this computer only).
    /// </summary>
    [System.ComponentModel.Description("The IP address of this computer to listen on: 127.0.0.1 for this computer only (the default), or 0.0.0.0 for all its IPv4 networks. Applies after RetroServer restarts.")]
    public string BindAddress { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the most calls at once (default 32).
    /// </summary>
    [System.ComponentModel.Description("The most callers that can be connected at once, at least 1. The default is 32. One more caller is told that no line is free and is hung up. Applies after RetroServer restarts.")]
    public int MaxCalls { get; set; }

    /// <summary>
    /// Gets or sets the callers' subnet, in dotted form (default 10.42.0.0).
    /// </summary>
    [System.ComponentModel.Description("The IPv4 network the callers get their addresses from, four numbers joined by dots. The default is 10.42.0.0. Address 1 in it is the router, 2 the gateway (which also reaches this computer), 3 the name server, and callers get 15 and up. Applies after RetroServer restarts.")]
    public string Network { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the subnet's prefix length, 8 to 27 (default 24).
    /// </summary>
    [System.ComponentModel.Description("How many leading bits of an address name the callers' network, 8 to 27. The default is 24, which is 10.42.0.0 to 10.42.0.255. A bigger number is a smaller network; above 27 there is no room for the callers' addresses, which begin at 15. Applies after RetroServer restarts.")]
    public int PrefixLength { get; set; }

    /// <summary>
    /// Gets or sets the greeting printed before the login prompt.
    /// </summary>
    [System.ComponentModel.Description("The line of text a caller sees above the login prompt. The default is RetroServer ISP. It may be empty. Applies after RetroServer restarts.")]
    public string Greeting { get; set; } = string.Empty;
}

/// <summary>
/// RetroServer's own XMSG node settings, as stored in xmsgnode-config.json. Read at start: a change applies after
/// a restart.
/// </summary>
public class XmsgNodeSettingsDto
{
    /// <summary>
    /// Gets or sets whether the node runs.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// Gets or sets RetroServer's own XMSG system number; 19998 on a fresh install, 0 means not set.
    /// </summary>
    [System.ComponentModel.Description("RetroServer's own COSMOS system number, 1 to 65535; 19998 on a fresh install. 0 means not set, and the node cannot be switched on. The peer machine must know it: on an HDLC line, its XMSG must route this number to that line.")]
    public int SystemNumber { get; set; }

    /// <summary>
    /// Gets or sets a machine the node talks to, or 0 (the default) for none: the machines are learned from their links.
    /// </summary>
    [System.ComponentModel.Description("Not needed; 0 (the default) means none. A machine on an HDLC line says its own number when the line comes up, and a machine on the Ethernet hub is learned when it addresses the node. When set, for example 100, every link that is on reaches this machine, its Ethernet connection is opened before it has spoken, and on an HDLC line a machine saying a different number is logged as a warning.")]
    public int PeerSystemNumber { get; set; }

    /// <summary>
    /// Gets or sets whether the node joins the Ethernet segment; null when saving keeps the stored value.
    /// </summary>
    [System.ComponentModel.Description("Switches the Ethernet link on or off (the segment in Ethernet). Ethernet, HDLC over TCP and HDLC on a serial port are independent switches; any number may be on at once, and all of them reach the same peer machine (PeerSystemNumber) as several paths to it. The node sends on one path at a time: the first that is up in the order Ethernet, HDLC over TCP, HDLC serial, and it stays on that path until it goes down. Frames arriving on any path are taken. When the sending path goes down, frames still waiting for it move to the next path that is up; frames already inside a dropped HDLC line's LAPB are not moved. This order and failover are RetroIO's own rule, not measured on a real ND machine. With none on, the node does not start and says so in the log. A settings file from before these switches keeps its one link. Left out (null) when saving keeps the stored value.")]
    public bool? EthernetEnabled { get; set; }

    /// <summary>
    /// Gets or sets the Ethernet segment to join, for example <c>tcp:127.0.0.1:5010</c>.
    /// </summary>
    [System.ComponentModel.Description("The Ethernet segment to join when EthernetEnabled is on: tcp:host:port (a hub, RetroServer's own is tcp:127.0.0.1:5010), udp:group:port, or pcap:adapter. Kept but not used while Ethernet is off. Empty when saving keeps the stored value.")]
    public string Ethernet { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets whether the node runs an HDLC line over TCP; null when saving keeps the stored value.
    /// </summary>
    [System.ComponentModel.Description("Switches the HDLC line over TCP on or off, set by HdlcTcpMode, HdlcHost and HdlcPort. Ethernet, HDLC over TCP and HDLC on a serial port are independent switches; any number may be on at once, and all of them reach the same peer machine (PeerSystemNumber) as several paths to it. The node sends on one path at a time: the first that is up in the order Ethernet, HDLC over TCP, HDLC serial, and it stays on that path until it goes down. Frames arriving on any path are taken. When the sending path goes down, frames still waiting for it move to the next path that is up; frames already inside a dropped HDLC line's LAPB are not moved. This order and failover are RetroIO's own rule, not measured on a real ND machine. With none on, the node does not start and says so in the log. Left out (null) when saving keeps the stored value.")]
    public bool? HdlcTcpEnabled { get; set; }

    /// <summary>
    /// Gets or sets the way of the HDLC line over TCP: <c>tcp_client</c> or <c>tcp_server</c>.
    /// </summary>
    [System.ComponentModel.Description("The way of the HDLC line over TCP when HdlcTcpEnabled is on: tcp_client (the node connects to a TCP port that carries the machine's HDLC line, such as an emulated ND machine's line bridge, at HdlcHost:HdlcPort) or tcp_server (the node waits on HdlcPort of this computer, on 127.0.0.1, for the line to connect to it). Left out (null) when saving keeps the stored value.")]
    public string? HdlcTcpMode { get; set; }

    /// <summary>
    /// Gets or sets whether the node runs an HDLC line on a serial port; null when saving keeps the stored value.
    /// </summary>
    [System.ComponentModel.Description("Switches the HDLC line on a serial port of this computer on or off, set by SerialPort and SerialSpeed. Ethernet, HDLC over TCP and HDLC on a serial port are independent switches; any number may be on at once, and all of them reach the same peer machine (PeerSystemNumber) as several paths to it. The node sends on one path at a time: the first that is up in the order Ethernet, HDLC over TCP, HDLC serial, and it stays on that path until it goes down. Frames arriving on any path are taken. When the sending path goes down, frames still waiting for it move to the next path that is up; frames already inside a dropped HDLC line's LAPB are not moved. This order and failover are RetroIO's own rule, not measured on a real ND machine. With none on, the node does not start and says so in the log. Left out (null) when saving keeps the stored value.")]
    public bool? HdlcSerialEnabled { get; set; }

    /// <summary>
    /// Gets or sets the computer the node connects to for <c>tcp_client</c>.
    /// </summary>
    [System.ComponentModel.Description("The computer the node connects to when HdlcTcpMode is tcp_client, for example 127.0.0.1. Left out (null) when saving keeps the stored value.")]
    public string? HdlcHost { get; set; }

    /// <summary>
    /// Gets or sets the TCP port of the HDLC line.
    /// </summary>
    [System.ComponentModel.Description("The TCP port of the HDLC line, 1 to 65535: the port the node connects to for tcp_client, or the port it waits on (on 127.0.0.1) for tcp_server. Default 10362. Left out (0) when saving keeps the stored value.")]
    public int HdlcPort { get; set; }

    /// <summary>
    /// Gets or sets how many HDLC lines may call the node at once.
    /// </summary>
    [System.ComponentModel.Description("How many HDLC lines may call the node at once when HdlcTcpMode is tcp_server, 1 to 256; each line is one machine, and a caller over the limit is closed at once. Default 16. Left out (0) when saving keeps the stored value.")]
    public int HdlcMaxLines { get; set; }

    /// <summary>
    /// Gets or sets how many seconds a calling line has to bring LAPB up.
    /// </summary>
    [System.ComponentModel.Description("How many seconds a line that called the node has to bring LAPB up before it is closed, 1 to 3600. Default 60. Left out (0) when saving keeps the stored value.")]
    public int HdlcIdleSeconds { get; set; }

    /// <summary>
    /// Gets or sets whether the node announces its restart when an HDLC line comes up.
    /// </summary>
    [System.ComponentModel.Description("When on, the node sends the XMSG restart announcement and counts its own messages from 0 again each time the link on an HDLC line comes up. Without it a node that lost its saved counters is not answered by the machine on the line. On by default. Applies at the next start. Left out (null) when saving keeps the stored value.")]
    public bool? HdlcAnnounceRestart { get; set; }

    /// <summary>
    /// Gets or sets the machines reached through a neighbour.
    /// </summary>
    [System.ComponentModel.Description("Machines reached through a neighbour, as machine:neighbour pairs separated by commas, such as 102:100 (machine 102 is reached through machine 100, which passes the datagrams on). Empty for none. Left out (null) when saving keeps the stored value.")]
    public string? ReachedThrough { get; set; }

    /// <summary>
    /// Gets or sets the names of far machines.
    /// </summary>
    [System.ComponentModel.Description("Names of far machines, as name:machine pairs separated by commas, such as D102:102, ARCHIVE:102. Several names may point at one machine. The console's connect command accepts a name as well as a number, and the connect letter sent to the machine carries the name, as SINTRAN's DEF-REMOTE name table does. A machine with no name here is named D and its number. A name may not hold spaces or be all digits. Empty for none. Applies at the next start. Left out (null) when saving keeps the stored value.")]
    public string? RemoteNames { get; set; }

    /// <summary>
    /// Gets or sets the list of HDLC lines over TCP (machines that dial in, machines the node dials out to).
    /// </summary>
    [System.ComponentModel.Description("The list of HDLC lines over TCP, entries separated by commas: 'in MACHINE' (the machine dials in to the HDLC port on this computer) or 'out MACHINE HOST:PORT' (the node dials out to it), such as in 100, in 101, out 103 10.0.0.5:10362 tls. Any number of both kinds run at once, beside the single line above. Once a dial-in line is listed, only the listed machines may dial in, and a dialled machine must be the one named. An entry may end with its link security: plain (HDLC over plain TCP, the default), tls (the same inside TLS; the far end's certificate is checked) or, on a dial-out line, tls:PIN to accept exactly the certificate whose SHA-256 thumbprint is PIN (64 hex digits), for a self-signed one. The dial-in lines must all be plain or all tls. ssh and telnet are refused. Empty for none. Applies at the next start. Left out (null) when saving keeps the stored value.")]
    public string? HdlcLinks { get; set; }

    /// <summary>
    /// Gets or sets the address the HDLC listener listens on. Left out (null) when saving keeps the stored value.
    /// </summary>
    [System.ComponentModel.Description("The address the HDLC listener of the dial-in lines listens on. Default 127.0.0.1, this computer only. Another address, such as 0.0.0.0, is taken only when every dial-in line says tls, a certificate is set (TlsCertificatePath) and RetroServer has users; a line from another computer must then log in with a RetroServer user that has the console right before its first HDLC byte. Applies at the next start. Left out (null) when saving keeps the stored value.")]
    public string? HdlcBindAddress { get; set; }

    /// <summary>
    /// Gets or sets the user the node logs in as on its TLS dial-out lines. Left out (null) when saving keeps the stored value.
    /// </summary>
    [System.ComponentModel.Description("The user this node logs in as on its TLS dial-out lines: a user on the FAR server, with the console right there. Empty for no login (the far server then takes the line only if it comes from its own 127.0.0.1). Applies at the next start. Left out (null) when saving keeps the stored value; empty removes it.")]
    public string? HdlcLoginUser { get; set; }

    /// <summary>
    /// Gets or sets whether a password for <see cref="HdlcLoginUser"/> is set. The password itself is never sent back.
    /// </summary>
    public bool HdlcLoginPasswordSet { get; set; }

    /// <summary>
    /// Gets or sets, when SAVING only, a new password for <see cref="HdlcLoginUser"/>: null keeps the one stored, empty
    /// removes it. Never filled when reading.
    /// </summary>
    public string? NewHdlcLoginPassword { get; set; }

    /// <summary>
    /// Gets or sets the node's TLS certificate file. Left out (null) when saving keeps the stored value.
    /// </summary>
    [System.ComponentModel.Description("The node's TLS certificate with its private key, a .pfx file, shown to TLS dial-in lines and to programs when ProgramTlsEnabled is on. The node logs its SHA-256 thumbprint at start: that is the PIN a far node or a program gives to accept a self-signed one. Applies at the next start. Left out (null) when saving keeps the stored value; empty removes it.")]
    public string? TlsCertificatePath { get; set; }

    /// <summary>
    /// Gets or sets whether a password for the certificate file is set. The password itself is never sent back.
    /// </summary>
    public bool TlsCertificatePasswordSet { get; set; }

    /// <summary>
    /// Gets or sets, when SAVING only, a new password for the certificate file: null keeps the one stored, empty
    /// removes it. Never filled when reading.
    /// </summary>
    public string? NewTlsCertificatePassword { get; set; }

    /// <summary>
    /// Gets or sets whether the program port speaks TLS. Left out (null) when saving keeps the stored value.
    /// </summary>
    [System.ComponentModel.Description("When on, the port XMSG programs connect to speaks TLS with the certificate in TlsCertificatePath, for every program, also on this computer. Needed for a ProgramBindAddress other than 127.0.0.1; a program on another computer must then log in with a RetroServer user that has the console right. Off by default. Applies at the next start. Left out (null) when saving keeps the stored value.")]
    public bool? ProgramTlsEnabled { get; set; }

    /// <summary>
    /// Gets or sets the serial port of the serial HDLC line, or null.
    /// </summary>
    [System.ComponentModel.Description("The serial port cabled to the machine's HDLC line when HdlcSerialEnabled is on, such as COM3 on Windows or /dev/ttyUSB0 on Linux. A port another program has open cannot be used. Left out (null) when saving keeps the stored value; empty removes it.")]
    public string? SerialPort { get; set; }

    /// <summary>
    /// Gets or sets the speed of the serial HDLC line, in bits per second.
    /// </summary>
    [System.ComponentModel.Description("The serial speed in bits per second when HdlcSerialEnabled is on: 9600, 19200, 38400, 57600, 115200, 230400, 460800 or 921600. The machine's line must be set to the same. Always 8 data bits, no parity, 1 stop bit, no flow control. Default 115200. Left out (0) when saving keeps the stored value.")]
    public int SerialSpeed { get; set; }

    /// <summary>
    /// Gets or sets whether the node records every raw frame it sends and receives, on every link.
    /// </summary>
    [System.ComponentModel.Description("Switches the frame log on or off. When on, the node writes every raw XMSG frame it sends and receives, on every link (Ethernet, HDLC over TCP, HDLC on a serial port), to the file in FrameLogPath: one line per frame with the time in UTC, the link (ethernet, hdlc-tcp or hdlc-serial), the direction (sent or received), the length and the bytes in hex. Use it to see exactly what passed between the node and the peer machine. Off by default; when off nothing is recorded. Applies at the next start. Left out (null) when saving keeps the stored value.")]
    public bool? FrameLogEnabled { get; set; }

    /// <summary>
    /// Gets or sets the frame log file.
    /// </summary>
    [System.ComponentModel.Description("The file the frame log is written to. Empty means xmsg-frames.log in the node's state folder (the xmsg folder in the server's data folder); a relative path is taken inside that folder too. Left out (null) when saving keeps the stored value; empty sets the default.")]
    public string? FrameLogPath { get; set; }

    /// <summary>
    /// Gets or sets the most bytes in one frame log file before it is rolled over.
    /// </summary>
    [System.ComponentModel.Description("The most bytes in one frame log file. Before a line would take the file over this size, it is renamed to the same name with .1 on the end (older ones move to .2, .3 and so on) and a new file is started, so the log cannot fill the disc. Default 10485760 (10 MiB); at least 4096. Left out (0) when saving keeps the stored value.")]
    public long FrameLogMaxBytes { get; set; }

    /// <summary>
    /// Gets or sets how many old frame log files are kept.
    /// </summary>
    [System.ComponentModel.Description("How many old frame log files (.1, .2 and so on) are kept beside the one being written; the oldest beyond that is deleted. The disc holds at most this number plus one, times FrameLogMaxBytes. Default 3; 1 to 100. Left out (0) when saving keeps the stored value.")]
    public int FrameLogFiles { get; set; }

    /// <summary>
    /// Gets or sets where XMSG programs connect: the address.
    /// </summary>
    public string ProgramBindAddress { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets where XMSG programs connect: the port (default 5011).
    /// </summary>
    public int ProgramPort { get; set; }

    /// <summary>
    /// Gets or sets the telnet port of the login console; 0 means no console. Left out (null) when saving keeps
    /// the stored value.
    /// </summary>
    [System.ComponentModel.Description("Telnet port of the login console, where a RetroServer user logs in and reaches the SINTRAN machines. 0 = no console (the default).")]
    public int? ConsolePort { get; set; }

    /// <summary>
    /// Gets or sets the address the login console listens on. Left out (null) when saving keeps the stored value.
    /// </summary>
    [System.ComponentModel.Description("Address the login console listens on. Default 127.0.0.1, this machine only.")]
    public string? ConsoleBindAddress { get; set; }

    /// <summary>
    /// Gets or sets how many console users may be connected at once. Left out (null) when saving keeps the
    /// stored value.
    /// </summary>
    [System.ComponentModel.Description("How many console users may be connected at once. Default 8; 1 to 64.")]
    public int? ConsoleMaxUsers { get; set; }

    /// <summary>
    /// Gets or sets whether a program token is set. The token itself is never sent back.
    /// </summary>
    public bool ProgramTokenSet { get; set; }

    /// <summary>
    /// Gets or sets, when SAVING only, a new token: null keeps the one stored, empty removes it (no check).
    /// Never filled when reading.
    /// </summary>
    public string? NewProgramToken { get; set; }

    /// <summary>
    /// Gets or sets the lowest level of log line kept from programs: Trace, Debug, Information, Warning, Error,
    /// Critical or None.
    /// </summary>
    public string ProgramLogMinimum { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the middle line of the login banner of RetroServer's own terminal server; null for the built-in one.
    /// </summary>
    public string? Motd { get; set; }

    /// <summary>
    /// Gets or sets whether the node serves files as the COSMOS file server (<c>*FA-SERVER</c>).
    /// </summary>
    public bool FileServerEnabled { get; set; }

    /// <summary>
    /// Gets or sets the kind of storage: <c>native</c> (a folder) or <c>tnfs</c>; null with a mount reference.
    /// </summary>
    public string? FileServerProvider { get; set; }

    /// <summary>
    /// Gets or sets where the files are (a folder, or <c>tnfs://host:port/path</c>); null with a mount reference.
    /// </summary>
    public string? FileServerUri { get; set; }

    /// <summary>
    /// Gets or sets the volume id of a <c>mounts.json</c> entry to serve instead, or null.
    /// </summary>
    public string? FileServerMountRef { get; set; }

    /// <summary>
    /// Gets or sets the folder packed images (.img.gz) and Norsk Data archive images are unpacked into,
    /// or null for image-cache inside the XMSG data folder.
    /// </summary>
    [System.ComponentModel.Description("The folder where packed images (.img.gz) and images from the Norsk Data archive are unpacked once and kept. Empty means the image-cache folder inside the XMSG data folder.")]
    public string? ImageCacheFolder { get; set; }
}

/// <summary>
/// The traffic limits and the audit log settings, as stored in security-config.json. Read at start: a change
/// applies after a restart. A limit of null means no limit.
/// </summary>
public class SecuritySettingsDto
{
    /// <summary>
    /// Gets or sets the most requests one user may make per second, or null for no limit.
    /// </summary>
    public int? PerUserRequestsPerSecond { get; set; }

    /// <summary>
    /// Gets or sets the most megabytes one user may move per hour, or null for no limit.
    /// </summary>
    public int? PerUserMegabytesPerHour { get; set; }

    /// <summary>
    /// Gets or sets whether administrators are exempt from the per-user limits.
    /// </summary>
    public bool SkipLimitsForAdmins { get; set; }

    /// <summary>
    /// Gets or sets the most requests one IP address may make per second, or null for no limit.
    /// </summary>
    public int? PerIpRequestsPerSecond { get; set; }

    /// <summary>
    /// Gets or sets the most megabytes one IP address may move per hour, or null for no limit.
    /// </summary>
    public int? PerIpMegabytesPerHour { get; set; }

    /// <summary>
    /// Gets or sets the most requests the whole server takes per second, or null for no limit.
    /// </summary>
    public int? ServerRequestsPerSecond { get; set; }

    /// <summary>
    /// Gets or sets the most megabytes the whole server moves per hour, or null for no limit.
    /// </summary>
    public int? ServerMegabytesPerHour { get; set; }

    /// <summary>
    /// Gets or sets how often the limit counters are saved, in seconds.
    /// </summary>
    public int RateLimitSaveIntervalSeconds { get; set; }

    /// <summary>
    /// Gets or sets whether the saved counters are read back at start.
    /// </summary>
    public bool RestoreRateLimitStateOnStartup { get; set; }

    /// <summary>
    /// Gets or sets how many audit entries are held before they are written.
    /// </summary>
    public int AuditBatchSize { get; set; }

    /// <summary>
    /// Gets or sets the longest time audit entries are held before they are written, in seconds.
    /// </summary>
    public int AuditFlushIntervalSeconds { get; set; }
}

/// <summary>
/// One entry of the mounted volumes list (mounts.json), which Econet discs can name. The password is never sent back.
/// </summary>
public class MountDto
{
    /// <summary>
    /// Gets or sets the volume's id, which a disc names.
    /// </summary>
    public string VolumeId { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the storage kind, for example native or tnfs.
    /// </summary>
    public string ProviderType { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the storage address.
    /// </summary>
    public string SourceUri { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets whether the volume refuses writes.
    /// </summary>
    public bool IsReadOnly { get; set; }

    /// <summary>
    /// Gets or sets the file system inside the volume, or null to work it out.
    /// </summary>
    public string? FileSystemType { get; set; }

    /// <summary>
    /// Gets or sets the user name for the storage, or null for none.
    /// </summary>
    public string? Username { get; set; }

    /// <summary>
    /// Gets or sets whether a password is stored. The password itself is never sent back.
    /// </summary>
    public bool PasswordSet { get; set; }

    /// <summary>
    /// Gets or sets, when SAVING only, a new password: null keeps the stored one, empty removes it.
    /// </summary>
    public string? NewPassword { get; set; }

    /// <summary>
    /// Gets or sets, when SAVING only, the id the volume had before when it is being renamed, so its stored password
    /// and folder settings go with it; null when the id is not changed.
    /// </summary>
    public string? PreviousVolumeId { get; set; }

    /// <summary>
    /// Gets or sets, when READING only, every module whose settings name this volume, in plain words (for example
    /// "Econet disc 0 (Games)" or "COSMOS file server"). Such a volume cannot be removed. Ignored on a save.
    /// </summary>
    public List<string> UsedBy { get; set; } = new List<string>();

    /// <summary>
    /// Gets or sets, when READING only, what serves the volume right now, in plain words: "Served now by ..." or "Not
    /// served now". Ignored on a save.
    /// </summary>
    public string State { get; set; } = string.Empty;
}

/// <summary>
/// RetroServer's start-up file (appsettings.json next to the program): log levels, where files are stored, Azure and
/// the management addresses. Read at start; the log levels are also picked up while it runs.
/// </summary>
public class StartupSettingsDto
{
    /// <summary>
    /// Gets or sets the file these settings are in. Shown only; never changed by a save.
    /// </summary>
    public string FilePath { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the data folder all the other settings files are in. Shown only: it is set by the
    /// RETROFS_DATA_PATH environment variable, not by a file.
    /// </summary>
    public string DataFolder { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the log levels: a log category (Default, Microsoft, RetroIO, ...) and its lowest level kept.
    /// </summary>
    public Dictionary<string, string> LogLevels { get; set; } = new();

    /// <summary>
    /// Gets or sets where files are stored: Local or Azure.
    /// </summary>
    public string FileSystemBackend { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets whether an Azure connection string is stored. The string itself is never sent back.
    /// </summary>
    public bool AzureConnectionStringSet { get; set; }

    /// <summary>
    /// Gets or sets, when SAVING only, a new Azure connection string: null keeps the stored one, empty removes it.
    /// </summary>
    public string? NewAzureConnectionString { get; set; }

    /// <summary>
    /// Gets or sets the Azure blob container name.
    /// </summary>
    public string AzureContainerName { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets whether Azure is reached with the machine's own identity instead of a connection string.
    /// </summary>
    public bool AzureUseManagedIdentity { get; set; }

    /// <summary>
    /// Gets or sets the Azure storage account address, used with the machine's own identity.
    /// </summary>
    public string AzureStorageAccountUri { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets whether the container is made when it is missing.
    /// </summary>
    public bool AzureCreateContainerIfNotExists { get; set; }

    /// <summary>
    /// Gets or sets the addresses the management API listens on, separated by ';'. Empty means the built-in ones
    /// (http://localhost:5000 and https://localhost:5001). A wrong address can stop RetroAdmin reaching the server
    /// after a restart.
    /// </summary>
    public string ManagementUrls { get; set; } = string.Empty;
}
