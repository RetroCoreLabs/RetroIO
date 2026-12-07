//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.Text;
using RetroIO.Protocols.Xmsg;
using RetroIO.Protocols.Xmsg.Node.Services;
using RetroIO.Protocols.Xmsg.Node.Tad;
using RetroIO.Protocols.Xmsg.Servers.Tad;
using Xunit;


namespace RetroIO.Protocols.Xmsg.Node.Tests
{
    /// <summary>
    /// A terminal asker running inside a node lets the node build every frame and sends no
    /// acknowledgement of its own.
    /// </summary>
    /// <remarks>
    /// Inside a node the node keeps one frame counter per machine, and it acknowledges every datagram
    /// to a port it owns (Hosting ClientPortOwner remarks, measured on D100 2026-11-29). An asker with
    /// its own counter would repeat numbers the machine has already seen, and its own acknowledgement
    /// would be a second one.
    /// </remarks>
    public sealed class TadAskerInsideNodeTests
    {
        private const ushort Server = 19999;
        private const ushort Asker = 100;

        [Fact]
        public void InsideNode_TheNodeBuildsEveryFrame_AndNoAckIsSent()
        {
            int built;
            int acks;
            Run(insideNode: true, out built, out acks);

            Assert.True(built >= 2, "the connect letter and the session-setup go through the node; built " + built);
            Assert.Equal(0, acks);
        }

        [Fact]
        public void StandAlone_AcknowledgesTheHostsDataFrames()
        {
            int built;
            int acks;
            Run(insideNode: false, out built, out acks);

            Assert.Equal(0, built);
            Assert.True(acks > 0, "a stand-alone asker acknowledges what the host sends");
        }

        // Connects an asker to our own TAD server and walks the exchange until it goes quiet.
        private static void Run(bool insideNode, out int built, out int acks)
        {
            TadServer server = new TadServer(() => new DateTime(2026, 12, 7, 19, 0, 0));
            XmsgServerHost host = new XmsgServerHost(Server);
            host.Register(server);

            TadAskerSession asker = new TadAskerSession(Asker, Server, 0x0211, seed: 0x14, "D19999");
            int count = 0;
            if (insideNode)
            {
                // A stand-in for the node: the asker's frames are stamped by the asker node's own host.
                XmsgServerHost askerNode = new XmsgServerHost(Asker);
                Assert.True(askerNode.OpenLink(Server));
                asker.RunInsideNode((uint service, byte flags, byte role, ushort from, ushort to, byte[] payload) =>
                {
                    count++;
                    return askerNode.BuildDatagram(Server, Server, to, from, service, flags, role, payload, XmsgAnsweredFlags1.None);
                });
            }

            int ackCount = 0;
            Queue<XmsgFrame> toServer = new Queue<XmsgFrame>(asker.Start());
            for (int round = 0; round < 20 && toServer.Count > 0; round++)
            {
                XmsgFrame f = toServer.Dequeue();
                if (f.Header.Subtype != SintranPacketSubtype.Data)
                {
                    continue;
                }

                IReadOnlyList<XmsgFrame> replies = host.Route(f);
                for (int i = 0; i < replies.Count; i++)
                {
                    IReadOnlyList<XmsgFrame> answers = asker.OnReceive(replies[i]);
                    for (int j = 0; j < answers.Count; j++)
                    {
                        if (answers[j].Header.Subtype == SintranPacketSubtype.Ack)
                        {
                            ackCount++;
                        }

                        toServer.Enqueue(answers[j]);
                    }
                }

                if (toServer.Count == 0 && round == 0)
                {
                    // After the accept the asker sends its session-setup on its own.
                    break;
                }
            }

            built = count;
            acks = ackCount;
        }
    }
}
