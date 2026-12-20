//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

namespace RetroIO.Management.Contracts;

/// <summary>
/// The TNFS server settings as the management API returns them.
/// </summary>
public class TnfsSettingsDto
{
    /// <summary>
    /// Gets or sets whether the TNFS server runs.
    /// </summary>
    public bool Enabled { get; set; }
    /// <summary>
    /// Gets or sets the UDP port.
    /// </summary>
    public int UdpPort { get; set; }
    /// <summary>
    /// Gets or sets the TCP port.
    /// </summary>
    public int TcpPort { get; set; }
    /// <summary>
    /// Gets or sets whether the UDP transport is enabled.
    /// </summary>
    public bool UdpEnabled { get; set; }
    /// <summary>
    /// Gets or sets whether the TCP transport is enabled.
    /// </summary>
    public bool TcpEnabled { get; set; }
    /// <summary>
    /// Gets or sets the most TCP connections open at one time.
    /// </summary>
    public int MaxConnections { get; set; }
    /// <summary>
    /// Gets or sets the most sessions open at one time.
    /// </summary>
    public int MaxSessions { get; set; }
    /// <summary>
    /// Gets or sets the most sessions one IP address may hold.
    /// </summary>
    public int MaxSessionsPerIP { get; set; }
    /// <summary>
    /// Gets or sets the session timeout in seconds.
    /// </summary>
    public int SessionTimeoutSeconds { get; set; }
    /// <summary>
    /// Gets or sets the root folder that is served.
    /// </summary>
    public string RootPath { get; set; } = string.Empty;
    /// <summary>
    /// Gets or sets the address ranges clients may mount from, in CIDR form. Empty means every address.
    /// </summary>
    [System.ComponentModel.Description("The addresses TNFS clients may connect from, written like firewall rules: 192.168.1.0/24 for a whole local network, 10.0.0.5/32 for one machine, fd00::/8 for IPv6. Empty lets every address in. A client outside them is refused, with or without a user name. On the local network a UDP sender address can be faked, so this keeps the wider world out but does not prove who a client is.")]
    public List<string> AllowedAddresses { get; set; } = new();
    /// <summary>
    /// Gets or sets the local addresses TNFS listens on over UDP, one socket each. 0.0.0.0 is every IPv4 address.
    /// </summary>
    [System.ComponentModel.Description("The addresses on this computer that TNFS listens on over UDP, one or more: 0.0.0.0 for every address, 127.0.0.1 for this computer only, or the address of one network card. IPv6 such as ::1 works too. Takes effect when TNFS starts again.")]
    public List<string> UdpBindAddresses { get; set; } = new() { "0.0.0.0" };
    /// <summary>
    /// Gets or sets the local addresses TNFS listens on over TCP, one listener each. 0.0.0.0 is every IPv4 address.
    /// </summary>
    [System.ComponentModel.Description("The addresses on this computer that TNFS listens on over TCP, one or more: 0.0.0.0 for every address, 127.0.0.1 for this computer only, or the address of one network card. IPv6 such as ::1 works too. Takes effect when TNFS starts again.")]
    public List<string> TcpBindAddresses { get; set; } = new() { "0.0.0.0" };
    /// <summary>
    /// Gets or sets whether a client may mount with no user name. Such a client may only list and read.
    /// </summary>
    [System.ComponentModel.Description("Whether a TNFS client may connect without a user name. Such a client may only list folders and read files; saving, deleting, renaming and making or removing folders are refused. Turn it off to let in only users with a TNFS password.")]
    public bool AllowAnonymous { get; set; }
}

/// <summary>
/// A request to change TNFS server settings. A property left null is not changed.
/// </summary>
public class UpdateTnfsSettingsRequest
{
    /// <summary>
    /// Gets or sets whether the TNFS server runs, or null to keep the current value.
    /// </summary>
    public bool? Enabled { get; set; }
    /// <summary>
    /// Gets or sets the new UDP port, or null to keep the current one.
    /// </summary>
    public int? UdpPort { get; set; }
    /// <summary>
    /// Gets or sets the new TCP port, or null to keep the current one.
    /// </summary>
    public int? TcpPort { get; set; }
    /// <summary>
    /// Gets or sets whether the UDP transport is enabled, or null to keep the current value.
    /// </summary>
    public bool? UdpEnabled { get; set; }
    /// <summary>
    /// Gets or sets whether the TCP transport is enabled, or null to keep the current value.
    /// </summary>
    public bool? TcpEnabled { get; set; }
    /// <summary>
    /// Gets or sets the new maximum number of connections, or null to keep the current one.
    /// </summary>
    public int? MaxConnections { get; set; }
    /// <summary>
    /// Gets or sets the new most sessions open at one time, or null to keep the current one.
    /// </summary>
    public int? MaxSessions { get; set; }
    /// <summary>
    /// Gets or sets the new most sessions per IP address, or null to keep the current one.
    /// </summary>
    public int? MaxSessionsPerIP { get; set; }
    /// <summary>
    /// Gets or sets the new session timeout in seconds, or null to keep the current one.
    /// </summary>
    public int? SessionTimeoutSeconds { get; set; }
    /// <summary>
    /// Gets or sets the new root folder, or null to keep the current one.
    /// </summary>
    public string? RootPath { get; set; }
    /// <summary>
    /// Gets or sets the new allowed address ranges in CIDR form, or null to keep them. An empty list
    /// allows every address.
    /// </summary>
    [System.ComponentModel.Description("The addresses TNFS clients may connect from, written like firewall rules: 192.168.1.0/24, 10.0.0.5/32, fd00::/8. An empty list lets every address in; leave it out to keep the current list. A range that cannot be read refuses the whole change. On the local network a UDP sender address can be faked.")]
    public List<string>? AllowedAddresses { get; set; }
    /// <summary>
    /// Gets or sets the new UDP listen addresses, or null to keep them.
    /// </summary>
    [System.ComponentModel.Description("The addresses TNFS listens on over UDP, such as 0.0.0.0 (every address) or 127.0.0.1 (this computer only). Leave it out to keep the current list; an entry that is not an IP address, or an empty list, refuses the whole change.")]
    public List<string>? UdpBindAddresses { get; set; }
    /// <summary>
    /// Gets or sets the new TCP listen addresses, or null to keep them.
    /// </summary>
    [System.ComponentModel.Description("The addresses TNFS listens on over TCP, such as 0.0.0.0 (every address) or 127.0.0.1 (this computer only). Leave it out to keep the current list; an entry that is not an IP address, or an empty list, refuses the whole change.")]
    public List<string>? TcpBindAddresses { get; set; }
    /// <summary>
    /// Gets or sets whether a client may mount with no user name (read-only), or null to keep it.
    /// </summary>
    [System.ComponentModel.Description("Whether a TNFS client may connect without a user name, to list and read only. Leave it out to keep the current value.")]
    public bool? AllowAnonymous { get; set; }
}

/// <summary>
/// The general server settings as the management API returns them.
/// </summary>
/// <remarks>
/// There is no AutoStart here any more (removed 2026-12-03, Ronny's decision): whether a protocol server runs is the
/// Enabled setting in that protocol's own config, switched with PUT api/v1/server/protocols/{name}/enabled.
/// </remarks>
public class ServerSettingsDto
{
    /// <summary>
    /// Gets or sets the lowest log level the management API's log buffer (the Logs page) keeps, as a
    /// level name. The default is <c>Information</c>. It takes effect at once and at every start.
    /// </summary>
    public string LogLevel { get; set; } = "Information";
    /// <summary>
    /// Gets or sets how many entries the management API's log buffer (the Logs page) keeps. It takes
    /// effect at once and at every start.
    /// </summary>
    public int MaxLogEntries { get; set; }
}

/// <summary>
/// A request to change general server settings. A property left null is not changed.
/// </summary>
public class UpdateServerSettingsRequest
{
    /// <summary>
    /// Gets or sets the new log level, or null to keep the current one.
    /// </summary>
    public string? LogLevel { get; set; }
    /// <summary>
    /// Gets or sets the new maximum number of log entries, or null to keep the current one.
    /// </summary>
    public int? MaxLogEntries { get; set; }
}
