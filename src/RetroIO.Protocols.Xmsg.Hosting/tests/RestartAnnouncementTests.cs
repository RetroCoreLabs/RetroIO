//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.IO;
using RetroIO.Protocols.Xmsg.Hosting.FileSources;
using RetroIO.Protocols.Xmsg.Node;
using RetroIO.Protocols.Xmsg.Node.Services;
using Xunit;

namespace RetroIO.Protocols.Xmsg.Hosting.Tests
{
    /// <summary>
    /// What our count toward a machine becomes after our XMSG restart announcement, by the
    /// machine's answer.
    /// </summary>
    /// <remarks>
    /// MEASURED 2026-12-12 on a private D100 copy: after an INNAK (<c>21FE 0017 ... FFFF FFFD</c>)
    /// D100 kept expecting the count it had (LIST-SYSTEM receive 1; after a listing that ended at
    /// 0x0215 it dropped our 0x0000 in silence). After a 13h it counted from 0 with us. sintranx's
    /// measurement on SINTRAN L (nd-lang docs/measurements/xmsg-reachability-2026-12-07.md, rule): any
    /// completed exchange zeroes both counters.
    /// </remarks>
    public sealed class RestartAnnouncementTests
    {
        private const ushort Self = 19999;

        private const ushort Peer = 100;

        /// <summary>
        /// A 13h answer from the machine puts our count toward it to 0.
        /// </summary>
        [Fact]
        public void A_reachability_reply_puts_our_count_to_zero()
        {
            using TempFolder state = new TempFolder();
            XmsgServerHost host = NewHost(state, 0x0216);
            RestartAnnouncement announcement = new RestartAnnouncement(host, Peer);

            Assert.False(announcement.IsAnswered);
            announcement.OnFrame(XmsgFrame.Parse(Convert.FromHexString("211300134E1F0064FFFF00019055")));

            Assert.True(announcement.IsAnswered);
            Assert.Equal((ushort)0x0000, host.AllocateOriginatedFlags1(Peer));
        }

        /// <summary>
        /// An INNAK from the machine leaves our saved count as it was.
        /// </summary>
        [Fact]
        public void An_innak_keeps_our_saved_count()
        {
            using TempFolder state = new TempFolder();
            XmsgServerHost host = NewHost(state, 0x0216);
            RestartAnnouncement announcement = new RestartAnnouncement(host, Peer);

            announcement.OnFrame(XmsgFrame.Parse(Convert.FromHexString("21FE00174E1F0064FFFFFFFD8F69")));

            Assert.True(announcement.IsAnswered);
            Assert.Equal((ushort)0x0216, host.AllocateOriginatedFlags1(Peer));
        }

        /// <summary>
        /// Data, and answers from another machine, are not an answer to the announcement.
        /// </summary>
        [Fact]
        public void Other_frames_are_not_an_answer()
        {
            using TempFolder state = new TempFolder();
            XmsgServerHost host = NewHost(state, 0x0216);
            RestartAnnouncement announcement = new RestartAnnouncement(host, Peer);

            // An ACK from D100, and a 13h from node 102.
            announcement.OnFrame(XmsgFrame.Parse(Convert.FromHexString("211300034E1F0064021400028E50")));
            announcement.OnFrame(XmsgFrame.Parse(Convert.FromHexString("211300134E1F0066FFFF00019053")));

            Assert.False(announcement.IsAnswered);
            Assert.Equal((ushort)0x0216, host.AllocateOriginatedFlags1(Peer));
        }

        private static XmsgServerHost NewHost(TempFolder state, ushort saved)
        {
            FileResponderSequenceStore store = new FileResponderSequenceStore(Path.Combine(state.Path, "seq.state"));
            store.SaveNextFlags1(Peer, saved);
            XmsgServerHost host = new XmsgServerHost(Self, store);
            host.OpenLink(Peer);
            return host;
        }
    }
}
