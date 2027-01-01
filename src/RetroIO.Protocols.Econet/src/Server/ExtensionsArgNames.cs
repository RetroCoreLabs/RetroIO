//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

namespace RetroIO.Protocols.Econet.Server;

/// <summary>
/// Names of the sub-codes of function 0x60, remote management (a RetroSrv extension).
/// </summary>
public static class ExtensionsArgNames
{
    /// <summary>
    /// Gets the name of a function 0x60 sub-code.
    /// </summary>
    /// <param name="arg">
    /// The argument byte.
    /// </param>
    /// <returns>
    /// The name, or the text arg followed by the number for an unknown argument.
    /// </returns>
    public static string GetName(byte arg) => arg switch
    {
        0 => "Bridge version",
        1 => "Shutdown Pi",
        16 => "User lookup",
        17 => "Read configuration",
        18 => "Write configuration",
        19 => "Shutdown fileserver",
        20 => "Force logoff",
        _ => $"arg {arg}",
    };
}
