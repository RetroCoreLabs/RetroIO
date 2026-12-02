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
    /// The session ports the node hands out.
    /// </summary>
    public sealed class SessionPortTests
    {
        [Fact]
        public void APortAServerOwns_IsNotHandedOut()
        {
            XmsgServerHost ports = Host();
            ports.Register(new OwnerOf(0x0211));

            Assert.Equal((ushort)0x0212, ports.AllocateSessionPort());
        }

        [Fact]
        public void TheWrapRound_LeavesOutXroutsPort()
        {
            XmsgServerHost ports = Host();
            for (int i = 0x0211; i <= ushort.MaxValue; i++)
            {
                ports.AllocateSessionPort();
            }

            Assert.Equal((ushort)1, ports.AllocateSessionPort());
        }

        private static XmsgServerHost Host()
        {
            RoutingTableEntry[] routes = { new RoutingTableEntry(100, XroutConnectionType.Neighbour, 1, 1, 0) };
            return new XmsgNodeHost(new FakeLink("fake:ports"), 102, routes, new NullResponderSequenceStore()).ServerHost;
        }

        private sealed class OwnerOf : IXmsgServer
        {
            private readonly ushort _port;

            public OwnerOf(ushort port)
            {
                _port = port;
            }

            public string Name => "*OWNER";

            public int LogicalPort => 4;

            public ushort WirePort => _port;

            public int SessionCount => 0;

            public int SessionCapacity => 1;

            public IReadOnlyList<XmsgFrame> Handle(XmsgFrame incoming, IXmsgServerTransport transport)
            {
                return Array.Empty<XmsgFrame>();
            }

            public bool AdvancesOutputOnAck => false;

            public IReadOnlyList<XmsgFrame> DrainPending(IXmsgServerTransport transport)
            {
                return Array.Empty<XmsgFrame>();
            }

            public void NotifyAck(ushort remoteNode, ushort flags1)
            {
            }

            public bool OwnsPort(ushort port)
            {
                return port == _port;
            }
        }
    }
}
