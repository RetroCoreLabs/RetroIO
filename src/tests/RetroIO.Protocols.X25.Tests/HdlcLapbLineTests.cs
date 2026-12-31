//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using RetroIO.Protocols.Link.Lines;

namespace RetroIO.Protocols.X25.Tests
{
    /// <summary>
    /// The one framing-and-LAPB line in RetroIO.Protocols.Link that the runtime and the switch are to share
    /// (the one-path plan of 2026-12-03, finished 2026-12-05; what it settled is in the RetroIO.Protocols.Link README).
    /// </summary>
    /// <remarks>
    /// These tests were written before the class existed; their first run failed to build because
    /// HdlcLapbLine and HdlcLapbLineOptions did not exist yet.
    /// </remarks>
    [TestFixture]
    public sealed class HdlcLapbLineTests
    {
        /// <summary>
        /// Two lines wired back to back, one DCE that starts the link and one DTE that waits: the link
        /// comes up on both, and a packet sent on one arrives whole on the other.
        /// </summary>
        [Test]
        public void TwoLinesBackToBack_ComeUp_AndAPacketCrosses()
        {
            HdlcLapbLine? dte = null;
            HdlcLapbLine dce = new HdlcLapbLine(NullLogger.Instance, "dce",
                new HdlcLapbLineOptions(HdlcLapbLineRole.Dce, true) { EscapeControlOctets = true },
                bytes => { dte!.Feed(bytes, bytes.Length); return true; });
            dte = new HdlcLapbLine(NullLogger.Instance, "dte",
                new HdlcLapbLineOptions(HdlcLapbLineRole.Dte, false) { EscapeControlOctets = false },
                bytes => { dce.Feed(bytes, bytes.Length); return true; });

            List<byte[]> atDte = new List<byte[]>();
            dte.PacketReceived += (s, p) => atDte.Add(p);

            dte.Start();
            dce.Start();

            Assert.That(dce.IsUp, Is.True, "the DCE sent SABM and the DTE answered UA");
            Assert.That(dte.IsUp, Is.True);

            byte[] packet = { 0x10, 0x01, 0x00, 0x01, 0x02, 0x03 };
            Assert.That(dce.SendPacket(packet), Is.True);
            Assert.That(atDte.Count, Is.EqualTo(1));
            Assert.That(atDte[0], Is.EqualTo(packet));
            dce.Dispose();
            dte.Dispose();
        }

        /// <summary>
        /// The escaping setting decides what goes on the wire: with it on, an octet below 0x20 in the
        /// data is sent as 0x7D followed by the octet XOR 0x20; with it off, the octet goes out as it is.
        /// The flag 0x7E and the escape 0x7D are escaped either way.
        /// </summary>
        [TestCase(true)]
        [TestCase(false)]
        public void Escaping_FollowsTheSetting(bool escapeControlOctets)
        {
            HdlcLapbLine? far = null;
            List<byte[]> written = new List<byte[]>();
            HdlcLapbLine near = new HdlcLapbLine(NullLogger.Instance, "near",
                new HdlcLapbLineOptions(HdlcLapbLineRole.Dce, true) { EscapeControlOctets = escapeControlOctets },
                bytes => { written.Add(bytes); far!.Feed(bytes, bytes.Length); return true; });
            far = new HdlcLapbLine(NullLogger.Instance, "far",
                new HdlcLapbLineOptions(HdlcLapbLineRole.Dte, false) { EscapeControlOctets = true },
                bytes => { near.Feed(bytes, bytes.Length); return true; });
            far.Start();
            near.Start();
            written.Clear();

            // 0x11 is a control octet (XON), 0x7E the flag.
            Assert.That(near.SendPacket(new byte[] { 0x10, 0x01, 0x00, 0x11, 0x7E }), Is.True);

            byte[] frame = written[0];
            Assert.That(Contains(frame, new byte[] { 0x7D, 0x5E }), Is.True, "the flag is always escaped");
            Assert.That(Contains(frame, new byte[] { 0x7D, 0x31 }), Is.EqualTo(escapeControlOctets), "0x11 escaped only when the setting is on");
            Assert.That(Contains(frame, new byte[] { 0x00, 0x11 }), Is.EqualTo(!escapeControlOctets), "0x11 sent as it is when the setting is off");
            near.Dispose();
            far.Dispose();
        }

        /// <summary>
        /// Role, who starts the link and the escaping have no default: a line with any of them missing
        /// is refused when it is made.
        /// </summary>
        [Test]
        public void ALineWithASettingMissing_IsRefused()
        {
            Assert.Throws<ArgumentException>(() => new HdlcLapbLine(NullLogger.Instance, "x",
                new HdlcLapbLineOptions(HdlcLapbLineRole.Dte, true), bytes => true), "no escaping setting");
            Assert.Throws<ArgumentException>(() => new HdlcLapbLine(NullLogger.Instance, "x",
                new HdlcLapbLineOptions { InitiateLinkSetup = true, EscapeControlOctets = true }, bytes => true), "no role");
            Assert.Throws<ArgumentException>(() => new HdlcLapbLine(NullLogger.Instance, "x",
                new HdlcLapbLineOptions { Role = HdlcLapbLineRole.Dte, EscapeControlOctets = true }, bytes => true), "no start-up choice");
        }

        /// <summary>
        /// A frame with an address other than A or B is dropped and counted (X.25 2.3.5.3 e).
        /// </summary>
        [Test]
        public void AFrameWithAnotherAddress_IsDroppedAndCounted()
        {
            HdlcLapbLine line = new HdlcLapbLine(NullLogger.Instance, "x",
                new HdlcLapbLineOptions(HdlcLapbLineRole.Dte, false) { EscapeControlOctets = true }, bytes => true);

            // Address 0x05, SABM 0x3F, then the FCS of those two octets, between flags.
            byte[] body = { 0x05, 0x3F };
            ushort fcs = Fcs(body);
            byte[] frame = { 0x7E, 0x05, 0x3F, (byte)(fcs & 0xFF), (byte)(fcs >> 8), 0x7E };
            line.Feed(frame, frame.Length);

            Assert.That(line.InvalidAddressFrames, Is.EqualTo(1));
            Assert.That(line.IsUp, Is.False);
            line.Dispose();
        }

        /// <summary>
        /// A 1024 octet data packet (1027 octets with its header) crosses in one I frame. N1 for an X.25 line is 4100;
        /// the LAPB library's own figure, the ND network's 622, would have refused this frame with an FRMR.
        /// </summary>
        [Test]
        public void ADataPacketOf1024Octets_Crosses()
        {
            HdlcLapbLine? dte = null;
            HdlcLapbLine dce = new HdlcLapbLine(NullLogger.Instance, "dce",
                new HdlcLapbLineOptions(HdlcLapbLineRole.Dce, true) { EscapeControlOctets = false },
                bytes => { dte!.Feed(bytes, bytes.Length); return true; });
            dte = new HdlcLapbLine(NullLogger.Instance, "dte",
                new HdlcLapbLineOptions(HdlcLapbLineRole.Dte, false) { EscapeControlOctets = false },
                bytes => { dce.Feed(bytes, bytes.Length); return true; });
            List<byte[]> atDte = new List<byte[]>();
            dte.PacketReceived += (s, p) => atDte.Add(p);
            dte.Start();
            dce.Start();

            byte[] packet = new byte[1027];
            packet[0] = 0x10;
            packet[1] = 0x01;
            for (int i = 3; i < packet.Length; i++)
            {
                packet[i] = (byte)i;
            }

            Assert.That(dce.SendPacket(packet), Is.True);
            Assert.That(atDte.Count, Is.EqualTo(1));
            Assert.That(atDte[0], Is.EqualTo(packet));
            Assert.That(dte.IsUp, Is.True, "no FRMR took the link down");
            dce.Dispose();
            dte.Dispose();
        }

        /// <summary>
        /// The counters count the frames each way, and Reset drops the link without a frame and keeps the counters.
        /// </summary>
        [Test]
        public void Counters_CountTheFrames_AndResetDropsTheLinkSilently()
        {
            HdlcLapbLine? dte = null;
            int writtenByDce = 0;
            HdlcLapbLine dce = new HdlcLapbLine(NullLogger.Instance, "dce",
                new HdlcLapbLineOptions(HdlcLapbLineRole.Dce, true) { EscapeControlOctets = true },
                bytes => { writtenByDce++; dte!.Feed(bytes, bytes.Length); return true; });
            dte = new HdlcLapbLine(NullLogger.Instance, "dte",
                new HdlcLapbLineOptions(HdlcLapbLineRole.Dte, false) { EscapeControlOctets = true },
                bytes => { dce.Feed(bytes, bytes.Length); return true; });
            dte.Start();
            dce.Start();
            Assert.That(dce.SendPacket(new byte[] { 0x10, 0x01, 0x00, 0x05 }), Is.True);

            RetroIO.Protocols.Link.LapbStatistics atDce = dce.GetStatistics();
            RetroIO.Protocols.Link.LapbStatistics atDte = dte.GetStatistics();
            Assert.That(atDce.UFramesSent, Is.EqualTo(1), "the SABM");
            Assert.That(atDce.UFramesReceived, Is.EqualTo(1), "the UA");
            Assert.That(atDce.IFramesSent, Is.EqualTo(1));
            Assert.That(atDte.IFramesReceived, Is.EqualTo(1));
            Assert.That(atDce.VS, Is.EqualTo(1));
            Assert.That(dce.State, Is.EqualTo(RetroIO.Protocols.Link.Lapb.LapbState.DataTransfer));

            List<bool> states = new List<bool>();
            dce.LinkStateChanged += (s, up) => states.Add(up);
            int before = writtenByDce;
            dce.Reset();

            Assert.That(dce.IsUp, Is.False);
            Assert.That(dce.State, Is.EqualTo(RetroIO.Protocols.Link.Lapb.LapbState.Disconnected));
            Assert.That(writtenByDce, Is.EqualTo(before), "nothing is sent on a reset: the line is gone");
            Assert.That(states, Is.EqualTo(new List<bool> { false }));
            Assert.That(dce.GetStatistics().IFramesSent, Is.EqualTo(1), "the counters are kept");
            dce.Dispose();
            dte.Dispose();
        }

        /// <summary>
        /// A link that goes through FRMR_SENT and is reset by the peer's SABM tells its owner exactly once that the
        /// packet layer must start again: as a link down and up when the owner saw the link leave data transfer
        /// (the FRMR and the SABM came in two reads), as a link reset when it did not (both in one read).
        /// </summary>
        /// <remarks>
        /// Found 2026-12-13 in the X.25 trunk test AOneSidedReset, frames read from its fault proxy: with nothing
        /// raised in the one-read case the DCE's packet layer never learnt that its Restart Indication was lost, and
        /// with both raised in the two-read case it restarted twice and ended in a restart with cause 01, diagnostic
        /// 17.
        /// </remarks>
        /// <param name="oneRead">
        /// True to give the line the bad RR and the SABM in one read.
        /// </param>
        [TestCase(false)]
        [TestCase(true)]
        public void AResetFromFrmrSent_IsReportedOnce(bool oneRead)
        {
            HdlcLapbLine line = new HdlcLapbLine(NullLogger.Instance, "dte",
                new HdlcLapbLineOptions(HdlcLapbLineRole.Dte, false) { EscapeControlOctets = false }, bytes => true);
            List<bool> states = new List<bool>();
            int resets = 0;
            line.LinkStateChanged += (s, up) => states.Add(up);
            line.LinkReset += (s, e) => resets++;
            line.Start();

            // The DCE's SABM (command address A, 0x03): the line answers UA and the link is up.
            byte[] sabm = Wire(new byte[] { 0x03, 0x3F });
            line.Feed(sabm, sabm.Length);
            Assert.That(line.IsUp, Is.True);
            states.Clear();

            // RR N(R)=2 as a response (address B, 0x01) with nothing outstanding: FRMR, reason Z (2.4.7.3).
            byte[] badRr = Wire(new byte[] { 0x01, 0x41 });
            if (oneRead)
            {
                byte[] both = new byte[badRr.Length + sabm.Length];
                Array.Copy(badRr, both, badRr.Length);
                Array.Copy(sabm, 0, both, badRr.Length, sabm.Length);
                line.Feed(both, both.Length);
                Assert.That(states, Is.Empty, "the owner never saw the link leave data transfer");
                Assert.That(resets, Is.EqualTo(1), "so the reset is what tells it");
            }
            else
            {
                line.Feed(badRr, badRr.Length);
                line.Feed(sabm, sabm.Length);
                Assert.That(states, Is.EqualTo(new List<bool> { false, true }));
                Assert.That(resets, Is.EqualTo(0), "the link down and up already said it; a reset as well restarts X.25 twice");
            }

            Assert.That(line.IsUp, Is.True);
            line.Dispose();
        }

        /// <summary>
        /// An I frame and then a SABM that resets the link, in one read: the owner is given the packet first and the
        /// reset after it, the order they came off the wire. The packet was received and acknowledged on the link
        /// before the reset, so it belongs before it.
        /// </summary>
        /// <remarks>
        /// Found 2026-12-25 in the X.25 trunk test ASabmOnAnUpLink, when 20 test runs went at once (frames read from
        /// its fault proxy): the DCE sent a Restart Indication and then a SABM, both arrived in one read, and the line
        /// raised the reset before the packet. The DTE's packet layer then began its restart for the reset and took
        /// the OLD Restart Indication as the answer to it (a restart collision, X.25 4.1.2). It sent its next call
        /// at once, confirmed the DCE's NEW Restart Indication, and the DCE, which had already finished its restart,
        /// answered that confirmation with a restart cause 01 diagnostic 17 (Table C-2), which cleared the call.
        /// </remarks>
        /// <param name="oneRead">
        /// True to give the line the I frame and the SABM in one read.
        /// </param>
        [TestCase(false)]
        [TestCase(true)]
        public void APacketAndThenAReset_AreGivenToTheOwnerInThatOrder(bool oneRead)
        {
            HdlcLapbLine line = new HdlcLapbLine(NullLogger.Instance, "dte",
                new HdlcLapbLineOptions(HdlcLapbLineRole.Dte, false) { EscapeControlOctets = false }, bytes => true);
            List<string> seen = new List<string>();
            line.PacketReceived += (s, p) => seen.Add("packet " + Convert.ToHexString(p));
            line.LinkReset += (s, e) => seen.Add("reset");
            line.LinkStateChanged += (s, up) => seen.Add(up ? "up" : "down");
            line.Start();

            // The DCE's SABM (command address A, 0x03): the line answers UA and the link is up.
            byte[] sabm = Wire(new byte[] { 0x03, 0x3F });
            line.Feed(sabm, sabm.Length);
            Assert.That(line.IsUp, Is.True);
            seen.Clear();

            // I frame N(S)=0 N(R)=0 (control 0x00) carrying a Restart Indication, cause 07 (10 00 FB 07 00), then the
            // DCE's SABM again: the same two frames, in the same order, as the failing trunk run.
            byte[] info = Wire(new byte[] { 0x03, 0x00, 0x10, 0x00, 0xFB, 0x07, 0x00 });
            if (oneRead)
            {
                byte[] both = new byte[info.Length + sabm.Length];
                Array.Copy(info, both, info.Length);
                Array.Copy(sabm, 0, both, info.Length, sabm.Length);
                line.Feed(both, both.Length);
            }
            else
            {
                line.Feed(info, info.Length);
                line.Feed(sabm, sabm.Length);
            }

            Assert.That(seen, Is.EqualTo(new List<string> { "packet 1000FB0700", "reset" }), string.Join(", ", seen));
            Assert.That(line.IsUp, Is.True);
            line.Dispose();
        }

        // One frame between flags, its FCS added, 0x7E and 0x7D escaped.
        private static byte[] Wire(byte[] body)
        {
            ushort fcs = Fcs(body);
            byte[] all = new byte[body.Length + 2];
            Array.Copy(body, all, body.Length);
            all[body.Length] = (byte)(fcs & 0xFF);
            all[body.Length + 1] = (byte)(fcs >> 8);
            List<byte> wire = new List<byte> { 0x7E };
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i] == 0x7E || all[i] == 0x7D)
                {
                    wire.Add(0x7D);
                    wire.Add((byte)(all[i] ^ 0x20));
                }
                else
                {
                    wire.Add(all[i]);
                }
            }

            wire.Add(0x7E);
            return wire.ToArray();
        }

        private static bool Contains(byte[] haystack, byte[] needle)
        {
            for (int i = 0; i + needle.Length <= haystack.Length; i++)
            {
                bool all = true;
                for (int j = 0; j < needle.Length; j++)
                {
                    if (haystack[i + j] != needle[j])
                    {
                        all = false;
                        break;
                    }
                }

                if (all)
                {
                    return true;
                }
            }

            return false;
        }

        // FCS-16 as X.25 2.2.7.4 gives it: reflected CRC-16-CCITT, polynomial 0x8408, start 0xFFFF, ones complement.
        private static ushort Fcs(byte[] data)
        {
            ushort crc = 0xFFFF;
            for (int i = 0; i < data.Length; i++)
            {
                crc ^= data[i];
                for (int b = 0; b < 8; b++)
                {
                    crc = (crc & 1) != 0 ? (ushort)((crc >> 1) ^ 0x8408) : (ushort)(crc >> 1);
                }
            }

            return (ushort)~crc;
        }
    }
}
