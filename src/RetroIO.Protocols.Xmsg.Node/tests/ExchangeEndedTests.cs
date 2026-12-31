//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;

using RetroIO.Protocols.Xmsg;
using RetroIO.Protocols.Xmsg.Node.Services;

using Xunit;

namespace RetroIO.Protocols.Xmsg.Node.Tests
{
    /// <summary>
    /// The server host tells a server (<see cref="IXmsgExchangeAware"/>) when a reachability exchange
    /// with a node has ended, so a waiting secure message can be given up (SINTRAN L, measured) and a
    /// held send released.
    /// </summary>
    public sealed class ExchangeEndedTests
    {
        private const ushort Peer = 100;

        /// <summary>
        /// The peer's own 19h, answered by us, is a completed exchange.
        /// </summary>
        [Fact]
        public void Peers_reachability_request_is_a_completed_exchange()
        {
            XmsgServerHost host = new XmsgServerHost(19999);
            Watcher watcher = new Watcher(null);
            host.Register(watcher);

            host.ResetSequence(Peer);

            Assert.Equal("100:True", watcher.Ended);
        }

        /// <summary>
        /// A server's own 19h is marked as waiting for its answer when it is drained: the 13h then
        /// completes the exchange, and a second 13h changes nothing.
        /// </summary>
        [Fact]
        public void Servers_own_request_is_answered_by_the_13h()
        {
            XmsgServerHost host = new XmsgServerHost(19999);
            Watcher watcher = new Watcher(XmsgFrameBuilder.ReachabilityRequest(Peer, 19999, 0x00));
            host.Register(watcher);

            Assert.False(host.OnReachabilityReply(Peer));
            Assert.Single(host.DrainPending());
            Assert.True(host.OnReachabilityReply(Peer));
            Assert.Equal("100:True", watcher.Ended);
            Assert.False(host.OnReachabilityReply(Peer));
        }

        /// <summary>
        /// An INNAK to the server's own 19h ends the exchange as refused.
        /// </summary>
        [Fact]
        public void Servers_own_request_refused_with_INNAK()
        {
            XmsgServerHost host = new XmsgServerHost(19999);
            Watcher watcher = new Watcher(XmsgFrameBuilder.ReachabilityRequest(Peer, 19999, 0x00));
            host.Register(watcher);

            host.DrainPending();
            Assert.True(host.OnInitializationNak(Peer));
            Assert.Equal("100:False", watcher.Ended);
        }

        /// <summary>
        /// A server that records the exchange notifications and drains one frame once.
        /// </summary>
        private sealed class Watcher : IXmsgServer, IXmsgExchangeAware
        {
            private XmsgFrame? _toDrain;

            public Watcher(XmsgFrame? toDrain)
            {
                _toDrain = toDrain;
            }

            public string Ended { get; private set; } = string.Empty;

            public string Name => "*WATCH";

            public int LogicalPort => 4;

            public ushort WirePort => 0x0401;

            public int SessionCount => 0;

            public int SessionCapacity => 1;

            public bool AdvancesOutputOnAck => false;

            public IReadOnlyList<XmsgFrame> Handle(XmsgFrame incoming, IXmsgServerTransport transport)
            {
                return Array.Empty<XmsgFrame>();
            }

            public IReadOnlyList<XmsgFrame> DrainPending(IXmsgServerTransport transport)
            {
                if (_toDrain == null)
                {
                    return Array.Empty<XmsgFrame>();
                }

                XmsgFrame frame = _toDrain;
                _toDrain = null;
                return new XmsgFrame[] { frame };
            }

            public void NotifyAck(ushort remoteNode, ushort flags1)
            {
            }

            public bool OwnsPort(ushort port)
            {
                return false;
            }

            public void NotifyExchangeStarted(ushort remoteNode)
            {
            }

            public void NotifyExchangeEnded(ushort remoteNode, bool completed)
            {
                Ended = remoteNode + ":" + completed;
            }
        }
    }
}
