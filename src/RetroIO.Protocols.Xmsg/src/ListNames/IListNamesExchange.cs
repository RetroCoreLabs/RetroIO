//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;

namespace RetroIO.Protocols.Xmsg.ListNames
{
    /// <summary>
    /// The link a <see cref="ListNamesClient"/> walk runs over: it hands out the asker's Flags 1
    /// numbers, sends one request datagram and waits for the matching reply.
    /// </summary>
    /// <remarks>
    /// The secure ACKs in both directions belong to the link, not to the walk: every request and
    /// every reply of the captured walk is ACKed as for any other datagram.
    /// </remarks>
    public interface IListNamesExchange
    {
        /// <summary>
        /// Returns the asker's next outgoing Flags 1 number and advances it.
        /// </summary>
        /// <returns>
        /// The Flags 1 for the next request.
        /// </returns>
        ushort NextFlags1();

        /// <summary>
        /// Sends one request datagram and waits for the reply to it.
        /// </summary>
        /// <param name="request">
        /// The whole request datagram from byte 0.
        /// </param>
        /// <param name="timeout">
        /// How long to wait for the reply.
        /// </param>
        /// <param name="reply">
        /// When this method returns <c>true</c>, the reply datagram; otherwise <c>null</c>.
        /// </param>
        /// <returns>
        /// <c>true</c> when a reply arrived in time; <c>false</c> on timeout.
        /// </returns>
        bool TryExchange(byte[] request, TimeSpan timeout, out XmsgFrame? reply);

        /// <summary>
        /// Gets whether the last <see cref="TryExchange"/> that returned <c>false</c> did so because
        /// the request was handed back undelivered, not because the wait ran out.
        /// </summary>
        /// <remarks>
        /// A request is handed back when the peer completes a reachability exchange (its 19h, our
        /// 13h) while the request still waits for its answer. MEASURED 2026-12-12 on a freshly
        /// booted D100 copy: D100 refused our restart announcement (INNAK), dropped our first
        /// request without an ACK and sent a 19h echoing its Flags 1; after our 13h both sides
        /// count from 0 and the dropped request is never answered. sintranx's measurement on SINTRAN L
        /// of 2026-12-07 (nd-lang docs/measurements/xmsg-repeat-resend-2026-12-07.md section 4)
        /// shows SINTRAN doing the same to its own waiting datagram: an exchange completing during
        /// the wait returns it to the program at once (XMTRE, XERNA -25), and it is not resent.
        /// </remarks>
        bool LastRequestReturned { get; }
    }
}
