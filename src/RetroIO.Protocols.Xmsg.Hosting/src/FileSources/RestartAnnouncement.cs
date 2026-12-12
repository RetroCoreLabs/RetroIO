//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using RetroIO.Protocols.Xmsg.Node.Services;

namespace RetroIO.Protocols.Xmsg.Hosting.FileSources
{
    /// <summary>
    /// Waits for the machine's answer to our XMSG restart announcement (a reachability request,
    /// 19h, Flags 1 <c>FFFF</c>) and sets our count toward it from that answer.
    /// </summary>
    /// <remarks>
    /// <para><b>The rule</b></para>
    /// A 13h (reachability reply) completes the exchange: both sides count from 0, so our count
    /// toward the machine goes to 0. An INNAK (subtype 17h, <c>21FE 0017 ... FFFF FFFD</c>) is a
    /// refusal: the machine keeps the count it expects from us, so ours stays as saved.
    /// <para><b>Why</b></para>
    /// MEASURED 2026-12-12 on a private D100 copy. The link used to set our count to 0 the moment
    /// it SENT the announcement. When D100 answered INNAK it kept its own count: LIST-SYSTEM read
    /// receive 1 afterwards, and after a listing that ended at 0x0215 it dropped our next 0x0000 in
    /// silence (BUGS.md, D100 refuses our restart announcement). When it answered 13h it counted
    /// from 0 with us. sintranx measured the same on lane 2 (nd-lang
    /// docs/measurements/xmsg-reachability-2026-12-07.md): any completed exchange zeroes both
    /// counters, and lane 2's first datagram after its own 19h goes out only after the 13h.
    /// <para><b>Still open</b></para>
    /// When SINTRAN answers INNAK instead of 13h, and what a node with no saved count is meant to
    /// do after one, is not measured (asked of sintranx, 2026-12-12).
    /// </remarks>
    internal sealed class RestartAnnouncement
    {
        private readonly XmsgServerHost _host;
        private readonly ushort _peer;
        private bool _answered;

        /// <summary>
        /// Initialises the wait for an announcement already sent.
        /// </summary>
        /// <param name="host">
        /// The node's server host, which owns our count toward the machine.
        /// </param>
        /// <param name="peer">
        /// The machine the announcement went to.
        /// </param>
        public RestartAnnouncement(XmsgServerHost host, ushort peer)
        {
            _host = host ?? throw new ArgumentNullException(nameof(host));
            _peer = peer;
        }

        /// <summary>
        /// Gets whether the machine has answered, with a 13h or an INNAK. No datagram of ours may
        /// take a Flags 1 before then, or it would carry a count the answer then changes.
        /// </summary>
        public bool IsAnswered
        {
            get { return _answered; }
        }

        /// <summary>
        /// Looks at one received frame; a 13h or an INNAK from the machine is the answer.
        /// </summary>
        /// <param name="frame">
        /// A frame received on the link.
        /// </param>
        public void OnFrame(XmsgFrame frame)
        {
            if (_answered || frame == null || frame.Header.SourceNode != _peer)
            {
                return;
            }

            if (frame.Header.Subtype == SintranPacketSubtype.ReachabilityReply)
            {
                _answered = true;
                _host.ResetSequenceKeepingLink(_peer);
                return;
            }

            if (frame.Header.Subtype == SintranPacketSubtype.InitializationNak)
            {
                // Refused: the machine still expects the count it had, so ours is kept.
                _answered = true;
                _host.Log?.Invoke("[seq] node " + _peer + ": restart announcement REFUSED (INNAK); our count is kept");
            }
        }
    }
}
