//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using NUnit.Framework;
using RetroIO.Protocols.Hdlc;

namespace RetroIO.Protocols.Sdlc.Tests
{
    /// <summary>
    /// A primary and one or more secondaries on one simulated line, every frame in both directions
    /// recorded as its plain-words description. Time is a counter the test moves by hand.
    /// </summary>
    [TestFixture]
    public sealed class SdlcDialogueTests
    {
        private const long Timeout = 100;

        [Test]
        public void Connect_XidThenSnrm_ThenPolling()
        {
            Line line = new Line(new SdlcPrimaryOptions { ReplyTimeout = Timeout });
            byte[] id = { 0x02, 0x00, 0x01, 0x70, 0x00, 0x01 };
            line.AddSecondary(new SdlcSecondaryOptions { Address = 0xC1, Identification = id });
            int xids = 0;
            line.Primary.XidReceived += (address, information) =>
            {
                Assert.That(information.ToArray(), Is.EqualTo(id));
                xids++;
            };

            line.Primary.Connect(0xC1, true);
            line.Step(3);
            Assert.That(line.Log, Is.EqualTo(new[]
            {
                "> X'C1' command XID (exchange station identification), poll",
                "< X'C1' response XID (exchange station identification), final, 6 bytes of information",
                "> X'C1' command SNRM (set normal response mode), poll",
                "< X'C1' response UA (unnumbered acknowledgment), final",
                "> X'C1' command RR (receive ready) N(R)=0, poll",
                "< X'C1' response RR (receive ready) N(R)=0, final",
            }));
            Assert.That(xids, Is.EqualTo(1));
            Assert.That(line.Primary.GetState(0xC1), Is.EqualTo(SdlcLinkState.Connected));
            Assert.That(line.States, Is.EqualTo(new[] { "C1 Identifying", "C1 Connecting", "C1 Connected" }));
        }

        [Test]
        public void IFrames_BothWays_WithWindow7()
        {
            Line line = Connected(new SdlcPrimaryOptions { ReplyTimeout = Timeout, QueueCapacity = 10 }, new SdlcSecondaryOptions { Address = 0xC1, QueueCapacity = 10 });
            SdlcSecondaryStation b = line.Secondaries[0];
            for (int i = 0; i < 10; i++) Assert.That(line.Primary.Send(0xC1, new[] { (byte)i }), Is.True);
            for (int i = 0; i < 3; i++) Assert.That(b.Send(new[] { (byte)(0x80 + i) }), Is.True);

            line.Step(1);
            Assert.That(line.Log, Is.EqualTo(new[]
            {
                "> X'C1' command I N(S)=0 N(R)=0, 1 byte of information",
                "> X'C1' command I N(S)=1 N(R)=0, 1 byte of information",
                "> X'C1' command I N(S)=2 N(R)=0, 1 byte of information",
                "> X'C1' command I N(S)=3 N(R)=0, 1 byte of information",
                "> X'C1' command I N(S)=4 N(R)=0, 1 byte of information",
                "> X'C1' command I N(S)=5 N(R)=0, 1 byte of information",
                "> X'C1' command I N(S)=6 N(R)=0, poll, 1 byte of information",
                "< X'C1' response I N(S)=0 N(R)=7, 1 byte of information",
                "< X'C1' response I N(S)=1 N(R)=7, 1 byte of information",
                "< X'C1' response I N(S)=2 N(R)=7, final, 1 byte of information",
            }), "seven frames, the window, then the poll; the secondary confirms all seven");

            line.Step(1);
            Assert.That(line.Log, Is.EqualTo(new[]
            {
                "> X'C1' command I N(S)=7 N(R)=3, 1 byte of information",
                "> X'C1' command I N(S)=0 N(R)=3, 1 byte of information",
                "> X'C1' command I N(S)=1 N(R)=3, poll, 1 byte of information",
                "< X'C1' response RR (receive ready) N(R)=2, final",
            }));
            Assert.That(line.AtSecondary, Is.EqualTo(new byte[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9 }));
            Assert.That(line.AtPrimary, Is.EqualTo(new byte[] { 0x80, 0x81, 0x82 }));
            Assert.That(line.Primary.GetQueued(0xC1), Is.EqualTo(0));
            Assert.That(b.Queued, Is.EqualTo(0));
        }

        [Test]
        public void Rnr_Busy_StopsThePrimary_UntilTheSecondaryHasRoom()
        {
            Line line = Connected(new SdlcPrimaryOptions { ReplyTimeout = Timeout }, new SdlcSecondaryOptions { Address = 0xC1 });
            SdlcSecondaryStation b = line.Secondaries[0];
            b.Busy = true;
            line.Primary.Send(0xC1, new byte[] { 1 });
            line.Primary.Send(0xC1, new byte[] { 2 });
            line.Step(2);
            Assert.That(line.Log, Is.EqualTo(new[]
            {
                "> X'C1' command I N(S)=0 N(R)=0, 1 byte of information",
                "> X'C1' command I N(S)=1 N(R)=0, poll, 1 byte of information",
                "< X'C1' response RNR (receive not ready) N(R)=0, final",
                "> X'C1' command RR (receive ready) N(R)=0, poll",
                "< X'C1' response RNR (receive not ready) N(R)=0, final",
            }), "after RNR the primary only polls");
            Assert.That(line.Primary.IsRemoteBusy(0xC1), Is.True);

            b.Busy = false;
            line.Step(2);
            Assert.That(line.Log, Is.EqualTo(new[]
            {
                "> X'C1' command RR (receive ready) N(R)=0, poll",
                "< X'C1' response RR (receive ready) N(R)=0, final",
                "> X'C1' command I N(S)=0 N(R)=0, 1 byte of information",
                "> X'C1' command I N(S)=1 N(R)=0, poll, 1 byte of information",
                "< X'C1' response RR (receive ready) N(R)=2, final",
            }), "busy cleared by RR: both frames sent again from N(R)=0");
            Assert.That(line.AtSecondary, Is.EqualTo(new byte[] { 1, 2 }));
        }

        [Test]
        public void Rej_ALostFrameIsSentAgainFromNr()
        {
            Line line = Connected(new SdlcPrimaryOptions { ReplyTimeout = Timeout }, new SdlcSecondaryOptions { Address = 0xC1, UseReject = true });
            for (int i = 0; i < 4; i++) line.Primary.Send(0xC1, new[] { (byte)(10 + i) });
            line.DropToSecondary = 1;            // the line loses I N(S)=1
            line.Step(1);
            Assert.That(line.Log, Is.EqualTo(new[]
            {
                "> X'C1' command I N(S)=0 N(R)=0, 1 byte of information",
                "> X'C1' command I N(S)=1 N(R)=0, 1 byte of information (lost)",
                "> X'C1' command I N(S)=2 N(R)=0, 1 byte of information",
                "> X'C1' command I N(S)=3 N(R)=0, poll, 1 byte of information",
                "< X'C1' response REJ (reject, send again from N(R)) N(R)=1, final",
            }));
            line.Step(1);
            Assert.That(line.Log, Is.EqualTo(new[]
            {
                "> X'C1' command I N(S)=1 N(R)=0, 1 byte of information",
                "> X'C1' command I N(S)=2 N(R)=0, 1 byte of information",
                "> X'C1' command I N(S)=3 N(R)=0, poll, 1 byte of information",
                "< X'C1' response RR (receive ready) N(R)=4, final",
            }));
            Assert.That(line.AtSecondary, Is.EqualTo(new byte[] { 10, 11, 12, 13 }), "each frame once, in order");
        }

        [Test]
        public void PollTimeout_IsRetried_AndTheLinkGoesOn()
        {
            Line line = Connected(new SdlcPrimaryOptions { ReplyTimeout = Timeout, RetryLimit = 2 }, new SdlcSecondaryOptions { Address = 0xC1 });
            line.Primary.Send(0xC1, new byte[] { 42 });
            line.DropToPrimary = 0;              // the secondary's answer is lost
            line.Step(1);
            Assert.That(line.Log, Is.EqualTo(new[]
            {
                "> X'C1' command I N(S)=0 N(R)=0, poll, 1 byte of information",
                "< X'C1' response RR (receive ready) N(R)=1, final (lost)",
            }));
            Assert.That(line.Primary.Polling, Is.EqualTo(0xC1));

            line.Now += Timeout - 1;
            line.Primary.Advance(line.Now);
            Assert.That(line.Primary.Polling, Is.EqualTo(0xC1), "not yet");
            line.Now += 1;
            line.Step(1);
            Assert.That(line.Log, Is.EqualTo(new[]
            {
                "> X'C1' command I N(S)=0 N(R)=0, poll, 1 byte of information",
                "< X'C1' response RR (receive ready) N(R)=1, final",
            }), "the same frame again; the secondary drops the copy and confirms");
            Assert.That(line.AtSecondary, Is.EqualTo(new byte[] { 42 }));
            Assert.That(line.Problems.Count, Is.EqualTo(0));
            Assert.That(line.Primary.GetState(0xC1), Is.EqualTo(SdlcLinkState.Connected));
        }

        [Test]
        public void PollTimeout_GivesUpAfterTheRetryLimit()
        {
            Line line = new Line(new SdlcPrimaryOptions { ReplyTimeout = Timeout, RetryLimit = 2 });
            line.Primary.AddSecondary(0xC5);    // nobody answers at X'C5'
            line.Primary.Connect(0xC5, false);
            int sent = 0;
            line.Primary.FrameReady += frame => sent++;
            for (int i = 0; i < 3; i++)
            {
                line.Step(1);
                line.Now += Timeout;
            }

            line.Primary.Advance(line.Now);
            Assert.That(sent, Is.EqualTo(3), "the first SNRM and two retries");
            Assert.That(line.Primary.GetState(0xC5), Is.EqualTo(SdlcLinkState.Failed));
            Assert.That(line.Problems, Is.EqualTo(new[] { "SDLC primary, station X'C5': no answer after 3 tries while connecting (SNRM); the secondary is given up." }));
            line.Step(1);
            Assert.That(sent, Is.EqualTo(3), "a failed secondary gets no more turns");
        }

        [Test]
        public void Disc_TakesTheSecondaryOffLine()
        {
            Line line = Connected(new SdlcPrimaryOptions { ReplyTimeout = Timeout }, new SdlcSecondaryOptions { Address = 0xC1 });
            line.Primary.Disconnect(0xC1);
            line.Step(2);
            Assert.That(line.Log, Is.EqualTo(new[]
            {
                "> X'C1' command DISC (disconnect), poll",
                "< X'C1' response UA (unnumbered acknowledgment), final",
            }), "no turn after Disconnected");
            Assert.That(line.Secondaries[0].Mode, Is.EqualTo(SdlcSecondaryMode.Disconnected));
            Assert.That(line.Primary.GetState(0xC1), Is.EqualTo(SdlcLinkState.Disconnected));
        }

        [Test]
        public void SecondaryRequestsDisconnect_PrimaryAnswersWithDisc()
        {
            Line line = Connected(new SdlcPrimaryOptions { ReplyTimeout = Timeout }, new SdlcSecondaryOptions { Address = 0xC1 });
            line.Secondaries[0].RequestDisconnect();
            line.Step(2);
            Assert.That(line.Log, Is.EqualTo(new[]
            {
                "> X'C1' command RR (receive ready) N(R)=0, poll",
                "< X'C1' response RD (request disconnect), final",
                "> X'C1' command DISC (disconnect), poll",
                "< X'C1' response UA (unnumbered acknowledgment), final",
            }));
        }

        [Test]
        public void FrameReject_FromTheSecondary_IsReported_AndTheLinkIsSetAgain()
        {
            Line line = Connected(new SdlcPrimaryOptions { ReplyTimeout = Timeout, MaximumInformation = 8 }, new SdlcSecondaryOptions { Address = 0xC1, MaximumInformation = 4 });
            SdlcFrameReject seen = default;
            line.Primary.FrameRejectReceived += (address, reject) => seen = reject;
            line.Primary.Send(0xC1, new byte[] { 1, 2, 3, 4, 5 });
            line.Step(2);
            Assert.That(line.Log, Is.EqualTo(new[]
            {
                "> X'C1' command I N(S)=0 N(R)=0, poll, 5 bytes of information",
                "< X'C1' response FRMR (frame reject), final: rejected control X'10', its N(S)=0 N(R)=0, reason: information field too long",
                "> X'C1' command SNRM (set normal response mode), poll",
                "< X'C1' response UA (unnumbered acknowledgment), final",
            }));
            Assert.That(seen.BufferOverrun, Is.True);
            Assert.That(line.Problems.Count, Is.EqualTo(1));
        }

        [Test]
        public void Multipoint_TwoSecondaries_ArePolledInTurn()
        {
            Line line = new Line(new SdlcPrimaryOptions { ReplyTimeout = Timeout });
            line.AddSecondary(new SdlcSecondaryOptions { Address = 0xC1 });
            line.AddSecondary(new SdlcSecondaryOptions { Address = 0xC2 });
            line.Primary.Connect(0xC1, false);
            line.Primary.Connect(0xC2, false);
            line.Step(4);
            Assert.That(line.Log, Is.EqualTo(new[]
            {
                "> X'C1' command SNRM (set normal response mode), poll",
                "< X'C1' response UA (unnumbered acknowledgment), final",
                "> X'C2' command SNRM (set normal response mode), poll",
                "< X'C2' response UA (unnumbered acknowledgment), final",
                "> X'C1' command RR (receive ready) N(R)=0, poll",
                "< X'C1' response RR (receive ready) N(R)=0, final",
                "> X'C2' command RR (receive ready) N(R)=0, poll",
                "< X'C2' response RR (receive ready) N(R)=0, final",
            }), "each secondary answers only its own polls");
        }

        [Test]
        public void Modulo128_Snrme_AndAWindowOf127()
        {
            Line line = new Line(new SdlcPrimaryOptions { ReplyTimeout = Timeout, Modulus = SdlcModulus.Modulo128, Window = 127, QueueCapacity = 130 });
            line.AddSecondary(new SdlcSecondaryOptions { Address = 0xC1, AllowExtended = true });
            line.Primary.Connect(0xC1, false);
            line.Step(1);
            Assert.That(line.Log, Is.EqualTo(new[]
            {
                "> X'C1' command SNRME (set normal response mode extended, modulo 128), poll",
                "< X'C1' response UA (unnumbered acknowledgment), final",
            }));

            for (int i = 0; i < 130; i++) line.Primary.Send(0xC1, new[] { (byte)i });
            line.Step(1);
            Assert.That(line.Log.Count, Is.EqualTo(128));
            Assert.That(line.Log[126], Is.EqualTo("> X'C1' command I N(S)=126 N(R)=0, poll, modulo 128, 1 byte of information"));
            Assert.That(line.Log[127], Is.EqualTo("< X'C1' response RR (receive ready) N(R)=127, final, modulo 128"));
            line.Step(1);
            Assert.That(line.Log, Is.EqualTo(new[]
            {
                "> X'C1' command I N(S)=127 N(R)=0, modulo 128, 1 byte of information",
                "> X'C1' command I N(S)=0 N(R)=0, modulo 128, 1 byte of information",
                "> X'C1' command I N(S)=1 N(R)=0, poll, modulo 128, 1 byte of information",
                "< X'C1' response RR (receive ready) N(R)=2, final, modulo 128",
            }));
            Assert.That(line.AtSecondary.Length, Is.EqualTo(130));
        }

        [Test]
        public void PollInterval_DelaysTheNextTurn()
        {
            Line line = Connected(new SdlcPrimaryOptions { ReplyTimeout = Timeout, PollInterval = 50 }, new SdlcSecondaryOptions { Address = 0xC1 });
            line.Now += 49;
            line.Primary.Advance(line.Now);
            Assert.That(line.Log.Count, Is.EqualTo(0));
            line.Now += 1;
            line.Step(1);
            Assert.That(line.Log.Count, Is.EqualTo(2));
        }

        [Test]
        public void OverAByteStream_ThroughRetroIOHdlc()
        {
            // The same dialogue, but every frame goes through HdlcEncoder and HdlcDecoder, delivered
            // one byte at a time.
            HdlcFramerOptions framing = new HdlcFramerOptions { SendAccm = HdlcFramerOptions.AccmNone };
            SdlcPrimaryStation primary = new SdlcPrimaryStation(new SdlcPrimaryOptions { ReplyTimeout = Timeout });
            SdlcSecondaryStation secondary = new SdlcSecondaryStation(new SdlcSecondaryOptions { Address = 0x7E });
            using SdlcHdlcLink primaryEnd = new SdlcHdlcLink(framing);
            using SdlcHdlcLink secondaryEnd = new SdlcHdlcLink(framing);
            List<byte> wireToSecondary = new List<byte>();
            List<byte> wireToPrimary = new List<byte>();
            primary.FrameReady += primaryEnd.SendFrame;
            primaryEnd.BytesReady += bytes => wireToSecondary.AddRange(bytes.ToArray());
            secondary.FrameReady += secondaryEnd.SendFrame;
            secondaryEnd.BytesReady += bytes => wireToPrimary.AddRange(bytes.ToArray());
            secondaryEnd.FrameReceived += secondary.Receive;
            primaryEnd.FrameReceived += frame => primary.Receive(frame, 0);
            List<byte> got = new List<byte>();
            secondary.InformationReceived += (address, information) => got.AddRange(information.ToArray());

            primary.AddSecondary(0x7E);          // an address that must be escaped in the stream
            primary.Connect(0x7E, false);
            primary.Send(0x7E, new byte[] { 0x7E, 0x7D, 0x00 });
            for (int turn = 0; turn < 3; turn++)
            {
                primary.Advance(0);
                if (turn == 0)
                {
                    // Flag, the address X'7E' escaped as 7D 5E, SNRM with poll; then the check and a flag.
                    Assert.That(wireToSecondary.GetRange(0, 4).ToArray(), Is.EqualTo(new byte[] { 0x7E, 0x7D, 0x5E, 0x93 }));
                    Assert.That(wireToSecondary[wireToSecondary.Count - 1], Is.EqualTo(0x7E));
                }

                Deliver(wireToSecondary, secondaryEnd);
                Deliver(wireToPrimary, primaryEnd);
            }

            Assert.That(primary.GetState(0x7E), Is.EqualTo(SdlcLinkState.Connected));
            Assert.That(got, Is.EqualTo(new byte[] { 0x7E, 0x7D, 0x00 }));
            Assert.That(primaryEnd.Statistics.GoodFrames, Is.EqualTo(3));
            Assert.That(secondaryEnd.Statistics.FcsErrors, Is.EqualTo(0));

            static void Deliver(List<byte> wire, SdlcHdlcLink end)
            {
                byte[] bytes = wire.ToArray();
                wire.Clear();
                for (int i = 0; i < bytes.Length; i++) end.ReceiveBytes(new[] { bytes[i] });
            }
        }

        [Test]
        public void Options_AreChecked()
        {
            Assert.Throws<ArgumentException>(() => new SdlcPrimaryStation(new SdlcPrimaryOptions { ReplyTimeout = 0 }));
            Assert.Throws<ArgumentException>(() => new SdlcPrimaryStation(new SdlcPrimaryOptions { ReplyTimeout = 1, Window = 8 }));
            Assert.Throws<ArgumentException>(() => new SdlcPrimaryStation(new SdlcPrimaryOptions { ReplyTimeout = 1, Modulus = SdlcModulus.Modulo128, Window = 128 }));
            Assert.Throws<ArgumentException>(() => new SdlcSecondaryStation(new SdlcSecondaryOptions { Address = 0xFF }));
            SdlcPrimaryStation p = new SdlcPrimaryStation(new SdlcPrimaryOptions { ReplyTimeout = 1 });
            p.AddSecondary(0xC1);
            Assert.Throws<ArgumentException>(() => p.AddSecondary(0xC1));
            Assert.Throws<ArgumentException>(() => p.AddSecondary(0x00));
            Assert.Throws<ArgumentException>(() => p.Connect(0xC2, false));
        }

        private static Line Connected(SdlcPrimaryOptions primary, SdlcSecondaryOptions secondary)
        {
            Line line = new Line(primary);
            line.AddSecondary(secondary);
            line.Primary.Connect(secondary.Address, false);
            line.Step(1);
            Assert.That(line.Primary.GetState(secondary.Address), Is.EqualTo(SdlcLinkState.Connected));
            line.Log.Clear();
            line.States.Clear();
            return line;
        }

        /// <summary>
        /// The simulated line. Frames are queued and delivered after each call returns.
        /// </summary>
        private sealed class Line
        {
            private readonly Queue<byte[]> _toSecondaries = new Queue<byte[]>();
            private readonly Queue<byte[]> _toPrimary = new Queue<byte[]>();
            private readonly List<byte> _atSecondary = new List<byte>();
            private readonly List<byte> _atPrimary = new List<byte>();
            private readonly SdlcPrimaryOptions _options;
            private int _primaryFrames;
            private int _secondaryFrames;

            public Line(SdlcPrimaryOptions options)
            {
                _options = options;
                Primary = new SdlcPrimaryStation(options);
                Primary.FrameReady += frame => _toSecondaries.Enqueue(frame.ToArray());
                Primary.InformationReceived += (address, information) => _atPrimary.AddRange(information.ToArray());
                Primary.StateChanged += (address, state) => States.Add(address.ToString("X2") + " " + state);
                Primary.Problem += (address, message) => Problems.Add(message);
            }

            public SdlcPrimaryStation Primary { get; }

            public List<SdlcSecondaryStation> Secondaries { get; } = new List<SdlcSecondaryStation>();

            public List<string> Log { get; } = new List<string>();

            public List<string> States { get; } = new List<string>();

            public List<string> Problems { get; } = new List<string>();

            public long Now { get; set; }

            /// <summary>
            /// Gets or sets the 0-based number, counted from now, of the next frame to the secondaries to lose; -1 for none.
            /// </summary>
            public int DropToSecondary { get; set; } = -1;

            /// <summary>
            /// Gets or sets the same for frames to the primary, counted from 0.
            /// </summary>
            public int DropToPrimary { get; set; } = -1;

            public byte[] AtSecondary => _atSecondary.ToArray();

            public byte[] AtPrimary => _atPrimary.ToArray();

            public void AddSecondary(SdlcSecondaryOptions options)
            {
                SdlcSecondaryStation s = new SdlcSecondaryStation(options);
                s.FrameReady += frame => _toPrimary.Enqueue(frame.ToArray());
                s.InformationReceived += (address, information) => _atSecondary.AddRange(information.ToArray());
                Secondaries.Add(s);
                Primary.AddSecondary(options.Address);
            }

            /// <summary>
            /// Lets the primary take this many turns, delivering every frame each way. The log starts afresh.
            /// </summary>
            public void Step(int turns)
            {
                Log.Clear();
                _primaryFrames = 0;
                _secondaryFrames = 0;
                for (int t = 0; t < turns; t++)
                {
                    Primary.Advance(Now);
                    Deliver();
                }
            }

            private void Deliver()
            {
                while (_toSecondaries.Count != 0 || _toPrimary.Count != 0)
                {
                    while (_toSecondaries.Count != 0)
                    {
                        byte[] frame = _toSecondaries.Dequeue();
                        bool lost = _primaryFrames++ == DropToSecondary;
                        Log.Add("> " + Describe(frame, true) + (lost ? " (lost)" : string.Empty));
                        if (lost) continue;
                        for (int i = 0; i < Secondaries.Count; i++) Secondaries[i].Receive(frame);
                    }

                    while (_toPrimary.Count != 0)
                    {
                        byte[] frame = _toPrimary.Dequeue();
                        bool lost = _secondaryFrames++ == DropToPrimary;
                        Log.Add("< " + Describe(frame, false) + (lost ? " (lost)" : string.Empty));
                        if (lost) continue;
                        Primary.Receive(frame, Now);
                    }
                }

                if (_primaryFrames > DropToSecondary) DropToSecondary = -1;
                if (_secondaryFrames > DropToPrimary) DropToPrimary = -1;
            }

            private string Describe(byte[] frame, bool command)
            {
                // A logging line knows the link's modulus; unnumbered frames are the same in both.
                SdlcModulus modulus = _options.Modulus;
                if (frame.Length > 1 && (frame[1] & 3) == 3) modulus = SdlcModulus.Modulo8;
                Assert.That(SdlcFrame.TryDecode(frame, command, modulus, out SdlcFrame f), Is.True);
                return f.Describe();
            }
        }
    }
}
