//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using NUnit.Framework;

namespace RetroIO.Protocols.Sdlc.Tests
{
    /// <summary>
    /// The frame decoder and writer against GA27-3093-3 Figure 18 (pages 37-38), Figure 19 (page 41)
    /// and the 3274's hex codes (GA23-0061-2 page 5-58).
    /// </summary>
    [TestFixture]
    public sealed class SdlcFrameTests
    {
        // Every unnumbered frame: control byte with the poll/final bit off, direction, expected type.
        // From Figure 18 part 1, written with the first-sent bit on the right as the manual does.
        [TestCase(0x03, true, SdlcFrameType.UnnumberedInformation, "UI")]
        [TestCase(0x03, false, SdlcFrameType.UnnumberedInformation, "UI")]
        [TestCase(0x07, true, SdlcFrameType.Sim, "SIM")]
        [TestCase(0x07, false, SdlcFrameType.Rim, "RIM")]
        [TestCase(0x0F, false, SdlcFrameType.DisconnectedMode, "DM")]
        [TestCase(0x23, true, SdlcFrameType.UnnumberedPoll, "UP")]
        [TestCase(0x43, true, SdlcFrameType.Disc, "DISC")]
        [TestCase(0x43, false, SdlcFrameType.RequestDisconnect, "RD")]
        [TestCase(0x63, false, SdlcFrameType.UnnumberedAcknowledgment, "UA")]
        [TestCase(0x83, true, SdlcFrameType.Snrm, "SNRM")]
        [TestCase(0x87, false, SdlcFrameType.FrameReject, "FRMR")]
        [TestCase(0xAF, true, SdlcFrameType.Xid, "XID")]
        [TestCase(0xAF, false, SdlcFrameType.Xid, "XID")]
        [TestCase(0xC7, true, SdlcFrameType.Configure, "CFGR")]
        [TestCase(0xC7, false, SdlcFrameType.Configure, "CFGR")]
        [TestCase(0xCF, true, SdlcFrameType.Snrme, "SNRME")]
        [TestCase(0xE3, true, SdlcFrameType.Test, "TEST")]
        [TestCase(0xE3, false, SdlcFrameType.Test, "TEST")]
        [TestCase(0xEF, false, SdlcFrameType.Beacon, "BCN")]
        public void Unnumbered_EveryFrameOfFigure18_IsNamed_InBothModuli(int control, bool command, SdlcFrameType expected, string name)
        {
            for (int pf = 0; pf < 2; pf++)
            {
                byte c = (byte)(control | (pf * 0x10));
                for (int m = 0; m < 2; m++)
                {
                    SdlcModulus modulus = m == 0 ? SdlcModulus.Modulo8 : SdlcModulus.Modulo128;
                    Assert.That(SdlcFrame.TryDecode(new byte[] { 0xC1, c }, command, modulus, out SdlcFrame f), Is.True);
                    Assert.That(f.Type, Is.EqualTo(expected));
                    Assert.That(f.Format, Is.EqualTo(SdlcFormat.Unnumbered));
                    Assert.That(f.ControlLength, Is.EqualTo(1), "an unnumbered control field is one byte in both moduli (page 36)");
                    Assert.That(f.PollFinal, Is.EqualTo(pf == 1));
                    Assert.That(f.SendCount, Is.EqualTo(-1));
                    Assert.That(f.ReceiveCount, Is.EqualTo(-1));
                    Assert.That(f.IsSdlc, Is.True);
                    Assert.That(SdlcControl.ShortName(f.Type), Is.EqualTo(name));
                }
            }
        }

        [TestCase(0x0F, true, SdlcFrameType.Sarm)]
        [TestCase(0x2F, true, SdlcFrameType.Sabm)]
        [TestCase(0x6F, true, SdlcFrameType.Sabme)]
        public void Unnumbered_HdlcOnlyCommands_AreNamedButNotSdlc(int control, bool command, SdlcFrameType expected)
        {
            Assert.That(SdlcFrame.TryDecode(new byte[] { 0xC1, (byte)(control | 0x10) }, command, SdlcModulus.Modulo8, out SdlcFrame f), Is.True);
            Assert.That(f.Type, Is.EqualTo(expected));
            Assert.That(f.IsSdlc, Is.False);
            Assert.That(f.Describe(), Does.Contain("not SDLC"));
        }

        [TestCase(0x63, true)]
        [TestCase(0x83, false)]
        [TestCase(0x87, true)]
        [TestCase(0xEF, true)]
        [TestCase(0x23, false)]
        [TestCase(0xCF, false)]
        [TestCase(0x8F, true)]
        public void Unnumbered_CodeInTheWrongDirectionOrUnassigned_IsUnknown(int control, bool command)
        {
            Assert.That(SdlcFrame.TryDecode(new byte[] { 0xC1, (byte)control }, command, SdlcModulus.Modulo8, out SdlcFrame f), Is.True);
            Assert.That(f.Type, Is.EqualTo(SdlcFrameType.Unknown));
            Assert.That(f.Describe(), Does.Contain("unknown control X'" + control.ToString("X2") + "'"));
        }

        [Test]
        public void The3274HexCodes_OfGA23_0061_2_DecodeAsListed()
        {
            // GA23-0061-2 page 5-58: hex codes with the poll/final bit on.
            Check(0x93, true, SdlcFrameType.Snrm);
            Check(0x53, true, SdlcFrameType.Disc);
            Check(0x73, false, SdlcFrameType.UnnumberedAcknowledgment);
            Check(0x1F, false, SdlcFrameType.DisconnectedMode);
            Check(0x97, false, SdlcFrameType.FrameReject);
            Check(0xF3, true, SdlcFrameType.Test);
            Check(0xBF, false, SdlcFrameType.Xid);

            static void Check(byte control, bool command, SdlcFrameType type)
            {
                Assert.That(SdlcFrame.TryDecode(new byte[] { 0xC1, control }, command, SdlcModulus.Modulo8, out SdlcFrame f), Is.True);
                Assert.That(f.Type, Is.EqualTo(type));
                Assert.That(f.PollFinal, Is.True);
            }
        }

        [Test]
        public void Supervisory_Modulo8_EveryCountAndBothPollStates()
        {
            SdlcFrameType[] types = { SdlcFrameType.ReceiveReady, SdlcFrameType.ReceiveNotReady, SdlcFrameType.Reject, SdlcFrameType.Srej };
            byte[] codes = { 0x01, 0x05, 0x09, 0x0D };
            for (int t = 0; t < types.Length; t++)
            {
                for (int nr = 0; nr < 8; nr++)
                {
                    for (int pf = 0; pf < 2; pf++)
                    {
                        // rrrP cc01 (Figure 18).
                        byte c = (byte)((nr << 5) | (pf << 4) | codes[t]);
                        Assert.That(SdlcFrame.TryDecode(new byte[] { 0xC1, c }, true, SdlcModulus.Modulo8, out SdlcFrame f), Is.True);
                        Assert.That(f.Type, Is.EqualTo(types[t]));
                        Assert.That(f.Format, Is.EqualTo(SdlcFormat.Supervisory));
                        Assert.That(f.ReceiveCount, Is.EqualTo(nr));
                        Assert.That(f.SendCount, Is.EqualTo(-1));
                        Assert.That(f.PollFinal, Is.EqualTo(pf == 1));
                        Assert.That(f.IsSdlc, Is.EqualTo(types[t] != SdlcFrameType.Srej), "SREJ is HDLC, not in Figure 18");
                    }
                }
            }
        }

        [Test]
        public void Supervisory_Modulo128_TwoByteControl()
        {
            // rrrr rrrP 0000 0101: RNR, N(R) 100, poll. First byte X'05', second (100 << 1) | 1.
            Assert.That(SdlcFrame.TryDecode(new byte[] { 0xC1, 0x05, 0xC9 }, true, SdlcModulus.Modulo128, out SdlcFrame f), Is.True);
            Assert.That(f.Type, Is.EqualTo(SdlcFrameType.ReceiveNotReady));
            Assert.That(f.ControlLength, Is.EqualTo(2));
            Assert.That(f.ReceiveCount, Is.EqualTo(100));
            Assert.That(f.PollFinal, Is.True);
            Assert.That(f.Information.Length, Is.EqualTo(0));
            Assert.That(f.Describe(), Is.EqualTo("X'C1' command RNR (receive not ready) N(R)=100, poll, modulo 128"));

            Assert.That(SdlcFrame.TryDecode(new byte[] { 0xC1, 0x09, 0xFE }, false, SdlcModulus.Modulo128, out f), Is.True);
            Assert.That(f.Type, Is.EqualTo(SdlcFrameType.Reject));
            Assert.That(f.ReceiveCount, Is.EqualTo(127));
            Assert.That(f.PollFinal, Is.False);

            // Bits 4-7 of the first byte are 0 in Figure 18; set, the code is not one of the list.
            Assert.That(SdlcFrame.TryDecode(new byte[] { 0xC1, 0x21, 0x00 }, false, SdlcModulus.Modulo128, out f), Is.True);
            Assert.That(f.Type, Is.EqualTo(SdlcFrameType.Unknown));
        }

        [Test]
        public void Information_Modulo8_CountsPollAndData()
        {
            for (int ns = 0; ns < 8; ns++)
            {
                for (int nr = 0; nr < 8; nr++)
                {
                    // rrrP sss0.
                    byte c = (byte)((nr << 5) | 0x10 | (ns << 1));
                    Assert.That(SdlcFrame.TryDecode(new byte[] { 0xC1, c, 0x2D, 0x00 }, false, SdlcModulus.Modulo8, out SdlcFrame f), Is.True);
                    Assert.That(f.Type, Is.EqualTo(SdlcFrameType.Information));
                    Assert.That(f.SendCount, Is.EqualTo(ns));
                    Assert.That(f.ReceiveCount, Is.EqualTo(nr));
                    Assert.That(f.PollFinal, Is.True);
                    Assert.That(f.Information.ToArray(), Is.EqualTo(new byte[] { 0x2D, 0x00 }));
                }
            }
        }

        [Test]
        public void Information_Modulo128_TwoByteControl()
        {
            // ssss sss0 then rrrr rrrP: N(S) 126, N(R) 5, final, 3 bytes.
            byte[] frame = { 0xC1, 126 << 1, (5 << 1) | 1, 1, 2, 3 };
            Assert.That(SdlcFrame.TryDecode(frame, false, SdlcModulus.Modulo128, out SdlcFrame f), Is.True);
            Assert.That(f.SendCount, Is.EqualTo(126));
            Assert.That(f.ReceiveCount, Is.EqualTo(5));
            Assert.That(f.PollFinal, Is.True);
            Assert.That(f.Information.ToArray(), Is.EqualTo(new byte[] { 1, 2, 3 }));
            Assert.That(f.Describe(), Is.EqualTo("X'C1' response I N(S)=126 N(R)=5, final, modulo 128, 3 bytes of information"));
        }

        [Test]
        public void TooShortFrames_AreRefused()
        {
            Assert.That(SdlcFrame.TryDecode(new byte[] { 0xC1 }, true, SdlcModulus.Modulo8, out _), Is.False);
            Assert.That(SdlcFrame.TryDecode(new byte[] { 0xC1, 0x00 }, true, SdlcModulus.Modulo128, out _), Is.False);
            Assert.That(SdlcFrame.TryDecode(new byte[] { 0xC1, 0x01 }, true, SdlcModulus.Modulo128, out _), Is.False);
        }

        [Test]
        public void Writer_RoundTrips_EveryType_BothModuli()
        {
            byte[] buffer = new byte[64];
            for (int m = 0; m < 2; m++)
            {
                SdlcModulus modulus = m == 0 ? SdlcModulus.Modulo8 : SdlcModulus.Modulo128;
                int top = (int)modulus;
                for (int count = 0; count < top; count += 3)
                {
                    int n = SdlcFrameWriter.WriteInformation(buffer, 0x40, count, (count + 1) % top, true, modulus, new byte[] { 9 });
                    Assert.That(SdlcFrame.TryDecode(buffer.AsSpan(0, n), true, modulus, out SdlcFrame f), Is.True);
                    Assert.That((f.Type, f.SendCount, f.ReceiveCount, f.PollFinal, f.Information.Length), Is.EqualTo((SdlcFrameType.Information, count, (count + 1) % top, true, 1)));

                    n = SdlcFrameWriter.WriteSupervisory(buffer, 0x40, SdlcFrameType.Reject, count, false, modulus);
                    Assert.That(SdlcFrame.TryDecode(buffer.AsSpan(0, n), false, modulus, out f), Is.True);
                    Assert.That((f.Type, f.ReceiveCount, f.PollFinal), Is.EqualTo((SdlcFrameType.Reject, count, false)));
                }
            }

            SdlcFrameType[] commands = { SdlcFrameType.UnnumberedInformation, SdlcFrameType.Sim, SdlcFrameType.UnnumberedPoll, SdlcFrameType.Disc, SdlcFrameType.Snrm, SdlcFrameType.Xid, SdlcFrameType.Configure, SdlcFrameType.Snrme, SdlcFrameType.Test, SdlcFrameType.Sarm, SdlcFrameType.Sabm, SdlcFrameType.Sabme };
            SdlcFrameType[] responses = { SdlcFrameType.UnnumberedInformation, SdlcFrameType.Rim, SdlcFrameType.DisconnectedMode, SdlcFrameType.RequestDisconnect, SdlcFrameType.UnnumberedAcknowledgment, SdlcFrameType.FrameReject, SdlcFrameType.Xid, SdlcFrameType.Configure, SdlcFrameType.Test, SdlcFrameType.Beacon };
            for (int i = 0; i < commands.Length; i++)
            {
                int n = SdlcFrameWriter.WriteUnnumbered(buffer, 0x40, commands[i], true, default);
                Assert.That(SdlcFrame.TryDecode(buffer.AsSpan(0, n), true, SdlcModulus.Modulo8, out SdlcFrame f), Is.True);
                Assert.That(f.Type, Is.EqualTo(commands[i]));
            }

            for (int i = 0; i < responses.Length; i++)
            {
                int n = SdlcFrameWriter.WriteUnnumbered(buffer, 0x40, responses[i], false, default);
                Assert.That(SdlcFrame.TryDecode(buffer.AsSpan(0, n), false, SdlcModulus.Modulo128, out SdlcFrame f), Is.True);
                Assert.That(f.Type, Is.EqualTo(responses[i]));
                Assert.That(f.PollFinal, Is.False);
            }
        }

        [Test]
        public void Writer_ProducesTheBytesOfThe3274Dialogue()
        {
            // The frames of the RetroCore 3274 dialogue (ibm-sdlc-and-retroio-hdlc.md section 3.1).
            byte[] b = new byte[16];
            Assert.That(b.AsSpan(0, SdlcFrameWriter.WriteUnnumbered(b, 0xC1, SdlcFrameType.Xid, true, default)).ToArray(), Is.EqualTo(new byte[] { 0xC1, 0xBF }));
            Assert.That(b.AsSpan(0, SdlcFrameWriter.WriteUnnumbered(b, 0xC1, SdlcFrameType.Snrm, true, default)).ToArray(), Is.EqualTo(new byte[] { 0xC1, 0x93 }));
            Assert.That(b.AsSpan(0, SdlcFrameWriter.WriteUnnumbered(b, 0xC1, SdlcFrameType.UnnumberedAcknowledgment, true, default)).ToArray(), Is.EqualTo(new byte[] { 0xC1, 0x73 }));
            Assert.That(b.AsSpan(0, SdlcFrameWriter.WriteSupervisory(b, 0xC1, SdlcFrameType.ReceiveReady, 0, true, SdlcModulus.Modulo8)).ToArray(), Is.EqualTo(new byte[] { 0xC1, 0x11 }));
            Assert.That(b.AsSpan(0, SdlcFrameWriter.WriteSupervisory(b, 0xC1, SdlcFrameType.ReceiveReady, 1, true, SdlcModulus.Modulo8)).ToArray(), Is.EqualTo(new byte[] { 0xC1, 0x31 }));
            Assert.That(b.AsSpan(0, SdlcFrameWriter.WriteInformation(b, 0xC1, 0, 0, true, SdlcModulus.Modulo8, default)).ToArray(), Is.EqualTo(new byte[] { 0xC1, 0x10 }));
            Assert.That(b.AsSpan(0, SdlcFrameWriter.WriteUnnumbered(b, 0xC1, SdlcFrameType.Disc, true, default)).ToArray(), Is.EqualTo(new byte[] { 0xC1, 0x53 }));
            Assert.That(b.AsSpan(0, SdlcFrameWriter.WriteUnnumbered(b, 0xC1, SdlcFrameType.DisconnectedMode, true, default)).ToArray(), Is.EqualTo(new byte[] { 0xC1, 0x1F }));
        }

        [Test]
        public void Writer_RefusesAWrongFormat()
        {
            byte[] b = new byte[8];
            Assert.Throws<ArgumentException>(() => SdlcFrameWriter.WriteSupervisory(b, 0xC1, SdlcFrameType.Snrm, 0, true, SdlcModulus.Modulo8));
            Assert.Throws<ArgumentException>(() => SdlcFrameWriter.WriteUnnumbered(b, 0xC1, SdlcFrameType.ReceiveReady, true, default));
        }

        [Test]
        public void FrameReject_Modulo8_Figure19()
        {
            // Rejected control X'09' (REJ, which a 3274 does not have), its N(S)=3, N(R)=6, bit w.
            // Byte 1 is 0 sss 0 rrr with the first-sent bit on the left: N(S) in bits 1-3, N(R) in 5-7.
            byte[] frame = { 0xC1, 0x97, 0x09, (6 << 5) | (3 << 1), 0x01 };
            Assert.That(SdlcFrame.TryDecode(frame, false, SdlcModulus.Modulo8, out SdlcFrame f), Is.True);
            Assert.That(f.TryGetFrameReject(out SdlcFrameReject r), Is.True);
            Assert.That(r.RejectedControl, Is.EqualTo(0x09));
            Assert.That(r.SendCount, Is.EqualTo(3));
            Assert.That(r.ReceiveCount, Is.EqualTo(6));
            Assert.That(r.InvalidCommand, Is.True);
            Assert.That(r.ProhibitedInformation || r.BufferOverrun || r.InvalidNr, Is.False);
            Assert.That(f.Describe(), Is.EqualTo("X'C1' response FRMR (frame reject), final: rejected control X'09', its N(S)=3 N(R)=6, reason: invalid or not implemented command"));

            byte[] written = new byte[3];
            Assert.That(r.Write(written), Is.EqualTo(3));
            Assert.That(written, Is.EqualTo(new byte[] { 0x09, 0xC6, 0x01 }));
        }

        [Test]
        public void FrameReject_Modulo128_FiveBytes_AllReasonBits()
        {
            byte[] field = { 0x3A, 0x0B, 100 << 1, 7 << 1, 0x0F };
            Assert.That(SdlcFrameReject.TryDecode(field, SdlcModulus.Modulo128, out SdlcFrameReject r), Is.True);
            Assert.That(r.RejectedControl, Is.EqualTo(0x0B3A));
            Assert.That(r.SendCount, Is.EqualTo(100));
            Assert.That(r.ReceiveCount, Is.EqualTo(7));
            Assert.That(r.InvalidCommand && r.ProhibitedInformation && r.BufferOverrun && r.InvalidNr, Is.True);
            Assert.That(r.ToString(), Is.EqualTo("rejected control X'3A0B', its N(S)=100 N(R)=7, reason: invalid or not implemented command, information field not allowed, information field too long, invalid N(R)"));

            byte[] back = new byte[5];
            r.Write(back);
            Assert.That(back, Is.EqualTo(field));
            Assert.That(SdlcFrameReject.TryDecode(field.AsSpan(0, 4), SdlcModulus.Modulo128, out _), Is.False);
        }

        [Test]
        public void ProhibitedInformation_IsFlaggedInTheText()
        {
            Assert.That(SdlcFrame.TryDecode(new byte[] { 0xC1, 0x93, 0xAA }, true, SdlcModulus.Modulo8, out SdlcFrame f), Is.True);
            Assert.That(f.HasProhibitedInformation, Is.True);
            Assert.That(f.Describe(), Is.EqualTo("X'C1' command SNRM (set normal response mode), poll, 1 byte of information (not allowed in this frame)"));

            Assert.That(SdlcFrame.TryDecode(new byte[] { 0xC1, 0xBF, 0x02, 0x00 }, true, SdlcModulus.Modulo8, out f), Is.True);
            Assert.That(f.HasProhibitedInformation, Is.False);
        }

        [Test]
        public void Addresses_StationGroupBroadcastNoStation()
        {
            SdlcAddressFilter filter = new SdlcAddressFilter(0xC1, new byte[] { 0xE0, 0xE1 });
            Assert.That(filter.Classify(0xC1), Is.EqualTo(SdlcAddressKind.Station));
            Assert.That(filter.Classify(0xE1), Is.EqualTo(SdlcAddressKind.Group));
            Assert.That(filter.Classify(0xFF), Is.EqualTo(SdlcAddressKind.Broadcast));
            Assert.That(filter.Classify(0x00), Is.EqualTo(SdlcAddressKind.NoStation));
            Assert.That(filter.Classify(0xC2), Is.EqualTo(SdlcAddressKind.Other));
            Assert.That(filter.Accepts(0xE0) && filter.Accepts(0xFF) && filter.Accepts(0xC1), Is.True);
            Assert.That(filter.Accepts(0x00) || filter.Accepts(0xC2), Is.False);
            Assert.Throws<ArgumentException>(() => new SdlcAddressFilter(0xFF, default));
            Assert.Throws<ArgumentException>(() => new SdlcAddressFilter(0x00, default));
            Assert.Throws<ArgumentException>(() => new SdlcAddressFilter(0xC1, new byte[] { 0xC1 }));

            Assert.That(SdlcFrame.TryDecode(new byte[] { 0xFF, 0x93 }, true, SdlcModulus.Modulo8, out SdlcFrame f), Is.True);
            Assert.That(f.Describe(), Does.StartWith("X'FF' (broadcast) command SNRM"));
        }

        [Test]
        public void Describe_PlainWords_ForTheCommonFrames()
        {
            Assert.That(Text(new byte[] { 0xC1, 0x93 }, true), Is.EqualTo("X'C1' command SNRM (set normal response mode), poll"));
            Assert.That(Text(new byte[] { 0xC1, 0x73 }, false), Is.EqualTo("X'C1' response UA (unnumbered acknowledgment), final"));
            Assert.That(Text(new byte[] { 0xC1, 0x31 }, false), Is.EqualTo("X'C1' response RR (receive ready) N(R)=1, final"));
            Assert.That(Text(new byte[] { 0xC1, 0x10, 0x2D, 0x00, 0x00 }, true), Is.EqualTo("X'C1' command I N(S)=0 N(R)=0, poll, 3 bytes of information"));
            Assert.That(Text(new byte[] { 0xC1, 0xBF, 2, 0, 1, 0x70, 0, 1 }, false), Is.EqualTo("X'C1' response XID (exchange station identification), final, 6 bytes of information"));

            static string Text(byte[] frame, bool command)
            {
                Assert.That(SdlcFrame.TryDecode(frame, command, SdlcModulus.Modulo8, out SdlcFrame f), Is.True);
                return f.Describe();
            }
        }
    }
}
