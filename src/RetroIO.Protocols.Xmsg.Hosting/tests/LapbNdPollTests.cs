//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using RetroIO.Protocols.Xmsg.Hdlc;
using RetroIO.Protocols.Xmsg.Live;
using Xunit;

namespace RetroIO.Protocols.Xmsg.Hosting.Tests
{
    /// <summary>
    /// On an ND link, a supervisory frame with the poll bit set is not answered, as a real SINTRAN III does.
    /// </summary>
    /// <remarks>
    /// MEASURED 2026-12-08 on real SINTRAN III in nd100x (nd-lang docs/measurements/
    /// connect-to-sintranx-lane2-2026-12-08.md): sintranx's idle polls `09 11 00 c8` (133.273, 336.771) and
    /// `09 31 00 c8` (210.078) got no answer from the real side. Answering every one made RetroServer and
    /// sintranx answer each other's poll for ever, about 100 frames a second (retroserver-sintranx-2026-12-08.md
    /// section 2).
    /// </remarks>
    public sealed class LapbNdPollTests
    {
        [Fact]
        public void AnIdlePoll_FromTheOtherSide_IsNotAnswered()
        {
            LapbLayer layer = new LapbLayer(100);
            List<string> sent = new List<string>();
            layer.OnTransmit += body => sent.Add(Convert.ToHexString(body));

            // Link up the way the real side brought it up: our SABM, its UA (SINTRAN L, section 1).
            layer.Connect(0);
            layer.OnFrameReceived(new LapbFrame(Convert.FromHexString("017300C8")), 10);
            sent.Clear();

            // The other side's idle poll, byte for byte as sintranx sent it to the real SINTRAN at 133.273.
            layer.OnFrameReceived(new LapbFrame(Convert.FromHexString("091100C8")), 30_000);

            Assert.Empty(sent);
        }

        /// <summary>
        /// When an I-frame stays unacknowledged past T1, the same frame is sent again; no poll is sent.
        /// </summary>
        /// <remarks>
        /// MEASURED (NDInsight SINTRAN/XMSG/DOC/captures/FRMR-ON-INNAK-2026-08-08/frmr-on-innak.pcapng frames
        /// 365 and 381): D100 sends its unacknowledged N(S)=0 frame again byte for byte after about 2 s. A poll is
        /// useless: no real ND machine answers one.
        /// </remarks>
        [Fact]
        public void AnUnacknowledgedFrame_IsSentAgainAfterT1_NotPolled()
        {
            LapbLayer layer = new LapbLayer(100);
            List<string> sent = new List<string>();
            layer.OnTransmit += body => sent.Add(Convert.ToHexString(body));
            layer.Connect(0);
            layer.OnFrameReceived(new LapbFrame(Convert.FromHexString("017300C8")), 10);

            layer.SendInformation(Convert.FromHexString("21FE00174E1F"), 20);
            string first = sent[sent.Count - 1];
            sent.Clear();

            layer.Tick(20 + 3001);

            Assert.Single(sent);
            Assert.Equal(first, sent[0]);
        }
    }
}
