//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Text;
using System.Threading;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using RetroIO.Protocols.X25.Client;
using RetroIO.Protocols.X25.Modules;

namespace RetroIO.Protocols.X25.Tests
{
    /// <summary>
    /// End-to-end tests for the console PAD path: a <see cref="PadClient"/> driven over the clean
    /// <see cref="X25Client"/> (exactly as the x25pad program wires it) against a loopback echo peer. The
    /// PAD is exercised through <see cref="PadClient.OnKey"/> just as keystrokes would drive it, so the full
    /// X.28 command handling, call setup, data forwarding, and echo delivery are covered without a terminal.
    /// </summary>
    [TestFixture]
    public class PadClientInteropTests
    {
        /// <summary>
        /// Typing <c>CALL 200</c> connects the PAD to the peer, and typed data is echoed back and delivered
        /// to the PAD's data-received event.
        /// </summary>
        [Test]
        public void Pad_CallCommand_Connects_And_EchoesTypedData()
        {
            using LoopbackX25Peer peer = new LoopbackX25Peer("200");
            using X25Client client = new X25Client { ServiceName = "pad-test" };

            X25ClientPadTransport transport = new X25ClientPadTransport(client);
            PadClient pad = new PadClient(NullLogger.Instance, transport)
            {
                LocalAddress = "10000"
            };

            // Inbound wiring, identical to the x25pad program.
            client.SetOnConnected((c, vc) => pad.NotifyCallAccepted(vc.Lcn));
            client.SetOnData((c, vc, data, length, qBit, mBit, dBit) => pad.DeliverData(vc.Lcn, data, qBit));
            client.SetOnClear((c, vc, cause, diagnostic) => pad.DeliverClear(vc.Lcn));

            ManualResetEventSlim connected = new ManualResetEventSlim(false);
            ManualResetEventSlim gotEcho = new ManualResetEventSlim(false);
            StringBuilder received = new StringBuilder();

            pad.ConnectionStateChanged += (sender, e) =>
            {
                if (e.State == PadConnectionState.Connected)
                {
                    connected.Set();
                }
            };
            pad.DataReceived += (sender, e) =>
            {
                received.Append(e.Data);
                if (received.ToString().Contains("HELLO"))
                {
                    gotEcho.Set();
                }
            };

            client.Open(new X25ClientConfig
            {
                Host = "127.0.0.1",
                Port = (ushort)peer.Port,
                LocalAddress = "10000",
                Framing = X25ClientFraming.Xot
            }, NullLogger.Instance);

            pad.Initialize();

            // Place the call by typing the X.28 command, then Enter (CR+LF).
            TypeLine(pad, "CALL 200");
            Assert.That(connected.Wait(3000), Is.True, "the PAD should connect after CALL 200");

            // In data-transfer mode: typed data is forwarded, echoed by the peer, and delivered back.
            TypeLine(pad, "HELLO");
            Assert.That(gotEcho.Wait(3000), Is.True, "the peer's echo of typed data should reach the PAD");

            pad.Dispose();
        }

        /// <summary>
        /// Typing <c>CLR</c> after connecting tears the circuit down.
        /// </summary>
        [Test]
        public void Pad_ClearCommand_Disconnects()
        {
            using LoopbackX25Peer peer = new LoopbackX25Peer("200");
            using X25Client client = new X25Client { ServiceName = "pad-test" };

            X25ClientPadTransport transport = new X25ClientPadTransport(client);
            PadClient pad = new PadClient(NullLogger.Instance, transport)
            {
                LocalAddress = "10000"
            };

            client.SetOnConnected((c, vc) => pad.NotifyCallAccepted(vc.Lcn));
            client.SetOnData((c, vc, data, length, qBit, mBit, dBit) => pad.DeliverData(vc.Lcn, data, qBit));
            client.SetOnClear((c, vc, cause, diagnostic) => pad.DeliverClear(vc.Lcn));

            ManualResetEventSlim connected = new ManualResetEventSlim(false);
            ManualResetEventSlim disconnected = new ManualResetEventSlim(false);
            pad.ConnectionStateChanged += (sender, e) =>
            {
                if (e.State == PadConnectionState.Connected)
                {
                    connected.Set();
                }
                else if (e.State == PadConnectionState.Disconnected)
                {
                    disconnected.Set();
                }
            };

            client.Open(new X25ClientConfig
            {
                Host = "127.0.0.1",
                Port = (ushort)peer.Port,
                LocalAddress = "10000",
                Framing = X25ClientFraming.Xot
            }, NullLogger.Instance);

            pad.Initialize();

            TypeLine(pad, "CALL 200");
            Assert.That(connected.Wait(3000), Is.True, "the PAD should connect after CALL 200");

            // In data-transfer mode a PAD command is only recognized after escaping to command mode with
            // DLE (Ctrl+P, 0x10), per ITU-T X.28; then CLR clears the call.
            pad.OnKey('\u0010');
            TypeLine(pad, "CLR");
            Assert.That(disconnected.Wait(3000), Is.True, "the PAD should disconnect after CLR");

            pad.Dispose();
        }

        /// <summary>
        /// Resets over the wire, wired as the x25pad program does: the far end's reset shows RESET DTE on the PAD
        /// (X.28 3.5.7), the PAD's RESET command reaches the far end, and the call carries data after both.
        /// </summary>
        [Test]
        public void Pad_ResetsBothWays_AndTheCallStays()
        {
            using LoopbackX25Peer peer = new LoopbackX25Peer("200");
            using X25Client client = new X25Client { ServiceName = "pad-test" };
            X25ClientPadTransport transport = new X25ClientPadTransport(client);
            PadClient pad = new PadClient(NullLogger.Instance, transport) { LocalAddress = "10000" };
            client.SetOnConnected((c, vc) => pad.NotifyCallAccepted(vc.Lcn));
            client.SetOnData((c, vc, data, length, qBit, mBit, dBit) => pad.DeliverData(vc.Lcn, data, qBit));
            client.SetOnClear((c, vc, cause, diagnostic) => pad.DeliverClear(vc.Lcn, cause, diagnostic));
            // The client reports a reset when it is complete: the far end's at once, the PAD's own when the
            // far end's Reset Confirmation is in (X25Layer.OnResetConfirmation).
            int resetsDone = 0;
            client.SetOnReset((c, vc, cause, diagnostic) =>
            {
                pad.DeliverReset(vc.Lcn, cause, diagnostic);
                Interlocked.Increment(ref resetsDone);
            });

            ManualResetEventSlim connected = new ManualResetEventSlim(false);
            StringBuilder received = new StringBuilder();
            object gate = new object();
            pad.ConnectionStateChanged += (sender, e) =>
            {
                if (e.State == PadConnectionState.Connected)
                {
                    connected.Set();
                }
            };
            pad.DataReceived += (sender, e) => { lock (gate) { received.Append(e.Data); } };
            Func<string, bool> seen = text => { lock (gate) { return received.ToString().Contains(text); } };

            client.Open(new X25ClientConfig { Host = "127.0.0.1", Port = (ushort)peer.Port, LocalAddress = "10000", Framing = X25ClientFraming.Xot }, NullLogger.Instance);
            pad.Initialize();
            TypeLine(pad, "CALL 200");
            Assert.That(connected.Wait(3000), Is.True, "the PAD should connect after CALL 200");

            // The peer is a DTE: its packet layer sends a DTE's own cause as "DTE originated" (X.25 5.4.3.1), so
            // the PAD shows RESET DTE whatever cause the peer asked for.
            Assert.That(peer.ResetLastCall(0x07, 0), Is.True);
            Assert.That(SpinWait.SpinUntil(() => seen("RESET DTE 0"), 3000), Is.True, "the far end's reset on the PAD: " + received);

            // The peer's layer also reports its own reset once confirmed (X25Layer.OnResetConfirmation), so count on.
            Assert.That(SpinWait.SpinUntil(() => peer.ResetsSeen == 1, 3000), Is.True, "the peer's own reset completed");
            pad.OnKey('\u0010');
            TypeLine(pad, "RESET");
            Assert.That(SpinWait.SpinUntil(() => peer.ResetsSeen == 2, 3000), Is.True, "the PAD's RESET at the far end");
            Assert.That(seen("ERR"), Is.False, received.ToString());

            // The far end has the PAD's Reset Request, but the PAD's circuit stays in "reset request" (X.25 d2)
            // until the confirmation is back, and data offered meanwhile is not sent: X.29 annex A.4.1.1, "there
            // may be a loss of data characters in any case of reset". Typing HELLO before that is the race this
            // test lost in CI (build 51878457273): the PAD's own "RESET DTE 0" came after the resume line.
            Assert.That(SpinWait.SpinUntil(() => Volatile.Read(ref resetsDone) == 2, 3000), Is.True, "the PAD's own reset completed");

            TypeLine(pad, "DATA");
            TypeLine(pad, "HELLO");
            Assert.That(SpinWait.SpinUntil(() => seen("HELLO"), 3000), Is.True, "the call carries data after both resets: " + received);

            pad.Dispose();
        }

        /// <summary>
        /// PSS style over a real XOT connection: the far end clears after one echoed line, and the PAD prints the PSS
        /// clear line with the call time and the counts the packet layer made (one data packet each way).
        /// </summary>
        [Test]
        public void PssStyle_RemoteClear_ShowsCallTimeAndPacketCounts()
        {
            using LoopbackX25Peer peer = new LoopbackX25Peer("200");
            using X25Client client = new X25Client { ServiceName = "pad-test" };
            X25ClientPadTransport transport = new X25ClientPadTransport(client);
            PadClient pad = new PadClient(NullLogger.Instance, transport) { LocalAddress = "10000", Style = RetroIO.Protocols.X25.Protocols.PadStyle.Pss };
            client.SetOnConnected((c, vc) => pad.NotifyCallAccepted(vc.Lcn));
            client.SetOnData((c, vc, data, length, qBit, mBit, dBit) => pad.DeliverData(vc.Lcn, data, qBit));
            client.SetOnClear((c, vc, cause, diagnostic) => pad.DeliverClear(vc.Lcn, cause, diagnostic));

            ManualResetEventSlim connected = new ManualResetEventSlim(false);
            StringBuilder received = new StringBuilder();
            object gate = new object();
            pad.ConnectionStateChanged += (sender, e) => { if (e.State == PadConnectionState.Connected) { connected.Set(); } };
            pad.DataReceived += (sender, e) => { lock (gate) { received.Append(e.Data); } };
            Func<string> text = () => { lock (gate) { return received.ToString(); } };

            client.Open(new X25ClientConfig { Host = "127.0.0.1", Port = (ushort)peer.Port, LocalAddress = "10000", Framing = X25ClientFraming.Xot }, NullLogger.Instance);
            pad.Initialize();
            // Enter as the x25pad console sends it: CR only. A CR LF would add a packet: the CR starts the
            // call, and when the call is accepted before the PAD reads the LF, the LF goes out as data. That
            // happened on the GitHub runner (run 45063375463: the peer's trace showed a data packet holding
            // only 0A, echoed back, so the counts read 2 2).
            TypeCr(pad, "CALL 200");
            Assert.That(connected.Wait(3000), Is.True);
            TypeCr(pad, "HELLO");
            Assert.That(SpinWait.SpinUntil(() => text().Contains("HELLO"), 3000), Is.True, text());

            Assert.That(peer.ClearLastCall(0, 0), Is.True);
            Assert.That(SpinWait.SpinUntil(() => System.Text.RegularExpressions.Regex.IsMatch(text(), @"CLR DTE \(00\) 00:00:00:\d\d 1 1\r\n"), 3000), Is.True, () => text() + "\npackets at the peer:\n" + peer.Trace);

            pad.Dispose();
        }

        /// <summary>
        /// Feeds a line of characters to the PAD followed by Enter (CR+LF), matching how the console front-end
        /// drives it.
        /// </summary>
        /// <param name="pad">
        /// The PAD to drive.
        /// </param>
        /// <param name="text">
        /// The characters to type before Enter.
        /// </param>
        private static void TypeCr(PadClient pad, string line)
        {
            // A CR alone, as the x25pad console sends Enter.
            for (int i = 0; i < line.Length; i++)
            {
                pad.OnKey(line[i]);
            }

            pad.OnKey('\r');
        }

        private static void TypeLine(PadClient pad, string text)
        {
            for (int i = 0; i < text.Length; i++)
            {
                pad.OnKey(text[i]);
            }

            // Enter sends CR+LF (X.28 line handling), as the console front-end does.
            pad.OnKey('\r');
            pad.OnKey('\n');
        }
    }
}
