//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using NUnit.Framework;

namespace RetroIO.Protocols.Sdlc.Tests
{
    /// <summary>
    /// The secondary station, driven frame by frame as a primary would, with the exact bytes it sends
    /// checked against GA27-3093-3 and GA23-0061-2 pages 5-56 to 5-60.
    /// </summary>
    [TestFixture]
    public sealed class SdlcSecondaryStationTests
    {
        private readonly List<byte[]> _sent = new List<byte[]>();
        private readonly List<byte[]> _received = new List<byte[]>();

        [SetUp]
        public void SetUp()
        {
            _sent.Clear();
            _received.Clear();
        }

        [Test]
        public void Disconnected_PollIsAnsweredWithDm()
        {
            SdlcSecondaryStation s = Make(new SdlcSecondaryOptions { Address = 0xC1 });
            Poll(s, 0xC1, 0x11);
            Assert.That(Hex(), Is.EqualTo("C1 1F"));

            // DISC when already disconnected: DM, not UA (GA23-0061-2 page 5-58).
            Poll(s, 0xC1, 0x53);
            Assert.That(Hex(), Is.EqualTo("C1 1F"));
        }

        [Test]
        public void Snrm_GivesUa_AndNormalResponseMode_ThenRrAnswersRr()
        {
            SdlcSecondaryStation s = Make(new SdlcSecondaryOptions { Address = 0xC1 });
            List<SdlcSecondaryMode> modes = new List<SdlcSecondaryMode>();
            s.ModeChanged += modes.Add;
            Poll(s, 0xC1, 0x93);
            Assert.That(Hex(), Is.EqualTo("C1 73"));
            Assert.That(s.Mode, Is.EqualTo(SdlcSecondaryMode.NormalResponse));
            Assert.That(modes, Is.EqualTo(new[] { SdlcSecondaryMode.NormalResponse }));

            Poll(s, 0xC1, 0x11);
            Assert.That(Hex(), Is.EqualTo("C1 11"));

            Poll(s, 0xC1, 0x53);
            Assert.That(Hex(), Is.EqualTo("C1 73"));
            Assert.That(s.Mode, Is.EqualTo(SdlcSecondaryMode.Disconnected));
        }

        [Test]
        public void Xid_AnswersWithItsIdentification_InAnyMode()
        {
            // A 3274's XID: format 0, PU type 2, block X'017', terminal id 00001 (GA23-0061-2 page 5-59).
            byte[] id = { 0x02, 0x00, 0x01, 0x70, 0x00, 0x01 };
            SdlcSecondaryStation s = Make(new SdlcSecondaryOptions { Address = 0xC1, Identification = id });
            int xids = 0;
            s.XidReceived += (address, information) => xids++;
            Poll(s, 0xC1, 0xBF);
            Assert.That(Hex(), Is.EqualTo("C1 BF 02 00 01 70 00 01"));
            Assert.That(xids, Is.EqualTo(1));
        }

        [Test]
        public void Test_EchoesTheField_OrSendsNoneWhenItDoesNotFit()
        {
            SdlcSecondaryStation s = Make(new SdlcSecondaryOptions { Address = 0xC1, MaximumInformation = 4 });
            Poll(s, 0xC1, 0xF3, 1, 2, 3);
            Assert.That(Hex(), Is.EqualTo("C1 F3 01 02 03"));
            Poll(s, 0xC1, 0xF3, 1, 2, 3, 4, 5);
            Assert.That(Hex(), Is.EqualTo("C1 F3"), "no room: a TEST response without information field (GA27-3093-3 page 40)");
        }

        [Test]
        public void IFrames_AreTakenInSequence_AndConfirmedByRr()
        {
            SdlcSecondaryStation s = Connected(new SdlcSecondaryOptions { Address = 0xC1 });
            Send(s, 0xC1, 0x00, 0xA0);            // I N(S)=0 N(R)=0, no poll
            Send(s, 0xC1, 0x02, 0xA1);            // I N(S)=1
            Poll(s, 0xC1, 0x14, 0xA2);            // I N(S)=2, poll
            Assert.That(_received.Count, Is.EqualTo(3));
            Assert.That(Hex(), Is.EqualTo("C1 71"), "RR final N(R)=3");

            // Out of sequence (N(S)=5 while 3 is expected): not taken, RR keeps N(R)=3.
            Poll(s, 0xC1, 0x1A, 0xA5);
            Assert.That(_received.Count, Is.EqualTo(3));
            Assert.That(Hex(), Is.EqualTo("C1 71"));
        }

        [Test]
        public void OutOfSequence_WithUseReject_AnswersRejOnce()
        {
            SdlcSecondaryStation s = Connected(new SdlcSecondaryOptions { Address = 0xC1, UseReject = true });
            Poll(s, 0xC1, 0x12, 0xA1);            // N(S)=1 while 0 expected
            Assert.That(Hex(), Is.EqualTo("C1 19"), "REJ final N(R)=0");
            Poll(s, 0xC1, 0x11);
            Assert.That(Hex(), Is.EqualTo("C1 11"), "the reject is sent once; then RR");
            Poll(s, 0xC1, 0x10, 0xA0);
            Assert.That(Hex(), Is.EqualTo("C1 31"));
            Assert.That(_received.Count, Is.EqualTo(1));
        }

        [Test]
        public void Figure24_TheSecondarySendsUnconfirmedFramesAgainAtTheNextPoll()
        {
            // GA27-3093-3 page 52, Figure 24 (second part): B sends I(1)..I(4); A's RR-P(2) confirms
            // frame 1 only; "B sends frames 2-4 again".
            SdlcSecondaryStation s = Connected(new SdlcSecondaryOptions { Address = 0xC2 });
            for (int i = 1; i <= 5; i++) Assert.That(s.Send(new[] { (byte)i }), Is.True);

            Poll(s, 0xC2, 0x11);                  // RR P(0)
            Assert.That(Frames(), Is.EqualTo(new[] { "C2 00 01", "C2 02 02", "C2 04 03", "C2 06 04", "C2 18 05" }));

            Poll(s, 0xC2, 0x51);                  // RR P(2): frames 0 and 1 confirmed
            Assert.That(Frames(), Is.EqualTo(new[] { "C2 04 03", "C2 06 04", "C2 18 05" }));
            Assert.That(s.AcknowledgedCount, Is.EqualTo(2));

            Poll(s, 0xC2, 0xB1);                  // RR P(5): all confirmed
            Assert.That(Frames(), Is.EqualTo(new[] { "C2 11" }), "nothing left to send: RR final, N(R)=0 since it took no frames");
        }

        [Test]
        public void Window7_Modulo8_AtMostSevenFramesPerPoll()
        {
            SdlcSecondaryStation s = Connected(new SdlcSecondaryOptions { Address = 0xC1, QueueCapacity = 10 });
            for (int i = 0; i < 10; i++) Assert.That(s.Send(new[] { (byte)i }), Is.True);
            Poll(s, 0xC1, 0x11);
            Assert.That(_sent.Count, Is.EqualTo(7));
            Assert.That(Hex(6), Is.EqualTo("C1 1C 06"), "the seventh frame, N(S)=6, carries final");
            _sent.Clear();
            Poll(s, 0xC1, 0xF1);                  // RR P(7)
            Assert.That(Frames(), Is.EqualTo(new[] { "C1 0E 07", "C1 00 08", "C1 12 09" }), "N(S) wraps 7, 0, 1");
        }

        [Test]
        public void Rnr_StopsIFrames_UntilAPollWithRr()
        {
            SdlcSecondaryStation s = Connected(new SdlcSecondaryOptions { Address = 0xC1 });
            s.Send(new byte[] { 7 });
            Poll(s, 0xC1, 0x15);                  // RNR P(0)
            Assert.That(Hex(), Is.EqualTo("C1 11"), "the primary is busy: no I frame, RR final");
            Poll(s, 0xC1, 0x15);                  // RNR P(0) again: still busy
            Assert.That(Hex(), Is.EqualTo("C1 11"));

            // "A primary station indicates that a Receive Not Ready condition has been cleared by
            // transmitting an I frame with the P bit on or an RR or REJ frame with the P bit on or
            // off" (GA27-3093-3 page 41). An RR without poll clears it; nothing is sent then.
            Send(s, 0xC1, 0x01);
            Assert.That(_sent.Count, Is.EqualTo(0));
            Poll(s, 0xC1, 0x11);                  // RR P(0)
            Assert.That(Hex(), Is.EqualTo("C1 10 07"));
        }

        [Test]
        public void Busy_AnswersRnr_AndDoesNotTakeIFrames()
        {
            SdlcSecondaryStation s = Connected(new SdlcSecondaryOptions { Address = 0xC1 });
            s.Busy = true;
            Poll(s, 0xC1, 0x10, 0xAA);
            Assert.That(Hex(), Is.EqualTo("C1 15"), "RNR final N(R)=0");
            Assert.That(_received.Count, Is.EqualTo(0));
            s.Busy = false;
            Poll(s, 0xC1, 0x10, 0xAA);
            Assert.That(Hex(), Is.EqualTo("C1 31"));
            Assert.That(_received.Count, Is.EqualTo(1));
        }

        [TestCase(new byte[] { 0x1D }, 0x1D, 0x01, TestName = "Frmr_W_Srej_NotSdlc")]
        [TestCase(new byte[] { 0x3F }, 0x3F, 0x01, TestName = "Frmr_W_Sabm_NotSdlc")]
        [TestCase(new byte[] { 0x11, 0xAA }, 0x11, 0x02, TestName = "Frmr_X_InformationOnRr")]
        [TestCase(new byte[] { 0x93, 0xAA }, 0x93, 0x02, TestName = "Frmr_X_InformationOnSnrm")]
        [TestCase(new byte[] { 0x10, 1, 2, 3, 4, 5 }, 0x10, 0x04, TestName = "Frmr_Y_InformationTooLong")]
        [TestCase(new byte[] { 0x31 }, 0x31, 0x08, TestName = "Frmr_Z_InvalidNr")]
        public void FrameReject_Conditions_Figure19(byte[] commandAfterAddress, int rejected, int status)
        {
            // SREJ and SABM are not SDLC frames (Figure 18): not implemented, bit w.
            SdlcSecondaryStation s = Connected(new SdlcSecondaryOptions { Address = 0xC1, MaximumInformation = 4 });
            byte[] frame = new byte[commandAfterAddress.Length + 1];
            frame[0] = 0xC1;
            commandAfterAddress.CopyTo(frame, 1);
            s.Receive(frame);
            Assert.That(s.InFrameReject, Is.True);
            Assert.That(Hex(), Is.EqualTo("C1 97 " + rejected.ToString("X2") + " 00 " + status.ToString("X2")));

            // The FRMR answers every poll until a mode-setting command (page 40); TEST and XID too.
            Poll(s, 0xC1, 0x11);
            Assert.That(Hex(), Does.StartWith("C1 97"));
            Poll(s, 0xC1, 0xF3, 1);
            Assert.That(Hex(), Does.StartWith("C1 97"));
            Poll(s, 0xC1, 0x93);
            Assert.That(Hex(), Is.EqualTo("C1 73"));
            Assert.That(s.InFrameReject, Is.False);
        }

        [Test]
        public void FrameReject_IsNotUsedInDisconnectedMode()
        {
            SdlcSecondaryStation s = Make(new SdlcSecondaryOptions { Address = 0xC1 });
            Poll(s, 0xC1, 0x3F);                  // SABM with poll
            Assert.That(Hex(), Is.EqualTo("C1 1F"), "NDM has no command reject (GA23-0061-2 page 5-57): DM");
        }

        [Test]
        public void FrameReject_ReportsItsCounts()
        {
            SdlcSecondaryStation s = Connected(new SdlcSecondaryOptions { Address = 0xC1 });
            s.Send(new byte[] { 1 });
            Poll(s, 0xC1, 0x10, 0xAA);            // takes one: N(R)=1; sends its I(0)
            Assert.That(Hex(), Is.EqualTo("C1 30 01"));
            Poll(s, 0xC1, 0x51);                  // RR P(2): it only sent frame 0, so N(R)=2 is invalid
            Assert.That(Hex(), Is.EqualTo("C1 97 51 22 08"), "rejected X'51', N(S)=1 N(R)=1 as 0 sss 0 rrr = X'22', bit z");
        }

        [Test]
        public void Snrme_Modulo128_WhenAllowed_ElseNotImplemented()
        {
            SdlcSecondaryStation plain = Connected(new SdlcSecondaryOptions { Address = 0xC1 });
            Poll(plain, 0xC1, 0xDF);
            Assert.That(Hex(), Is.EqualTo("C1 97 DF 00 01"));

            SdlcSecondaryStation s = Make(new SdlcSecondaryOptions { Address = 0xC1, AllowExtended = true, QueueCapacity = 130 });
            Poll(s, 0xC1, 0xDF);
            Assert.That(Hex(), Is.EqualTo("C1 73"));
            Assert.That(s.Mode, Is.EqualTo(SdlcSecondaryMode.NormalResponseExtended));
            Assert.That(s.Modulus, Is.EqualTo(SdlcModulus.Modulo128));

            for (int i = 0; i < 130; i++) s.Send(new[] { (byte)i });
            Poll(s, 0xC1, 0x01, 0x01);            // RR P(0), two-byte control
            Assert.That(_sent.Count, Is.EqualTo(127), "window 127");
            Assert.That(Hex(126), Is.EqualTo("C1 FC 01 7E"), "N(S)=126, N(R)=0 with final");
            _sent.Clear();

            s.Receive(new byte[] { 0xC1, 0x00, 0x00, 0xEE });       // I N(S)=0 N(R)=0, no poll
            Poll(s, 0xC1, 0x01, (127 << 1) | 1);                     // RR P(127)
            Assert.That(_received.Count, Is.EqualTo(1));
            Assert.That(Frames(), Is.EqualTo(new[] { "C1 FE 02 7F", "C1 00 02 80", "C1 02 03 81" }), "N(S) 127, 0, 1; N(R)=1");
        }

        [Test]
        public void GroupAndBroadcast_AreTaken_OtherAddressesIgnored()
        {
            SdlcSecondaryStation s = Make(new SdlcSecondaryOptions { Address = 0xC1, GroupAddresses = new byte[] { 0xE0 } });
            Poll(s, 0xFF, 0x93);
            Assert.That(Hex(), Is.EqualTo("C1 73"), "answers carry its own address");
            Poll(s, 0xE0, 0x11);
            Assert.That(Hex(), Is.EqualTo("C1 11"));
            Poll(s, 0xC2, 0x11);
            Poll(s, 0x00, 0x11);
            Assert.That(_sent.Count, Is.EqualTo(0));
            Assert.That(s.IgnoredFrames, Is.EqualTo(2));
        }

        [Test]
        public void RequestDisconnect_AnswersRd()
        {
            SdlcSecondaryStation s = Connected(new SdlcSecondaryOptions { Address = 0xC1 });
            s.RequestDisconnect();
            Poll(s, 0xC1, 0x11);
            Assert.That(Hex(), Is.EqualTo("C1 53"), "RD final");
        }

        [Test]
        public void SimAndRim_WhenSupported()
        {
            SdlcSecondaryStation s = Make(new SdlcSecondaryOptions { Address = 0xC1, SupportsInitialization = true });
            s.RequestInitialization();
            Poll(s, 0xC1, 0x11);
            Assert.That(Hex(), Is.EqualTo("C1 17"), "RIM final");
            Poll(s, 0xC1, 0x17);                  // SIM with poll
            Assert.That(Hex(), Is.EqualTo("C1 73"));
            Assert.That(s.Mode, Is.EqualTo(SdlcSecondaryMode.Initialization));

            SdlcSecondaryStation plain = Make(new SdlcSecondaryOptions { Address = 0xC1 });
            Assert.Throws<InvalidOperationException>(plain.RequestInitialization);
        }

        [Test]
        public void Configure_OnlyWithAHandler()
        {
            SdlcSecondaryStation s = Connected(new SdlcSecondaryOptions { Address = 0xC1 });
            Poll(s, 0xC1, 0xD7, 0x09);
            Assert.That(Hex(), Is.EqualTo("C1 97 D7 00 01"), "no handler: CFGR is not implemented");

            SdlcSecondaryStation looped = Connected(new SdlcSecondaryOptions { Address = 0xC1 });
            looped.ConfigureRequested += descriptor => (byte)(descriptor & 0xFE);
            Poll(looped, 0xC1, 0xD7, 0x0B);       // Self-Test start
            Assert.That(Hex(), Is.EqualTo("C1 D7 0A"), "Self-Test passed: low-order bit 0 (page 48)");
        }

        [Test]
        public void UnnumberedPoll_WithoutPoll_AnswersOnlyWhenFramesWait()
        {
            SdlcSecondaryStation s = Connected(new SdlcSecondaryOptions { Address = 0xC1, AllowUnnumberedPoll = true });
            Send(s, 0xC1, 0x23);
            Assert.That(_sent.Count, Is.EqualTo(0));
            s.Send(new byte[] { 5 });
            Send(s, 0xC1, 0x23);
            Assert.That(Hex(), Is.EqualTo("C1 10 05"));
        }

        [Test]
        public void UnnumberedInformation_IsDelivered()
        {
            SdlcSecondaryStation s = Connected(new SdlcSecondaryOptions { Address = 0xC1 });
            int seen = 0;
            s.UnnumberedInformationReceived += (address, information) => seen += information.Length;
            Send(s, 0xC1, 0x03, 1, 2);
            Assert.That(seen, Is.EqualTo(2));
        }

        private SdlcSecondaryStation Make(SdlcSecondaryOptions options)
        {
            SdlcSecondaryStation s = new SdlcSecondaryStation(options);
            s.FrameReady += frame => _sent.Add(frame.ToArray());
            s.InformationReceived += (address, information) => _received.Add(information.ToArray());
            return s;
        }

        private SdlcSecondaryStation Connected(SdlcSecondaryOptions options)
        {
            SdlcSecondaryStation s = Make(options);
            Poll(s, options.Address, 0x93);
            Assert.That(Hex(), Is.EqualTo(options.Address.ToString("X2") + " 73"));
            return s;
        }

        private void Poll(SdlcSecondaryStation s, byte address, params byte[] rest) => Send(s, address, rest);

        private void Send(SdlcSecondaryStation s, byte address, params byte[] rest)
        {
            byte[] frame = new byte[rest.Length + 1];
            frame[0] = address;
            rest.CopyTo(frame, 1);
            s.Receive(frame);
        }

        /// <summary>
        /// The one frame sent, as hex; clears the list.
        /// </summary>
        private string Hex()
        {
            Assert.That(_sent.Count, Is.EqualTo(1), "exactly one frame expected, got " + _sent.Count);
            string text = BitConverter.ToString(_sent[0]).Replace('-', ' ');
            _sent.Clear();
            return text;
        }

        private string Hex(int index) => BitConverter.ToString(_sent[index]).Replace('-', ' ');

        private string[] Frames()
        {
            string[] all = new string[_sent.Count];
            for (int i = 0; i < all.Length; i++) all[i] = Hex(i);
            _sent.Clear();
            return all;
        }
    }
}
