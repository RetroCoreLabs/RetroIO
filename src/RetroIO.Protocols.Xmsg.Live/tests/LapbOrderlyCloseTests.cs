//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Collections.Generic;

using RetroIO.Protocols.Xmsg.Live;

using Xunit;

using static RetroIO.Protocols.Xmsg.Live.Tests.LapbTestKit;

namespace RetroIO.Protocols.Xmsg.Live.Tests
{
    /// <summary>
    /// The orderly close: the DISC waits until the peer has acknowledged every I frame we sent, or
    /// until a time limit runs out, and the layer says which of the two it was.
    /// </summary>
    /// <remarks>
    /// Measured 2026-12-13 on a D100 copy (RetroIO BUGS, XMSG error 27): our close sent the DISC
    /// 2 ms after our last two I frames, before D100 had acknowledged them, and D100's XMSG died at
    /// the next link kill with one receive buffer still counted. A SINTRAN XMSG link never sends a
    /// DISC of its own and drops one it receives in RUN (NDInsight
    /// SINTRAN/XMSG/DOC/HDLC-LINK-BRINGUP-STATES-2026-11-10.md); what it does need is a link with no
    /// frame left half way. The clock here is the injected one; nothing sleeps.
    /// </remarks>
    public sealed class LapbOrderlyCloseTests
    {
        /// <summary>
        /// With two I frames outstanding the DISC is held; the peer's RR for both releases it.
        /// </summary>
        [Fact]
        public void DisconnectWhenAcknowledged_HoldsTheDisc_UntilThePeerAcknowledgesEveryIFrame()
        {
            List<byte[]> sent = new List<byte[]>();
            LapbLayer link = NewConnected(102, sent, null);
            link.SendInformation(new byte[] { 0x21, 0x13 }, currentTicks: 0);
            link.SendInformation(new byte[] { 0x21, 0x14 }, currentTicks: 0);
            sent.Clear();

            link.DisconnectWhenAcknowledged(currentTicks: 10, limit: 2000);
            link.Tick(20);

            Assert.Equal(LapbLayerState.Connected, link.State);
            Assert.Empty(sent);   // no DISC while the peer still owes us an acknowledgement

            Deliver(link, 0x09, 0x21, Node100Hi, Node100Lo);   // RR N(R)=1: one of two
            link.Tick(30);
            Assert.Equal(LapbLayerState.Connected, link.State);
            Assert.Empty(sent);

            Deliver(link, 0x09, 0x41, Node100Hi, Node100Lo);   // RR N(R)=2: both
            link.Tick(40);

            Assert.Equal(LapbLayerState.DiscSent, link.State);
            Assert.False(link.DisconnectWaitRanOut);
            Assert.Single(sent);
            Assert.Equal(0x53, sent[0][1]);   // DISC P=1
        }

        /// <summary>
        /// A peer that never acknowledges does not hold the close for ever: at the limit the DISC
        /// goes and the layer says the wait ran out.
        /// </summary>
        [Fact]
        public void DisconnectWhenAcknowledged_SendsTheDiscAtTheLimit_AndSaysTheWaitRanOut()
        {
            List<byte[]> sent = new List<byte[]>();
            LapbLayer link = NewConnected(102, sent, null);
            link.SendInformation(new byte[] { 0x21, 0x13 }, currentTicks: 0);
            sent.Clear();

            link.DisconnectWhenAcknowledged(currentTicks: 0, limit: 2000);
            link.Tick(1999);
            Assert.Equal(LapbLayerState.Connected, link.State);
            Assert.Equal(1, link.OutstandingAtDisconnect);

            link.Tick(2000);

            Assert.Equal(LapbLayerState.DiscSent, link.State);
            Assert.True(link.DisconnectWaitRanOut);
            Assert.Equal(1, link.OutstandingAtDisconnect);
            Assert.Equal(0x53, sent[sent.Count - 1][1]);
        }

        /// <summary>
        /// Nothing outstanding: the DISC goes at once, and a UA completes the close.
        /// </summary>
        [Fact]
        public void DisconnectWhenAcknowledged_WithNothingOutstanding_SendsTheDiscAtOnce_AndTheUaEndsIt()
        {
            List<byte[]> sent = new List<byte[]>();
            LapbLayer link = NewConnected(102, sent, null);
            sent.Clear();

            link.DisconnectWhenAcknowledged(currentTicks: 0, limit: 2000);

            Assert.Equal(LapbLayerState.DiscSent, link.State);
            Assert.Single(sent);
            Assert.Equal(0x53, sent[0][1]);

            Deliver(link, 0x01, 0x73, Node100Hi, Node100Lo);   // UA F=1
            Assert.Equal(LapbLayerState.Disconnected, link.State);
            Assert.False(link.DisconnectWaitRanOut);
            Assert.Equal(0, link.OutstandingAtDisconnect);
        }
    }
}
