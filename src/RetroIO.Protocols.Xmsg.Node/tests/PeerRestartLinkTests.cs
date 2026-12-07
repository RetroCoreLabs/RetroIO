//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using RetroIO.Protocols.Xmsg.Node.Services;

using Xunit;

namespace RetroIO.Protocols.Xmsg.Node.Tests
{
    /// <summary>
    /// What a restart announcement from the peer does to a link this node opened itself.
    /// </summary>
    /// <remarks>
    /// Both ends of an HDLC line announce their restart when LAPB comes up. The COSMOS client opens its link to the
    /// node before the node has said anything (no seed learned); the node's announcement used to drop that link, and
    /// the client could then not send at all, because the node is a server and never speaks first (2026-12-07).
    /// </remarks>
    public sealed class PeerRestartLinkTests
    {
        /// <summary>
        /// A link opened by us that has heard nothing is kept and counts from 0 again.
        /// </summary>
        [Fact]
        public void PeerRestart_KeepsALinkWeOpened_AndZeroesIt()
        {
            XmsgServerHost host = new XmsgServerHost(19999);
            Assert.True(host.OpenLink(102));
            Assert.Equal(0x0000, host.AllocateOriginatedFlags1(102));
            Assert.NotEqual(0x0000, host.AllocateOriginatedFlags1(102));

            host.ResetSequence(102);

            Assert.False(host.OpenLink(102), "the link must still be there after the peer's restart");
            Assert.Equal(0x0000, host.AllocateOriginatedFlags1(102));
        }
    }
}
