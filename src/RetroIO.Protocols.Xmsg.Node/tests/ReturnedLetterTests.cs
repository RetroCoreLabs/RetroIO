//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using RetroIO.Protocols.Xmsg.ListRouting;
using RetroIO.Protocols.Xmsg.Node.Seam;
using RetroIO.Protocols.Xmsg.Node.Services;
using Xunit;

namespace RetroIO.Protocols.Xmsg.Node.Tests
{
    /// <summary>
    /// A letter to a name this node does not have goes back to its sender, as D100's XROUT sent
    /// ours back on 2026-12-01.
    /// </summary>
    public sealed class ReturnedLetterTests
    {
        private const string ReturnedByD100 =
            "2113000E4E1F0064000D0022902C210086604E1F02124E1F021200221B020012FF0A2A46412D534552564552FE044431303007E2000000026400A200FF00";

        // Our letter that D100 sent back: same body with the XSLET service byte 41.
        private const string Letter =
            "2113000E00644E1F000100229038210086E4006400004E1F021200221B410012FF0A2A46412D534552564552FE044431303007E2000000026400A200FF00";

        [Fact]
        public void ALetterToAnUnknownName_ComesBackByteForByteAsD100SentItBack()
        {
            XmsgNodeHost host = Host();

            IReadOnlyList<XmsgFrame> frames = host.ServerHost.Route(XmsgFrame.Parse(Convert.FromHexString(Letter)));

            Assert.Single(frames);
            Assert.Equal(ReturnedByD100, Convert.ToHexString(frames[0].ToArray()));
        }

        [Fact]
        public void ALetterWithNoSenderPort_IsNotSentBack()
        {
            XmsgNodeHost host = Host();
            XmsgFrame letter = XmsgFrame.Parse(Convert.FromHexString(Letter));
            letter.SubHeader!.SourcePort = 0;

            // Nobody to send it back to.
            Assert.Empty(host.ServerHost.Route(letter));
        }

        private static XmsgNodeHost Host()
        {
            RoutingTableEntry[] routes = { new RoutingTableEntry(19999, XroutConnectionType.Neighbour, 1, 1, 0) };
            return new XmsgNodeHost(new FakeLink("fake:letter"), 100, routes, new StoreAt(0x000D));
        }

        private sealed class StoreAt : IResponderSequenceStore
        {
            private readonly ushort _next;

            public StoreAt(ushort next)
            {
                _next = next;
            }

            public ushort LoadNextFlags1(ushort remoteNode)
            {
                return _next;
            }

            public void SaveNextFlags1(ushort remoteNode, ushort nextFlags1)
            {
            }
        }
    }
}
