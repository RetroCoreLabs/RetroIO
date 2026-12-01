//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

namespace RetroIO.Protocols.Econet.FileServer.Dispatch;

/// <summary>
/// Where a command or function of the Econet file server comes from.
/// </summary>
/// <remarks>
/// The server aims to answer as Acorn's Level 3 file server 1.33 does. Everything Level 3 lacks is
/// a RetroSrv extension, kept in the Extensions folders next to the Level 3 commands and functions.
/// </remarks>
public enum CommandOrigin
{
    /// <summary>
    /// The command or function is in the Level 3 file server 1.33: its command table (COMTAB in
    /// Uade17) or its function table (FNTAB, functions 0 to 34).
    /// </summary>
    Level3 = 0,

    /// <summary>
    /// A RetroSrv extension: Level 3 has no such command or function.
    /// </summary>
    Extension = 1,
}
