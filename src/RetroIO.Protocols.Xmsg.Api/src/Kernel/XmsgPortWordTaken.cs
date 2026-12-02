//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

namespace RetroIO.Protocols.Xmsg.Api
{
    /// <summary>
    /// Asks whether a port word is already taken on this system.
    /// </summary>
    /// <param name="portWord">
    /// The port word a new port would get.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when something else on this system has it.
    /// </returns>
    public delegate bool XmsgPortWordTaken(ushort portWord);
}
