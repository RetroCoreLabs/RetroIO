//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

namespace RetroIO.Management.Contracts;

/// <summary>
/// The XMSG node's routes as they stand now.
/// </summary>
public class XmsgNodeRoutesResponse
{
    /// <summary>
    /// Gets or sets whether the node is running in this server now.
    /// </summary>
    public bool IsRunning { get; set; }

    /// <summary>
    /// Gets or sets the routes: machines with a link of their own first, by system number, then machines reached through
    /// a neighbour.
    /// </summary>
    public List<XmsgNodeRouteInfo> Routes { get; set; } = new();
}

/// <summary>
/// One route of the XMSG node.
/// </summary>
public class XmsgNodeRouteInfo
{
    /// <summary>
    /// Gets or sets the machine's system number.
    /// </summary>
    public int System { get; set; }

    /// <summary>
    /// Gets or sets how the machine is reached: Direct (a link of its own) or Through (a neighbour passes the datagrams
    /// on).
    /// </summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the neighbour that passes the datagrams on, or 0 for a machine with a link of its own.
    /// </summary>
    public int Through { get; set; }

    /// <summary>
    /// Gets or sets whether a link that leads to the machine is up now.
    /// </summary>
    public bool Up { get; set; }

    /// <summary>
    /// Gets or sets the path datagrams go on now, such as an Ethernet hub or an HDLC line; empty when none is up.
    /// </summary>
    public string Path { get; set; } = string.Empty;
}
