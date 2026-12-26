//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

namespace RetroIO.Protocols.Xmsg.Node.Services
{
    /// <summary>
    /// A server that wants to know when a reachability exchange (19h, Flags 1 <c>FFFF</c>, and its
    /// answer) with a remote node has ended.
    /// </summary>
    /// <remarks>
    /// <para><b>Why</b></para>
    /// MEASURED on lane 2 (SINTRAN III VSX/500 L on nd100x; nd-lang
    /// <c>docs/measurements/xmsg-repeat-resend-2026-12-07.md</c>, section 4): a completed exchange
    /// while one of our datagrams waits for its ACK gives that datagram up at once and returns it to
    /// the sending port as XMTRE with XERNA; it is not resent. And a datagram that follows our own
    /// 19h goes out only after the answer (section 3, the run after a give-up).
    /// </remarks>
    public interface IXmsgExchangeAware
    {
        /// <summary>
        /// Called when our own reachability request (19h, Flags 1 <c>FFFF</c>) has gone to a remote
        /// node and its answer is not in yet. A datagram to that node sent from now on waits until
        /// <see cref="NotifyExchangeEnded"/> (lane 2, section 3: the datagram after its own 19h went
        /// out after the 13h).
        /// </summary>
        /// <param name="remoteNode">
        /// The node the request went to.
        /// </param>
        void NotifyExchangeStarted(ushort remoteNode);

        /// <summary>
        /// Called when a reachability exchange with a remote node has ended.
        /// </summary>
        /// <param name="remoteNode">
        /// The node the exchange was with.
        /// </param>
        /// <param name="completed">
        /// <c>true</c> when the exchange completed (the node's 19h answered by our 13h, or our 19h
        /// answered by its 13h), so both sides now count from 0; <c>false</c> when the node refused
        /// our 19h with an INNAK and kept its count.
        /// </param>
        void NotifyExchangeEnded(ushort remoteNode, bool completed);
    }
}
