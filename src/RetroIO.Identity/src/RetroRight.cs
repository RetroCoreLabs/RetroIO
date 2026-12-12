//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

namespace RetroIO.Identity;

/// <summary>
/// A right a user may be granted, by their own setting or by one of their groups.
/// </summary>
/// <remarks>
/// Ronny, 2026-12-08: every one of these is OFF until granted. A group can only grant; a user's own
/// setting, when set, decides for that user (so it can switch a right off that a group grants).
/// See <see cref="RetroRights.Has"/>.
/// </remarks>
public enum RetroRight : byte
{
    /// <summary>
    /// Use the XMSG (COSMOS) file server: list, read and write files from a SINTRAN machine.
    /// </summary>
    XmsgFileServer = 0,

    /// <summary>
    /// Log in to the XMSG node's console and connect from it to SINTRAN machines.
    /// </summary>
    XmsgConsole = 1,

    /// <summary>
    /// Use file sync between RetroServer and SINTRAN machines.
    /// </summary>
    XmsgSync = 2,

    /// <summary>
    /// Make X.25 calls.
    /// </summary>
    X25Call = 3,

    /// <summary>
    /// Join the Ethernet hub. The hub carries any Ethernet traffic (XMSG, and NDIX TCP/IP from nd500x in the same RETH
    /// format), so this is its own right, not the XMSG console right (Ronny, 2026-12-12).
    /// </summary>
    EthernetHub = 4,
}
