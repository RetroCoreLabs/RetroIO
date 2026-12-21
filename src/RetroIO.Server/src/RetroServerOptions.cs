//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

namespace RetroIO.Server;

/// <summary>
/// What a host wants from <c>AddRetroServer</c>.
/// </summary>
/// <remarks>
/// Everything here has a working default, so a host that wants the whole server can pass nothing
/// at all. The flags exist for the cases that genuinely differ: a test harness that wants the API
/// without opening real sockets, or a headless deployment that does not want Swagger exposed.
/// RetroServer itself never sets the Enable switches (Ronny, 2026-12-03: kept as the switch for a
/// program that embeds RetroServer); each protocol is switched on by Enabled in its own settings.
/// </remarks>
public sealed class RetroServerOptions
{
    /// <summary>
    /// Serve TNFS. Default true.
    /// </summary>
    /// <remarks>
    /// The server also has its own switch, Enabled in tnfs-config.json (or Tnfs:Enabled); both must be on. This one exists
    /// so a program that embeds RetroServer can leave the server out entirely.
    /// </remarks>
    public bool EnableTnfs { get; set; } = true;

    /// <summary>
    /// Serve the Econet AUN file server. Default true.
    /// </summary>
    /// <remarks>
    /// The server also has its own switch, Enabled in econet-config.json (or Econet:Enabled); both must be on. This one exists
    /// so a program that embeds RetroServer can leave the server out entirely.
    /// </remarks>
    public bool EnableEconet { get; set; } = true;

    /// <summary>
    /// Serve DriveWire over TCP for emulated Color Computers and Dragons. Default true.
    /// </summary>
    /// <remarks>
    /// The server also has its own switch, Enabled in drivewire-config.json (or DriveWire:Enabled); both must be on.
    /// </remarks>
    public bool EnableDriveWire { get; set; } = true;

    /// <summary>
    /// Host the COSMOS Ethernet hub (XMSG over Ethernet) for ND machines. Default true.
    /// </summary>
    /// <remarks>
    /// The hub also has its own switch, Enabled in xmsghub-config.json (or XmsgHub:Enabled), which is OFF by default; both
    /// must be on. This one exists so a host can leave the hub out entirely.
    /// </remarks>
    public bool EnableXmsgHub { get; set; } = true;

    /// <summary>
    /// Host the emulated dial-up ISP. Default true.
    /// </summary>
    /// <remarks>
    /// The ISP also has its own switch, Enabled in dialup-config.json (or DialUp:Enabled), which is OFF by default; both
    /// must be on. This one exists so a host can leave the ISP out entirely.
    /// </remarks>
    public bool EnableDialUp { get; set; } = true;

    /// <summary>
    /// Host the X.25 switch, with its telnet management console and monitoring stream. Default true.
    /// </summary>
    /// <remarks>
    /// The switch also has its own switch, Enabled in x25switch-config.json (or X25Switch:Enabled), which is OFF by
    /// default; both must be on. This one exists so a host can leave the switch out entirely.
    /// </remarks>
    public bool EnableX25Switch { get; set; } = true;

    /// <summary>
    /// Host RetroServer's own XMSG node, which client and server programs connect to. Default true.
    /// </summary>
    /// <remarks>
    /// The node also has its own switch, Enabled in xmsgnode-config.json (or XmsgNode:Enabled), which is OFF by default;
    /// both must be on.
    /// </remarks>
    public bool EnableXmsgNode { get; set; } = true;

    /// <summary>
    /// Serve the management API and its SignalR hub. Default true.
    /// </summary>
    public bool EnableManagementApi { get; set; } = true;

    /// <summary>
    /// Register the Swagger/OpenAPI generator. Default true.
    /// </summary>
    public bool EnableSwagger { get; set; } = true;

    /// <summary>
    /// Print the configuration banners to the console. Default true.
    /// </summary>
    /// <remarks>
    /// Turned off by hosts with no console, such as a Windows service.
    /// </remarks>
    public bool PrintBanners { get; set; } = true;

    /// <summary>
    /// How many log entries the management API's in-memory buffer keeps.
    /// </summary>
    public int MaxLogEntries { get; set; } = 1000;
}
