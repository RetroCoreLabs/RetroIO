//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

namespace RetroIO.Protocols.Xmsg.Node.Services
{
    /// <summary>
    /// A server whose connect letters take a seat (an XMSG service point), so that a letter which
    /// finds none is refused by the node, as XROUT refuses it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// MEASURED 2026-12-12 on a private D100 copy: with all 30 seats of <c>*FA-SERVER</c> taken,
    /// the next connect letter came back to its sender whole with XRBUS (30, service points busy)
    /// over the service byte (<c>FaServerFullTests</c>). The refusal belongs to XROUT, which owns
    /// the service points, so the node returns the letter, not the server.
    /// </para>
    /// <para>
    /// Only servers for which this was measured take part. Whether a TAD or chat letter is
    /// refused the same way has not been measured, so those servers do not implement it.
    /// </para>
    /// </remarks>
    public interface IXmsgServicePoints
    {
        /// <summary>
        /// Tells whether a connect letter would find a seat.
        /// </summary>
        /// <param name="letter">
        /// The connect letter, addressed by name to this server.
        /// </param>
        /// <returns>
        /// <see langword="true"/> when a seat is free or the letter belongs to a conversation that
        /// already holds one; <see langword="false"/> when every seat is taken.
        /// </returns>
        bool HasSeatFor(XmsgFrame letter);
    }
}
