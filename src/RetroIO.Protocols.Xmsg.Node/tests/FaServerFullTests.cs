//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using RetroIO.Protocols.Xmsg.ListRouting;
using RetroIO.Protocols.Xmsg.Ndfs;
using RetroIO.Protocols.Xmsg.Node.Seam;
using RetroIO.Protocols.Xmsg.Node.Services;
using RetroIO.Protocols.Xmsg.Servers.Fa;
using Xunit;

namespace RetroIO.Protocols.Xmsg.Node.Tests
{
    /// <summary>
    /// What our file server does when every one of its seats is taken: it answers as D100 did.
    /// </summary>
    /// <remarks>
    /// <para>
    /// MEASURED 2026-12-12 on a private D100 copy (RetroIO <c>CosmosSeatsLiveTests</c>): node 19999
    /// (0x4E1F) sent <c>*FA-SERVER</c> connect letters one at a time, each from a new port, and kept
    /// every conversation open. Letters 1 to 30 were confirmed (<c>07D2</c>). Letter 31 came back
    /// to its sender whole, with XRBUS (30, service points busy) written over the service byte
    /// (41), addressed to the asker's own system and port, frame flags 86 and role 60:
    /// </para>
    /// <code>
    /// sent     2113000E 0064 4E1F 001E 0022 901B  2100 86E4 0064 0000 4E1F 022F 0022  1B41 0012 ...
    /// returned 2113000E 4E1F 0064 001E 0022 901B  2100 8660 4E1F 022F 4E1F 022F 0022  1B1E 0012 ...
    /// </code>
    /// <para>
    /// So <c>*FA-SERVER</c> has 30 seats, and a letter that finds none is refused by XROUT, not
    /// left unanswered. Before this our server held 10 and stayed silent on the 11th.
    /// </para>
    /// </remarks>
    public sealed class FaServerFullTests : IDisposable
    {
        /// <summary>
        /// The 31st letter exactly as node 19999 sent it to D100.
        /// </summary>
        private const string Letter31 =
            "2113000E00644E1F001E0022901B210086E4006400004E1F022F00221B410012FF0A2A46412D534552564552FE044431303007E2000000026400A200FF00";

        /// <summary>
        /// D100's answer to it, byte for byte.
        /// </summary>
        private const string ReturnedByD100 =
            "2113000E4E1F0064001E0022901B210086604E1F022F4E1F022F00221B1E0012FF0A2A46412D534552564552FE044431303007E2000000026400A200FF00";

        /// <summary>
        /// The folder the server serves.
        /// </summary>
        private readonly string _folder;

        /// <summary>
        /// Makes the folder the server serves.
        /// </summary>
        public FaServerFullTests()
        {
            _folder = Path.Combine(Path.GetTempPath(), "fa-full-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_folder);
        }

        /// <summary>
        /// Removes the served folder.
        /// </summary>
        public void Dispose()
        {
            Directory.Delete(_folder, true);
        }

        /// <summary>
        /// Thirty letters are confirmed and the thirty-first comes back with XRBUS, as from D100.
        /// </summary>
        [Fact]
        public void TheLetterThatFindsNoSeat_ComesBackBusy_AsD100SentItBack()
        {
            XmsgNodeHost host = Host();
            byte[] template = Convert.FromHexString(Letter31);
            for (int i = 0; i < 30; i++)
            {
                XmsgFrame letter = XmsgFrame.Parse(template);
                letter.Header!.Flags1 = (ushort)i;
                letter.SubHeader!.SourcePort = (ushort)(0x0211 + i);
                IReadOnlyList<XmsgFrame> answer = host.ServerHost.Route(letter);
                Assert.Single(answer);
                byte[] body = answer[0].GetBodyBytes();
                Assert.Equal(0x07, body[0]);
                Assert.Equal(0xD2, body[1]);
            }

            IReadOnlyList<XmsgFrame> frames = host.ServerHost.Route(XmsgFrame.Parse(template));

            Assert.Single(frames);

            Assert.Equal(ReturnedByD100, Convert.ToHexString(frames[0].ToArray()));
        }

        /// <summary>
        /// Builds node 100 with our file server and a link to node 19999 whose count starts at 0,
        /// in step with the letters: each confirmation takes the letter's number, as D100's did, so
        /// the count stands at 0x001E when letter 31 comes, the number D100 used to return it.
        /// </summary>
        /// <returns>
        /// The node.
        /// </returns>
        private XmsgNodeHost Host()
        {
            RoutingTableEntry[] routes = { new RoutingTableEntry(19999, XroutConnectionType.Neighbour, 1, 1, 0) };
            XmsgNodeHost host = new XmsgNodeHost(new FakeLink("fake:full"), 100, routes, new StoreAt(0x0000));
            host.ServerHost.Register(new FaServer(new FaUserFolders(_folder)));
            return host;
        }

        /// <summary>
        /// A count store that always starts the link at one value.
        /// </summary>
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
