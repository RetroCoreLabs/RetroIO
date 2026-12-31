//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using RetroIO.Protocols.Xmsg;
using RetroIO.Protocols.Xmsg.Api;

using Xunit;

namespace RetroIO.Protocols.Xmsg.Api.Tests
{
    /// <summary>
    /// The hashed sender a receive gives (RPORT, the A register of XFRCV) is what real SINTRAN gives.
    /// </summary>
    /// <remarks>
    /// Real SINTRAN III VSX/500 L on nd100x, 2026-12-06 (nd-lang docs/measurements/xmsg-remote-hdlc-2026-12-06.md
    /// sections 4 and 5, and xmsg-remote-hdlc-2-2026-12-06.md sections 2 and 3). Each value is (system shifted left
    /// 11) XOR the sender's port word, in 16 bits, as the carved XMSG kernel L03 MFRCV computes it.
    /// </remarks>
    public sealed class XmsgHashedSenderTests
    {
        /// <summary>
        /// A message from each measured sender gives the hashed value SINTRAN L gave.
        /// </summary>
        /// <param name="system">
        /// The sender's system number.
        /// </param>
        /// <param name="portWord">
        /// The sender's port word.
        /// </param>
        /// <param name="hashed">
        /// The value SINTRAN L's XFRCV gave in A.
        /// </param>
        [Theory]
        [InlineData(901, 0x00DD, 0x28DD)] // 024335B
        [InlineData(901, 0x00BB, 0x28BB)] // 024273B
        [InlineData(901, 0x0123, 0x2923)] // 024443B
        [InlineData(100, 0x03E1, 0x23E1)] // 021741B
        public void Receive_GivesTheHashedSender_LaneTwoGave(int system, int portWord, int hashed)
        {
            XmsgKernel kernel = new XmsgKernel(100, 0x1111, null);
            XmsgPortNumber port;
            kernel.OpenPort(out port);
            XmsgMagicNumber mine;
            kernel.ConvertPortToMagic(port, out mine);

            XmsgMagicNumber sender = new XmsgMagicNumber(((uint)system << 16) | (uint)portWord);
            kernel.Deliver(mine, sender, new byte[] { 1, 2 }, XmsgSendFlags.None);

            XmsgReceiveResult received = kernel.Receive(port, XmsgWaitOptions.None);
            Assert.True(received.Received);
            Assert.Equal(hashed, received.RemotePort.Value);
        }
    }
}
