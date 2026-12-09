//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;

using RetroIO.Protocols.Xmsg.Node.Seam;
using RetroIO.Protocols.Xmsg.Plugins.Server;

using Xunit;

namespace RetroIO.Protocols.Xmsg.Plugins.Tests
{
    /// <summary>
    /// The rule for several links to one peer (<see cref="MultiPathLink"/>): send on one link at a
    /// time, the first that is up, kept until it goes down; take frames from every link; move the
    /// frames still waiting for a link that closes to the next one that is up.
    /// </summary>
    public sealed class MultiPathLinkTests
    {
        /// <summary>
        /// Frames go on the first link that is up, and stay there when an earlier link comes up later.
        /// </summary>
        [Fact]
        public void Sends_OnTheFirstLinkUp_AndStaysThere_WhenAnEarlierOneComesUp()
        {
            using MultiPathLink paths = new MultiPathLink("peer", 2);
            FakeLink first = new FakeLink("first");
            FakeLink second = new FakeLink("second");
            int a = paths.AddPath("first", false, null);
            int b = paths.AddPath("second", false, null);
            paths.Attach(a, first);
            paths.Attach(b, second);

            Assert.False(paths.SendData(new byte[] { 1 }), "no link up: nothing can go");

            second.Status = LinkStatus.Active;
            Assert.True(paths.SendData(new byte[] { 2 }));
            Assert.Single(second.Sent);

            // The first link comes up: frames keep going on the second, never split over two.
            first.Status = LinkStatus.Active;
            Assert.True(paths.SendData(new byte[] { 3 }));
            Assert.Empty(first.Sent);
            Assert.Equal(2, second.Sent.Count);
            Assert.Equal("second", paths.SendingPathName);
        }

        /// <summary>
        /// When the sending link goes down, the next frame goes on the other link that is up.
        /// </summary>
        [Fact]
        public void SendingLinkGoesDown_NextFrameGoesOnTheOtherLink()
        {
            using MultiPathLink paths = new MultiPathLink("peer", 2);
            FakeLink first = new FakeLink("first") { Status = LinkStatus.Active };
            FakeLink second = new FakeLink("second") { Status = LinkStatus.Active };
            paths.Attach(paths.AddPath("first", false, null), first);
            paths.Attach(paths.AddPath("second", false, null), second);

            paths.SendData(new byte[] { 1 });
            Assert.Single(first.Sent);

            first.Status = LinkStatus.Error;
            Assert.True(paths.SendData(new byte[] { 2 }));
            Assert.Single(first.Sent);
            Assert.Single(second.Sent);
            Assert.Equal(2, second.Sent[0][0]);
        }

        /// <summary>
        /// The extra test of a path (Ethernet: the hub connection) counts as part of being up.
        /// </summary>
        [Fact]
        public void PathWhoseExtraTestFails_IsNotUsed()
        {
            using MultiPathLink paths = new MultiPathLink("peer", 2);
            bool hubConnected = false;
            FakeLink first = new FakeLink("first") { Status = LinkStatus.Active };
            FakeLink second = new FakeLink("second") { Status = LinkStatus.Active };
            paths.Attach(paths.AddPath("first", false, () => hubConnected), first);
            paths.Attach(paths.AddPath("second", false, null), second);

            paths.SendData(new byte[] { 1 });
            Assert.Empty(first.Sent);
            Assert.Single(second.Sent);
        }

        /// <summary>
        /// A link sent on from its own loop gets its frames from the queue, and when its line closes
        /// the frames still waiting move to the next link that is up.
        /// </summary>
        [Fact]
        public void QueuedFrames_OfALineThatCloses_MoveToTheNextLinkUp()
        {
            using MultiPathLink paths = new MultiPathLink("peer", 2);
            FakeLink line = new FakeLink("line") { Status = LinkStatus.Active };
            FakeLink other = new FakeLink("other") { Status = LinkStatus.Active };
            int a = paths.AddPath("line", true, null);
            int b = paths.AddPath("other", false, null);
            paths.Attach(a, line);
            paths.Attach(b, other);

            paths.SendData(new byte[] { 1, 1 });
            Assert.Empty(line.Sent);
            Assert.Equal(1, paths.QueuedFrames(a));
            Assert.Equal(1, paths.SendQueued(a));
            Assert.Single(line.Sent);
            Assert.Equal(new byte[] { 1, 1 }, line.Sent[0]);

            paths.SendData(new byte[] { 2 });
            paths.SendData(new byte[] { 3 });
            line.Status = LinkStatus.Error;
            paths.Detach(a);

            Assert.Equal(0, paths.QueuedFrames(a));
            Assert.Equal(2, other.Sent.Count);
            Assert.Equal(2, other.Sent[0][0]);
            Assert.Equal(3, other.Sent[1][0]);
        }

        /// <summary>
        /// Frames arriving on every link go up to the node, whichever link is sending.
        /// </summary>
        [Fact]
        public void FramesFromEveryLink_GoUp()
        {
            using MultiPathLink paths = new MultiPathLink("peer", 2);
            FakeLink first = new FakeLink("first") { Status = LinkStatus.Active };
            FakeLink second = new FakeLink("second") { Status = LinkStatus.Active };
            paths.Attach(paths.AddPath("first", false, null), first);
            paths.Attach(paths.AddPath("second", true, null), second);
            List<byte> seen = new List<byte>();
            paths.PayloadReceived += (link, payload, length) =>
            {
                Assert.Same(paths, link);
                seen.Add(payload[0]);
            };

            first.Deliver(new byte[] { 7 });
            second.Deliver(new byte[] { 8 });
            Assert.Equal(new byte[] { 7, 8 }, seen.ToArray());
            Assert.Equal(LinkStatus.Active, paths.Status);
        }

        /// <summary>
        /// Each path counts the frames its line took for sending (directly or from the queue) and the
        /// frames that came up from it; the TAD terminal's <c>xmsg</c> command shows these counts.
        /// </summary>
        [Fact]
        public void EachPath_CountsTheFramesItCarried()
        {
            using MultiPathLink paths = new MultiPathLink("peer", 2);
            FakeLink direct = new FakeLink("direct") { Status = LinkStatus.Active };
            FakeLink queued = new FakeLink("queued");
            int a = paths.AddPath("direct", XmsgLinkKind.Ethernet, false, null);
            int b = paths.AddPath("queued", XmsgLinkKind.HdlcTcp, true, null);
            paths.Attach(a, direct);
            paths.Attach(b, queued);

            paths.SendData(new byte[] { 1 });
            paths.SendData(new byte[] { 2 });
            direct.Deliver(new byte[] { 3 });

            // The direct path goes down: the next frame is queued for the line's own loop, counted
            // only when the loop hands it to the line.
            direct.Status = LinkStatus.Error;
            queued.Status = LinkStatus.Active;
            paths.SendData(new byte[] { 4 });
            Assert.Equal(0, paths.DescribePaths()[b].FramesSent);
            paths.SendQueued(b);
            queued.Deliver(new byte[] { 5 });
            queued.Deliver(new byte[] { 6 });

            MultiPathCounters[] counters = paths.DescribePaths();
            Assert.Equal(2, counters.Length);
            Assert.Equal(XmsgLinkKind.Ethernet, counters[a].Kind);
            Assert.False(counters[a].Up);
            Assert.Equal(2, counters[a].FramesSent);
            Assert.Equal(1, counters[a].FramesReceived);
            Assert.Equal(XmsgLinkKind.HdlcTcp, counters[b].Kind);
            Assert.True(counters[b].Up);
            Assert.Equal(1, counters[b].FramesSent);
            Assert.Equal(2, counters[b].FramesReceived);
            Assert.Same(queued, counters[b].Link);
        }

        /// <summary>
        /// A link taken off its path delivers nothing more.
        /// </summary>
        [Fact]
        public void DetachedLink_DeliversNothing()
        {
            using MultiPathLink paths = new MultiPathLink("peer", 1);
            FakeLink line = new FakeLink("line") { Status = LinkStatus.Active };
            int a = paths.AddPath("line", true, null);
            paths.Attach(a, line);
            int seen = 0;
            paths.PayloadReceived += (link, payload, length) => seen++;
            paths.Detach(a);
            line.Deliver(new byte[] { 1 });
            Assert.Equal(0, seen);
            Assert.Equal(LinkStatus.Starting, paths.Status);
        }

        /// <summary>
        /// A line that hangs up and calls again gets its old path back, so the peer never runs out of paths.
        /// </summary>
        [Fact]
        public void ALineThatCallsAgain_GetsItsOldPathBack()
        {
            using MultiPathLink paths = new MultiPathLink("peer", 1);
            int first = paths.ClaimPath("call 1", XmsgLinkKind.HdlcTcp, false);
            paths.Attach(first, new FakeLink("call 1") { Status = LinkStatus.Active });
            Assert.True(paths.HasAttached(XmsgLinkKind.HdlcTcp));
            Assert.False(paths.HasAttached(XmsgLinkKind.Ethernet));

            // Full while the first call is on.
            Assert.Throws<InvalidOperationException>(() => paths.ClaimPath("call 2", XmsgLinkKind.HdlcTcp, false));

            paths.Detach(first);
            Assert.False(paths.HasAttached(XmsgLinkKind.HdlcTcp));

            int again = paths.ClaimPath("call 2", XmsgLinkKind.HdlcTcp, false);
            Assert.Equal(first, again);
            FakeLink second = new FakeLink("call 2") { Status = LinkStatus.Active };
            paths.Attach(again, second);
            Assert.True(paths.SendData(new byte[] { 7 }));
            Assert.Single(second.Sent);
            Assert.Equal("call 2", paths.SendingPathName);
        }

        /// <summary>
        /// A free path of another kind is not taken: each kind keeps its own slots.
        /// </summary>
        [Fact]
        public void AFreePathOfAnotherKind_IsNotTaken()
        {
            using MultiPathLink paths = new MultiPathLink("peer", 2);
            int serial = paths.ClaimPath("serial", XmsgLinkKind.HdlcSerial, false);
            int tcp = paths.ClaimPath("tcp", XmsgLinkKind.HdlcTcp, false);
            Assert.NotEqual(serial, tcp);
        }

        /// <summary>
        /// A stand-in link whose status the test sets and whose sends it records.
        /// </summary>
        private sealed class FakeLink : ILink
        {
            public FakeLink(string name)
            {
                Name = name;
            }

            public event LinkPayloadReceived? PayloadReceived;

            public event LinkStatusChanged? StatusChanged;

            public string Name { get; }

            public LinkStatus Status { get; set; } = LinkStatus.Starting;

            public List<byte[]> Sent { get; } = new List<byte[]>();

            public bool Start()
            {
                return true;
            }

            public void Stop()
            {
                StatusChanged?.Invoke(this, Status, LinkStatus.Stopped, "stopped");
            }

            public bool SendData(ReadOnlySpan<byte> payload)
            {
                if (Status != LinkStatus.Active)
                {
                    return false;
                }

                Sent.Add(payload.ToArray());
                return true;
            }

            public void Deliver(byte[] payload)
            {
                PayloadReceived?.Invoke(this, payload, payload.Length);
            }

            public void Dispose()
            {
            }
        }
    }
}
