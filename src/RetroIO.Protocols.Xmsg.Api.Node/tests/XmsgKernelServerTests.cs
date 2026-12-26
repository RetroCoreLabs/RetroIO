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
using RetroIO.Protocols.Xmsg.Api;
using RetroIO.Protocols.Xmsg.Api.Node;
using RetroIO.Protocols.Xmsg.Node.Services;

using Xunit;

namespace RetroIO.Protocols.Xmsg.Api.Node.Tests
{
    /// <summary>
    /// Proves the bridge carries traffic both ways between the manual-shaped API and the node's
    /// frame-shaped world.
    /// </summary>
    public sealed class XmsgKernelServerTests
    {
        /// <summary>
        /// A datagram arriving from the node becomes a message on the addressed kernel port, with
        /// the sender's magic number recoverable exactly as the manual says.
        /// </summary>
        [Fact]
        public void Inbound_DatagramBecomesAMessageOnThePort()
        {
            XmsgKernel kernel = new XmsgKernel(102, 0x1111, null);
            XmsgKernelServer bridge = new XmsgKernelServer(kernel, "*DEMO", 4);

            XmsgPortNumber port;
            kernel.OpenPort(out port);
            XmsgMagicNumber mine;
            kernel.ConvertPortToMagic(port, out mine);
            bridge.RegisterPort(mine.PortWord);

            XmsgMagicNumber theirs = XmsgMagicNumber.Create(100, 5, 43);
            XmsgFrame incoming = BuildFrame(theirs, mine, Encoding.ASCII.GetBytes("HELLO"));

            IReadOnlyList<XmsgFrame> replies = bridge.Handle(incoming, new FakeTransport());

            Assert.Empty(replies);

            XmsgReceiveResult received = kernel.Receive(port, XmsgWaitOptions.None);
            Assert.True(received.Received);
            Assert.Equal(5, received.Length);
            Assert.Equal(theirs, kernel.GetMessageStatus(received.Message).Sender);

            byte[] body = new byte[5];
            int read;
            kernel.Read(received.Message, body, 0, out read);
            Assert.Equal("HELLO", Encoding.ASCII.GetString(body));
        }

        /// <summary>
        /// A kernel send to another system leaves as a datagram addressed to that system's node,
        /// carrying our port as the source.
        /// </summary>
        [Fact]
        public void Outbound_KernelSendBecomesADatagram()
        {
            // Create wires the kernel and the bridge to each other in the one order that works.
            XmsgKernelServer wiredBridge = XmsgKernelServer.Create(102, 0x1111, "*DEMO", 4);
            XmsgKernel wired = wiredBridge.Kernel;

            XmsgPortNumber port;
            wired.OpenPort(out port);
            XmsgMagicNumber mine;
            wired.ConvertPortToMagic(port, out mine);

            FakeTransport transport = new FakeTransport();

            // A datagram must arrive first so the bridge has a transport to build replies with.
            XmsgMagicNumber remote = XmsgMagicNumber.Create(100, 5, 43);
            wiredBridge.RegisterPort(mine.PortWord);
            wiredBridge.Handle(BuildFrame(remote, mine, Array.Empty<byte>()), transport);
            wired.Receive(port, XmsgWaitOptions.None);

            XmsgMessageIdentifier message;
            wired.ReserveBuffer(4, XmsgBufferOptions.None, out message);
            int written;
            wired.Write(message, Encoding.ASCII.GetBytes("PONG"), 0, false, out written);

            Assert.False(wired.Send(remote, port, XmsgSendFlags.None).IsError);

            IReadOnlyList<XmsgFrame> pending = wiredBridge.DrainPending(transport);
            Assert.Single(pending);
            Assert.Equal(100, transport.LastRemoteNode);
            Assert.Equal(remote.PortWord, transport.LastClientPort);
            Assert.Equal(mine.PortWord, transport.LastSourcePort);
            Assert.Equal("PONG", Encoding.ASCII.GetString(transport.LastPayload));
        }

        /// <summary>
        /// A datagram the kernel queued before a datagram arrived is not lost when the arrival is
        /// handled: it is still handed out, once.
        /// </summary>
        [Fact]
        public void Handle_DoesNotDropDatagramsQueuedEarlier()
        {
            XmsgKernelServer bridge = XmsgKernelServer.Create(102, 0x1111, "*DEMO", 4);
            XmsgKernel kernel = bridge.Kernel;
            FakeTransport transport = new FakeTransport();
            bridge.AttachTransport(transport);

            XmsgPortNumber port;
            kernel.OpenPort(out port);
            XmsgMagicNumber mine;
            kernel.ConvertPortToMagic(port, out mine);
            bridge.RegisterPort(mine.PortWord);
            XmsgMagicNumber remote = XmsgMagicNumber.Create(100, 5, 43);

            // Queue one outgoing datagram and do NOT drain it.
            XmsgMessageIdentifier message;
            kernel.ReserveBuffer(4, XmsgBufferOptions.None, out message);
            int written;
            kernel.Write(message, Encoding.ASCII.GetBytes("KEEP"), 0, false, out written);
            Assert.False(kernel.Send(remote, port, XmsgSendFlags.None).IsError);

            // A datagram arrives and is handled before the queue was drained.
            IReadOnlyList<XmsgFrame> fromHandle = bridge.Handle(
                BuildFrame(remote, mine, Encoding.ASCII.GetBytes("HI")), transport);
            IReadOnlyList<XmsgFrame> fromDrain = bridge.DrainPending(transport);

            // Exactly one copy of the queued datagram comes out, from one of the two calls.
            Assert.Equal(1, fromHandle.Count + fromDrain.Count);
        }

        /// <summary>
        /// Only registered ports are routed here, so the node does not hand this server traffic
        /// belonging to another one.
        /// </summary>
        [Fact]
        public void OwnsPort_OnlyReportsRegisteredPorts()
        {
            XmsgKernel kernel = new XmsgKernel(102, 0x1111, null);
            XmsgKernelServer bridge = new XmsgKernelServer(kernel, "*DEMO", 4);

            Assert.False(bridge.OwnsPort(1218));

            bridge.RegisterPort(1218);
            Assert.True(bridge.OwnsPort(1218));

            bridge.UnregisterPort(1218);
            Assert.False(bridge.OwnsPort(1218));
        }

        /// <summary>
        /// Without a transport there is no way off this system, and the send says so rather than
        /// silently dropping the message.
        /// </summary>
        [Fact]
        public void Outbound_BeforeAnyTransport_Fails()
        {
            XmsgKernelServer bridge = new XmsgKernelServer(
                new XmsgKernel(102, 0x1111, null), "*DEMO", 4);

            XmsgStatus status = bridge.Send(
                XmsgMagicNumber.Create(100, 5, 43),
                XmsgMagicNumber.Create(102, 1, 7),
                Encoding.ASCII.GetBytes("X"),
                XmsgSendFlags.None);

            Assert.True(status.IsError);
            Assert.Equal(XmsgError.XENRU, status.Error);
        }

        /// <summary>
        /// The server's registry identity is what the node advertises.
        /// </summary>
        [Fact]
        public void Identity_ReportsNameAndPorts()
        {
            XmsgKernelServer bridge = new XmsgKernelServer(
                new XmsgKernel(102, 0x1111, null), "*DEMO", 4);

            Assert.Equal("*DEMO", bridge.Name);
            Assert.Equal(4, bridge.LogicalPort);
            // The wire port is the low word of a magic number: the high nine bits are the logical
            // port, the low seven bits are the random part. Spec: XMSG-WIRE-PORT-IS-MAGIC-LOW-WORD.
            Assert.Equal(4, bridge.WirePort >> 7);
            Assert.True(XmsgRandomGenerator.IsMintable(bridge.WirePort & 0x7F));
            Assert.False(bridge.AdvancesOutputOnAck);
        }

        /// <summary>
        /// The low seven bits of the wire port are the first draw of the generator the server was
        /// seeded with, and the high nine bits are the logical port.
        /// </summary>
        [Fact]
        public void WirePort_HasLogicalPortHighAndGeneratorDrawLow()
        {
            XmsgKernelServer bridge = new XmsgKernelServer(
                new XmsgKernel(102, 0x1111, null), "*DEMO", 4, 0x4321);

            int expectedRandom = new XmsgRandomGenerator(0x4321).Next();

            Assert.Equal(4, bridge.WirePort >> 7);
            Assert.Equal(expectedRandom, bridge.WirePort & 0x7F);
        }

        /// <summary>
        /// The wire port is drawn once, so it does not change while the server lives.
        /// </summary>
        [Fact]
        public void WirePort_IsFixedForTheLifeOfTheServer()
        {
            XmsgKernelServer bridge = new XmsgKernelServer(
                new XmsgKernel(102, 0x1111, null), "*DEMO", 4, 0x4321);

            ushort first = bridge.WirePort;
            Assert.Equal(first, bridge.WirePort);
            Assert.Equal(first, bridge.WirePort);
        }

        /// <summary>
        /// Different generator seeds give different random parts, so the part really comes from
        /// the generator and is not a constant.
        /// </summary>
        [Fact]
        public void WirePort_DiffersBetweenSeeds()
        {
            XmsgKernelServer a = new XmsgKernelServer(
                new XmsgKernel(102, 0x1111, null), "*DEMO", 4, 0x0001);
            XmsgKernelServer b = new XmsgKernelServer(
                new XmsgKernel(102, 0x1111, null), "*DEMO", 4, 0x0002);

            Assert.NotEqual(a.WirePort, b.WirePort);
            Assert.Equal(a.WirePort >> 7, b.WirePort >> 7);
        }

        /// <summary>
        /// For every logical port from 1 to 511, the high nine bits of the wire port are that port and the low
        /// seven bits are a value the generator can mint. No port overflows into another port's bits.
        /// </summary>
        [Fact]
        public void WirePort_EveryLogicalPort_HasPortHighAndMintableRandomLow()
        {
            for (int logical = 1; logical <= 511; logical++)
            {
                XmsgKernelServer bridge = new XmsgKernelServer(
                    new XmsgKernel(102, 0x1111, null), "*DEMO", logical, 0x4321);

                Assert.Equal(logical, bridge.WirePort >> 7);
                Assert.True(XmsgRandomGenerator.IsMintable(bridge.WirePort & 0x7F), "logical port " + logical);
            }
        }

        /// <summary>
        /// The three-argument constructor uses DefaultWirePortSeed: its random part is the first draw of a
        /// generator started from that seed.
        /// </summary>
        [Fact]
        public void WirePort_ThreeArgumentConstructor_UsesTheDefaultSeed()
        {
            XmsgKernelServer bridge = new XmsgKernelServer(
                new XmsgKernel(102, 0x1111, null), "*DEMO", 9);

            int expectedRandom = new XmsgRandomGenerator(XmsgKernelServer.DefaultWirePortSeed).Next();

            Assert.Equal(9, bridge.WirePort >> 7);
            Assert.Equal(expectedRandom, bridge.WirePort & 0x7F);
        }

        /// <summary>
        /// The same inputs give the same wire port, so a restarted node registers on the same port.
        /// </summary>
        [Fact]
        public void WirePort_SameSeedAndPort_GiveTheSameWirePort()
        {
            XmsgKernelServer a = new XmsgKernelServer(
                new XmsgKernel(102, 0x1111, null), "*DEMO", 4, 0x4321);
            XmsgKernelServer b = new XmsgKernelServer(
                new XmsgKernel(103, 0x2222, null), "*OTHER", 4, 0x4321);

            Assert.Equal(a.WirePort, b.WirePort);
        }

        /// <summary>
        /// Create hands its port seed to the wire port as well as to the kernel, so the random part comes from
        /// the seed the caller gave and not from the default.
        /// </summary>
        [Fact]
        public void Create_PassesThePortSeedToTheWirePort()
        {
            XmsgKernelServer bridge = XmsgKernelServer.Create(102, 0x4321, "*DEMO", 4);

            int expectedRandom = new XmsgRandomGenerator(0x4321).Next();

            Assert.Equal(4, bridge.WirePort >> 7);
            Assert.Equal(expectedRandom, bridge.WirePort & 0x7F);
        }

        /// <summary>
        /// Two Create calls with different port seeds give different wire ports for the same logical port.
        /// </summary>
        [Fact]
        public void Create_DifferentPortSeeds_GiveDifferentWirePorts()
        {
            XmsgKernelServer a = XmsgKernelServer.Create(102, 0x0001, "*DEMO", 4);
            XmsgKernelServer b = XmsgKernelServer.Create(102, 0x0002, "*DEMO", 4);

            Assert.NotEqual(a.WirePort, b.WirePort);
        }

        /// <summary>
        /// A letter from the wire to a name a task claimed in the XROUT name table reaches that task,
        /// whole: XSLET header first, the sender's data behind it.
        /// </summary>
        /// <remarks>
        /// The frame is the captured connect letter's header and sub-header (frame 0 of the
        /// connect-to capture, also in XroutLetterFramingTests), up to the letter at offset 28, with
        /// a letter to <c>*CHAT</c> carrying a chat join behind it. Before 2026-11-10 the bridge
        /// delivered a letter for port 0 to the kernel, which no task owns, and it was lost.
        /// </remarks>
        [Fact]
        public void Inbound_LetterToAClaimedName_ReachesTheTaskWithItsHeader()
        {
            XmsgKernel kernel = new XmsgKernel(102, 0x1111, null);
            XroutDirectory directory = new XroutDirectory();
            XmsgKernelServer bridge = new XmsgKernelServer(kernel, "*KERNEL", 4) { Directory = directory };

            XmsgPortNumber port;
            kernel.OpenPort(out port);
            XmsgMagicNumber mine;
            kernel.ConvertPortToMagic(port, out mine);
            Assert.Equal(XroutError.XRSOK, directory.RegisterName("*CHAT", kernel, mine));

            Assert.True(bridge.AnswersName("*CHAT"));
            Assert.False(bridge.AnswersName("*TADADM"));

            byte[] join = { 1, 5, (byte)'R', (byte)'O', (byte)'N', (byte)'N', (byte)'Y', 0, 0 };
            byte[] letter = XroutLetter.Build(0, "*CHAT", join);
            byte[] head = FromHex("2113000E0066006700040400DA0D210086E400660000006702450400");
            byte[] wire = new byte[head.Length + letter.Length];
            head.CopyTo(wire, 0);
            letter.CopyTo(wire, head.Length);

            bridge.Handle(XmsgFrame.Parse(wire), new FakeTransport());

            XmsgReceiveResult received = kernel.Receive(port, XmsgWaitOptions.None);
            Assert.True(received.Received);
            Assert.Equal(XmsgMessageType.XMROU, received.MessageType);
            Assert.Equal(letter.Length, received.Length);
            byte[] got = new byte[letter.Length];
            int read;
            kernel.Read(received.Message, got, 0, out read);
            Assert.Equal(letter, got);
        }

        /// <summary>
        /// A message whose XMCSM and header length word both say 0400h but whose body is 6 bytes reaches the
        /// program as 6 bytes: the length a program sees is the body length, not XMCSM.
        /// </summary>
        /// <remarks>
        /// Measured on real SINTRAN III VSX/500 L in nd100x, 2026-12-06 (nd-lang
        /// docs/measurements/xmsg-remote-hdlc-2-2026-12-06.md, section 3, the RCVX04 row): XFRCV gave X 6 for this
        /// frame. The header and sub-header are that frame's, from 901:00DD to the probe's port, with the port word
        /// put in for this test's port; the information field ends at the body, as LAPB hands it over (no FCS).
        /// </remarks>
        [Fact]
        public void Inbound_XmcsmLargerThanTheBody_TheProgramGetsTheBodyLength()
        {
            XmsgKernel kernel = new XmsgKernel(100, 0x1111, null);
            XmsgKernelServer bridge = new XmsgKernelServer(kernel, "*KERNEL", 4);

            XmsgPortNumber port;
            kernel.OpenPort(out port);
            XmsgMagicNumber mine;
            kernel.ConvertPortToMagic(port, out mine);

            byte[] head = FromHex("2113000E006403850000" + "0400" + "DAEF" + "21008200" + "0064" + mine.PortWord.ToString("X4") + "038500DD" + "0400");
            byte[] body = Encoding.ASCII.GetBytes("RCVX04");
            byte[] wire = new byte[head.Length + body.Length];
            head.CopyTo(wire, 0);
            body.CopyTo(wire, head.Length);

            bridge.Handle(XmsgFrame.Parse(wire), new FakeTransport());

            XmsgReceiveResult received = kernel.Receive(port, XmsgWaitOptions.None);
            Assert.True(received.Received);
            Assert.Equal(XmsgMessageType.XMTNO, received.MessageType);
            Assert.Equal(body.Length, received.Length);
            byte[] got = new byte[body.Length];
            int read;
            kernel.Read(received.Message, got, 0, out read);
            Assert.Equal(body, got);
        }

        private static byte[] FromHex(string hex)
        {
            byte[] bytes = new byte[hex.Length / 2];
            for (int i = 0; i < bytes.Length; i++)
            {
                bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            }

            return bytes;
        }

        /// <summary>
        /// A SECURE message the far node refuses with an error frame comes back to the port that
        /// sent it as a returned message (XMTRE), with the refusal's error and the unreachable port
        /// as its sender - what SINTRAN does (RetroIO BUGS.md, kernel bridge, part 1).
        /// </summary>
        [Fact]
        public void RefusedSecureMessage_ComesBackToTheSender()
        {
            XmsgKernelServer bridge = XmsgKernelServer.Create(102, 0x1111, "*DEMO", 4);
            XmsgKernel kernel = bridge.Kernel;
            XmsgPortNumber port;
            kernel.OpenPort(out port);
            XmsgMagicNumber mine;
            kernel.ConvertPortToMagic(port, out mine);
            FakeTransport transport = new FakeTransport();
            XmsgMagicNumber remote = XmsgMagicNumber.Create(100, 5, 43);
            bridge.RegisterPort(mine.PortWord);
            bridge.Handle(BuildFrame(remote, mine, Array.Empty<byte>()), transport);
            kernel.Receive(port, XmsgWaitOptions.None);

            XmsgFrame sent = SendOne(bridge, kernel, port, remote, transport, XmsgSendFlags.Secure);
            Assert.True(kernel.Receive(port, XmsgWaitOptions.None).Status.IsNotTerminated);

            bridge.NotifyRejected(sent.Header.DestinationNode, sent.Header.Flags1, XmsgError.XEIMA);

            XmsgReceiveResult back = kernel.Receive(port, XmsgWaitOptions.None);
            Assert.Equal(XmsgMessageType.XMTRE, back.MessageType);
            Assert.Equal(XmsgError.XEIMA, back.ReturnReason);

            // Once only: a second refusal of the same frame returns nothing more.
            bridge.NotifyRejected(sent.Header.DestinationNode, sent.Header.Flags1, XmsgError.XEIMA);
            Assert.True(kernel.Receive(port, XmsgWaitOptions.None).Status.IsNotTerminated);
        }

        /// <summary>
        /// An ACKed secure message, and any non-secure message, is not returned by a later refusal
        /// at the same Flags 1.
        /// </summary>
        [Fact]
        public void AckedOrNonSecureMessage_IsNotReturned()
        {
            XmsgKernelServer bridge = XmsgKernelServer.Create(102, 0x1111, "*DEMO", 4);
            XmsgKernel kernel = bridge.Kernel;
            XmsgPortNumber port;
            kernel.OpenPort(out port);
            XmsgMagicNumber mine;
            kernel.ConvertPortToMagic(port, out mine);
            FakeTransport transport = new FakeTransport();
            XmsgMagicNumber remote = XmsgMagicNumber.Create(100, 5, 43);
            bridge.RegisterPort(mine.PortWord);
            bridge.Handle(BuildFrame(remote, mine, Array.Empty<byte>()), transport);
            kernel.Receive(port, XmsgWaitOptions.None);

            XmsgFrame secure = SendOne(bridge, kernel, port, remote, transport, XmsgSendFlags.Secure);
            bridge.NotifyAck(secure.Header.DestinationNode, secure.Header.Flags1);
            bridge.NotifyRejected(secure.Header.DestinationNode, secure.Header.Flags1, XmsgError.XEIMA);
            Assert.True(kernel.Receive(port, XmsgWaitOptions.None).Status.IsNotTerminated);

            XmsgFrame plain = SendOne(bridge, kernel, port, remote, transport, XmsgSendFlags.None);
            bridge.NotifyRejected(plain.Header.DestinationNode, plain.Header.Flags1, XmsgError.XEIMA);
            Assert.True(kernel.Receive(port, XmsgWaitOptions.None).Status.IsNotTerminated);
        }

        /// <summary>
        /// A secure message nobody ACKs is sent again 3 times, 19.9 s apart, the same frame each
        /// time, and at 79.7 s comes back to the sender as XMTRE with XERNA, with nothing more on
        /// the wire. MEASURED on lane 2 (nd-lang docs/measurements/xmsg-repeat-resend-2026-12-07.md,
        /// section 3).
        /// </summary>
        [Fact]
        public void UnackedSecureMessage_IsSentAgainThreeTimesThenReturnedWithXerna()
        {
            ManualClock clock = new ManualClock();
            XmsgKernelServer bridge = NewBridgeWithPort(clock, out XmsgKernel kernel, out XmsgPortNumber port, out XmsgMagicNumber remote, out FakeTransport transport);

            XmsgFrame sent = SendOne(bridge, kernel, port, remote, transport, XmsgSendFlags.Secure);
            byte[] firstBytes = sent.ToArray();

            int[] resendAtMs = new int[] { 19900, 39800, 59700 };
            for (int i = 0; i < resendAtMs.Length; i++)
            {
                clock.Set(TimeSpan.FromMilliseconds(resendAtMs[i] - 1));
                Assert.Empty(bridge.DrainPending(transport));

                clock.Set(TimeSpan.FromMilliseconds(resendAtMs[i]));
                IReadOnlyList<XmsgFrame> resent = bridge.DrainPending(transport);
                Assert.Single(resent);
                Assert.Equal(firstBytes, resent[0].ToArray());
                Assert.True(kernel.Receive(port, XmsgWaitOptions.None).Status.IsNotTerminated);
            }

            clock.Set(TimeSpan.FromMilliseconds(79699));
            Assert.Empty(bridge.DrainPending(transport));
            Assert.True(kernel.Receive(port, XmsgWaitOptions.None).Status.IsNotTerminated);

            clock.Set(TimeSpan.FromMilliseconds(79700));
            Assert.Empty(bridge.DrainPending(transport));
            XmsgReceiveResult back = kernel.Receive(port, XmsgWaitOptions.None);
            Assert.Equal(XmsgMessageType.XMTRE, back.MessageType);
            Assert.Equal(XmsgError.XERNA, back.ReturnReason);

            // Given up once: nothing more, ever.
            clock.Set(TimeSpan.FromSeconds(500));
            Assert.Empty(bridge.DrainPending(transport));
            Assert.True(kernel.Receive(port, XmsgWaitOptions.None).Status.IsNotTerminated);
        }

        /// <summary>
        /// An ACKed secure message is not sent again and not returned.
        /// </summary>
        [Fact]
        public void AckedSecureMessage_IsNotSentAgain()
        {
            ManualClock clock = new ManualClock();
            XmsgKernelServer bridge = NewBridgeWithPort(clock, out XmsgKernel kernel, out XmsgPortNumber port, out XmsgMagicNumber remote, out FakeTransport transport);

            XmsgFrame sent = SendOne(bridge, kernel, port, remote, transport, XmsgSendFlags.Secure);
            bridge.NotifyAck(sent.Header.DestinationNode, sent.Header.Flags1);

            clock.Set(TimeSpan.FromSeconds(200));
            Assert.Empty(bridge.DrainPending(transport));
            Assert.True(kernel.Receive(port, XmsgWaitOptions.None).Status.IsNotTerminated);
        }

        /// <summary>
        /// After a give-up, the next message to that node is preceded by our reachability request
        /// (19h, Flags 1 FFFF) and waits for the answer; once the exchange completes it goes out.
        /// MEASURED on lane 2 (the same file, sections 3 and 4).
        /// </summary>
        [Fact]
        public void AfterAGiveUp_TheNextMessageWaitsBehindAReachabilityRequest()
        {
            ManualClock clock = new ManualClock();
            XmsgKernelServer bridge = NewBridgeWithPort(clock, out XmsgKernel kernel, out XmsgPortNumber port, out XmsgMagicNumber remote, out FakeTransport transport);

            SendOne(bridge, kernel, port, remote, transport, XmsgSendFlags.Secure);
            clock.Set(TimeSpan.FromMilliseconds(19900));
            bridge.DrainPending(transport);
            clock.Set(TimeSpan.FromMilliseconds(39800));
            bridge.DrainPending(transport);
            clock.Set(TimeSpan.FromMilliseconds(59700));
            bridge.DrainPending(transport);
            clock.Set(TimeSpan.FromMilliseconds(79700));
            bridge.DrainPending(transport);
            Assert.Equal(XmsgMessageType.XMTRE, kernel.Receive(port, XmsgWaitOptions.None).MessageType);

            XmsgFrame request = SendOne(bridge, kernel, port, remote, transport, XmsgSendFlags.Secure);
            Assert.Equal(SintranPacketSubtype.ReachabilityRequest, request.Header.Subtype);
            Assert.Equal((ushort)0xFFFF, request.Header.Flags1);
            Assert.Equal(remote.SystemNumber, request.Header.DestinationNode);

            // A second message while the answer is out: held, and no second request.
            XmsgMessageIdentifier message;
            kernel.ReserveBuffer(4, XmsgBufferOptions.None, out message);
            kernel.Write(message, Encoding.ASCII.GetBytes("PONG"), 0, false, out int written);
            Assert.False(kernel.Send(remote, port, XmsgSendFlags.Secure).IsError);
            Assert.Empty(bridge.DrainPending(transport));

            bridge.NotifyExchangeEnded(remote.SystemNumber, true);
            IReadOnlyList<XmsgFrame> released = bridge.DrainPending(transport);
            Assert.Equal(2, released.Count);
            Assert.Equal(SintranPacketSubtype.Data, released[0].Header.Subtype);
            Assert.Equal(SintranPacketSubtype.Data, released[1].Header.Subtype);
        }

        /// <summary>
        /// A message sent while the node's OWN start-up reachability request (19h FFFF) waits for its
        /// answer is held, and goes out once the exchange has completed - here by the peer's own 19h
        /// crossing ours. It is not given up and comes back to nobody, and the late 13h to our request
        /// changes nothing. The rule is the one lane 2 showed after a give-up: a datagram that follows
        /// our 19h goes out only after the answer (nd-lang
        /// docs/measurements/xmsg-repeat-resend-2026-12-07.md, section 3).
        /// </summary>
        /// <remarks>
        /// The CI failure of <c>XmsgSyncTests.Pull_BringsTheFileHere</c> (build 51877091544): the
        /// connect letter went out at once, the peer's 19h was answered while it waited for its ACK,
        /// and the letter came back to the program as XMTRE with XERNA although the peer had served
        /// it.
        /// </remarks>
        [Fact]
        public void MessageSentWhileOurStartUpRequestIsOut_IsHeldAndNotReturned()
        {
            ManualClock clock = new ManualClock();
            XmsgKernelServer bridge = NewBridgeWithPort(clock, out XmsgKernel kernel, out XmsgPortNumber port, out XmsgMagicNumber remote, out FakeTransport transport);
            XmsgServerHost host = new XmsgServerHost(102);
            host.Register(bridge);

            // Our start-up 19h has gone out on a new connection (count zeroed when sent).
            host.ExpectReachabilityAnswer(remote.SystemNumber, true);

            XmsgMessageIdentifier message;
            kernel.ReserveBuffer(4, XmsgBufferOptions.None, out message);
            kernel.Write(message, Encoding.ASCII.GetBytes("PING"), 0, false, out int written);
            Assert.False(kernel.Send(remote, port, XmsgSendFlags.Secure).IsError);
            Assert.Empty(bridge.DrainPending(transport));

            // The peer's own 19h, answered by us: the exchange is complete and the letter goes out.
            host.ResetSequence(remote.SystemNumber);
            IReadOnlyList<XmsgFrame> released = bridge.DrainPending(transport);
            Assert.Single(released);
            Assert.Equal(SintranPacketSubtype.Data, released[0].Header.Subtype);
            Assert.True(kernel.Receive(port, XmsgWaitOptions.None).Status.IsNotTerminated);

            // The 13h to our own request comes later: nobody waits for it any more.
            Assert.False(host.OnReachabilityReply(remote.SystemNumber));
            Assert.True(kernel.Receive(port, XmsgWaitOptions.None).Status.IsNotTerminated);
        }

        /// <summary>
        /// Our reachability request that nobody answers is given up 19.9 s after it was sent: every message held
        /// behind it comes back at that moment as XMTRE with XERNA, the one sent 10 s later too, and nothing goes on
        /// the wire for them; the request is not sent again, and the next message starts a new one. MEASURED on lane 2
        /// (2026-12-26, a peer that answers nothing): two letters typed 10 s apart behind lane 2's 19h both came back
        /// "Remote system is not accessible" 19.95 s after the 19h with no frame sent, and a letter 60 s later sent a
        /// new 19h first.
        /// </summary>
        [Fact]
        public void UnansweredRequest_GivesUpItsHeldMessagesAfter19_9s_AndTheNextMessageAsksAgain()
        {
            ManualClock clock = new ManualClock();
            XmsgKernelServer bridge = NewBridgeWithPort(clock, out XmsgKernel kernel, out XmsgPortNumber port, out XmsgMagicNumber remote, out FakeTransport transport);
            XmsgServerHost host = new XmsgServerHost(102);
            host.Register(bridge);
            host.ExpectReachabilityAnswer(remote.SystemNumber, true);

            XmsgMessageIdentifier message;
            kernel.ReserveBuffer(4, XmsgBufferOptions.None, out message);
            kernel.Write(message, Encoding.ASCII.GetBytes("ONE!"), 0, false, out int written);
            Assert.False(kernel.Send(remote, port, XmsgSendFlags.Secure).IsError);
            Assert.Empty(bridge.DrainPending(transport));

            clock.Set(TimeSpan.FromSeconds(10));
            kernel.ReserveBuffer(4, XmsgBufferOptions.None, out message);
            kernel.Write(message, Encoding.ASCII.GetBytes("TWO!"), 0, false, out written);
            Assert.False(kernel.Send(remote, port, XmsgSendFlags.Secure).IsError);
            Assert.Empty(bridge.DrainPending(transport));

            clock.Set(TimeSpan.FromMilliseconds(19899));
            Assert.Empty(bridge.DrainPending(transport));
            Assert.True(kernel.Receive(port, XmsgWaitOptions.None).Status.IsNotTerminated);

            clock.Set(TimeSpan.FromMilliseconds(19900));
            Assert.Empty(bridge.DrainPending(transport));
            for (int i = 0; i < 2; i++)
            {
                XmsgReceiveResult back = kernel.Receive(port, XmsgWaitOptions.None);
                Assert.Equal(XmsgMessageType.XMTRE, back.MessageType);
                Assert.Equal(XmsgError.XERNA, back.ReturnReason);
            }

            Assert.True(kernel.Receive(port, XmsgWaitOptions.None).Status.IsNotTerminated);

            // Not sent again, ever.
            clock.Set(TimeSpan.FromSeconds(300));
            Assert.Empty(bridge.DrainPending(transport));

            // The next message asks again first.
            XmsgFrame request = SendOne(bridge, kernel, port, remote, transport, XmsgSendFlags.Secure);
            Assert.Equal(SintranPacketSubtype.ReachabilityRequest, request.Header.Subtype);
        }

        /// <summary>
        /// A message held behind our start-up reachability request goes out when the peer's 13h
        /// answers it.
        /// </summary>
        [Fact]
        public void MessageSentWhileOurStartUpRequestIsOut_GoesOutOnThe13h()
        {
            ManualClock clock = new ManualClock();
            XmsgKernelServer bridge = NewBridgeWithPort(clock, out XmsgKernel kernel, out XmsgPortNumber port, out XmsgMagicNumber remote, out FakeTransport transport);
            XmsgServerHost host = new XmsgServerHost(102);
            host.Register(bridge);

            host.ExpectReachabilityAnswer(remote.SystemNumber, false);

            XmsgMessageIdentifier message;
            kernel.ReserveBuffer(4, XmsgBufferOptions.None, out message);
            kernel.Write(message, Encoding.ASCII.GetBytes("PING"), 0, false, out int written);
            Assert.False(kernel.Send(remote, port, XmsgSendFlags.Secure).IsError);
            Assert.Empty(bridge.DrainPending(transport));

            Assert.True(host.OnReachabilityReply(remote.SystemNumber));
            IReadOnlyList<XmsgFrame> released = bridge.DrainPending(transport);
            Assert.Single(released);
            Assert.Equal(SintranPacketSubtype.Data, released[0].Header.Subtype);
            Assert.True(kernel.Receive(port, XmsgWaitOptions.None).Status.IsNotTerminated);
        }

        /// <summary>
        /// A completed reachability exchange while a secure message waits for its ACK gives it up at
        /// once (XMTRE, XERNA); it is not sent again. MEASURED on lane 2 (the same file, section 4).
        /// </summary>
        [Fact]
        public void CompletedExchangeDuringTheResends_ReturnsTheMessageAtOnce()
        {
            ManualClock clock = new ManualClock();
            XmsgKernelServer bridge = NewBridgeWithPort(clock, out XmsgKernel kernel, out XmsgPortNumber port, out XmsgMagicNumber remote, out FakeTransport transport);

            SendOne(bridge, kernel, port, remote, transport, XmsgSendFlags.Secure);
            clock.Set(TimeSpan.FromMilliseconds(19900));
            Assert.Single(bridge.DrainPending(transport));

            clock.Set(TimeSpan.FromMilliseconds(28900));
            bridge.NotifyExchangeEnded(remote.SystemNumber, true);
            XmsgReceiveResult back = kernel.Receive(port, XmsgWaitOptions.None);
            Assert.Equal(XmsgMessageType.XMTRE, back.MessageType);
            Assert.Equal(XmsgError.XERNA, back.ReturnReason);

            clock.Set(TimeSpan.FromSeconds(200));
            Assert.Empty(bridge.DrainPending(transport));

            // The exchange counted: the next message goes out with no request in front.
            XmsgFrame next = SendOne(bridge, kernel, port, remote, transport, XmsgSendFlags.Secure);
            Assert.Equal(SintranPacketSubtype.Data, next.Header.Subtype);
        }

        /// <summary>
        /// A NON-secure message nobody ACKs is sent again 3 times, 19.9 s apart, the same frame, as a
        /// secure one is, and is then dropped in silence: nothing comes back to the port. MEASURED on
        /// lane 2 (nd-lang docs/measurements/xmsg-resend-lane2-2026-12-13.md, section 3, run B).
        /// </summary>
        [Fact]
        public void UnackedNonSecureMessage_IsSentAgainThreeTimesThenDroppedInSilence()
        {
            ManualClock clock = new ManualClock();
            XmsgKernelServer bridge = NewBridgeWithPort(clock, out XmsgKernel kernel, out XmsgPortNumber port, out XmsgMagicNumber remote, out FakeTransport transport);

            XmsgFrame sent = SendOne(bridge, kernel, port, remote, transport, XmsgSendFlags.None);
            byte[] firstBytes = sent.ToArray();

            int[] resendAtMs = new int[] { 19900, 39800, 59700 };
            for (int i = 0; i < resendAtMs.Length; i++)
            {
                clock.Set(TimeSpan.FromMilliseconds(resendAtMs[i] - 1));
                Assert.Empty(bridge.DrainPending(transport));

                clock.Set(TimeSpan.FromMilliseconds(resendAtMs[i]));
                IReadOnlyList<XmsgFrame> resent = bridge.DrainPending(transport);
                Assert.Single(resent);
                Assert.Equal(firstBytes, resent[0].ToArray());
            }

            clock.Set(TimeSpan.FromMilliseconds(79700));
            Assert.Empty(bridge.DrainPending(transport));
            Assert.True(kernel.Receive(port, XmsgWaitOptions.None).Status.IsNotTerminated);

            clock.Set(TimeSpan.FromSeconds(500));
            Assert.Empty(bridge.DrainPending(transport));
            Assert.True(kernel.Receive(port, XmsgWaitOptions.None).Status.IsNotTerminated);
        }

        /// <summary>
        /// A connect letter to another system's XROUT that nobody ACKs is sent again 3 times, 19.9 s
        /// apart, the same frame, and at 79.7 s comes back to the sending port unchanged as XMTRE with
        /// XERNA, its sender the address it was sent to: that system's XROUT, port word 0, so the
        /// receive's A is (system shifted left 11) XOR 0. MEASURED on lane 2
        /// (nd-lang docs/measurements/xmsg-resend-lane2-2026-12-13.md, sections 3 run C and 5:
        /// 901:0 gave A 024000B).
        /// </summary>
        [Fact]
        public void UnackedLetterToAnotherSystem_IsResentThenReturnedFromThatSystemsXrout()
        {
            ManualClock clock = new ManualClock();
            XmsgKernelServer bridge = NewBridgeWithPort(clock, out XmsgKernel kernel, out XmsgPortNumber port, out XmsgMagicNumber remote, out FakeTransport transport);
            kernel.ConvertPortToMagic(port, out XmsgMagicNumber mine);

            Assert.False(bridge.SendLetterToSystem(901, "D901", "*FA-SERVER", 0x1B, mine, Encoding.ASCII.GetBytes("HELLO")).IsError);
            IReadOnlyList<XmsgFrame> first = bridge.DrainPending(transport);
            Assert.Single(first);
            byte[] firstBytes = first[0].ToArray();
            byte[] letter = (byte[])first[0].TrailingBytes.Clone();

            int[] resendAtMs = new int[] { 19900, 39800, 59700 };
            for (int i = 0; i < resendAtMs.Length; i++)
            {
                clock.Set(TimeSpan.FromMilliseconds(resendAtMs[i]));
                IReadOnlyList<XmsgFrame> resent = bridge.DrainPending(transport);
                Assert.Single(resent);
                Assert.Equal(firstBytes, resent[0].ToArray());
            }

            clock.Set(TimeSpan.FromMilliseconds(79700));
            Assert.Empty(bridge.DrainPending(transport));
            XmsgReceiveResult back = kernel.Receive(port, XmsgWaitOptions.None);
            Assert.Equal(XmsgMessageType.XMTRE, back.MessageType);
            Assert.Equal(XmsgError.XERNA, back.ReturnReason);
            Assert.Equal((ushort)Convert.ToInt32("024000", 8), back.RemotePort.Value);

            // XMTRE carries the reason in X, not a length; read the letter's own length back.
            byte[] returned = new byte[letter.Length];
            Assert.False(kernel.Read(back.Message, returned, 0, out int read).IsError);
            Assert.Equal(letter.Length, read);
            Assert.Equal(letter, returned);
        }

        private static XmsgKernelServer NewBridgeWithPort(
            ManualClock clock,
            out XmsgKernel kernel,
            out XmsgPortNumber port,
            out XmsgMagicNumber remote,
            out FakeTransport transport)
        {
            XmsgKernelServer bridge = XmsgKernelServer.Create(102, 0x1111, "*DEMO", 4);
            bridge.Clock = clock;
            kernel = bridge.Kernel;
            kernel.OpenPort(out port);
            XmsgMagicNumber mine;
            kernel.ConvertPortToMagic(port, out mine);
            transport = new FakeTransport();
            remote = XmsgMagicNumber.Create(100, 5, 43);
            bridge.RegisterPort(mine.PortWord);
            bridge.Handle(BuildFrame(remote, mine, Array.Empty<byte>()), transport);
            kernel.Receive(port, XmsgWaitOptions.None);
            return bridge;
        }

        /// <summary>
        /// A clock a test moves by hand; it starts at 0.
        /// </summary>
        private sealed class ManualClock : TimeProvider
        {
            private long _ticks;

            public override long TimestampFrequency
            {
                get { return TimeSpan.TicksPerSecond; }
            }

            public override long GetTimestamp()
            {
                return _ticks;
            }

            internal void Set(TimeSpan since)
            {
                _ticks = since.Ticks;
            }
        }

        private static XmsgFrame SendOne(
            XmsgKernelServer bridge,
            XmsgKernel kernel,
            XmsgPortNumber port,
            XmsgMagicNumber remote,
            FakeTransport transport,
            XmsgSendFlags flags)
        {
            XmsgMessageIdentifier message;
            kernel.ReserveBuffer(4, XmsgBufferOptions.None, out message);
            int written;
            kernel.Write(message, Encoding.ASCII.GetBytes("PING"), 0, false, out written);
            Assert.False(kernel.Send(remote, port, flags).IsError);

            IReadOnlyList<XmsgFrame> pending = bridge.DrainPending(transport);
            Assert.Single(pending);
            return pending[0];
        }

        private static XmsgFrame BuildFrame(XmsgMagicNumber from, XmsgMagicNumber to, byte[] payload)
        {
            XmsgFrame frame = new XmsgFrameBuilder()
                .Between(to.SystemNumber, from.SystemNumber)
                .WithDatagramSequence(1)
                .WithProtocol(SintranProtocolId.Tad)
                .WithFlags2(0x0108)
                // Role 00h: a plain message with no send options, as a real SINTRAN sends it (measured
                // 2026-12-06, XmsgOptionConversion). 84h would be XFSEC, and a secure message becomes
                // the port's current message.
                .WithSubHeaderControl(0x10, 0x86, 0x00)
                .WithEndpoints(to.SystemNumber, to.PortWord, from.SystemNumber, from.PortWord)
                .WithControlService(0x01080000)
                .Build();

            // The builder has no trailer method - the payload is assigned on the built frame.
            frame.TrailingBytes = payload;
            return frame;
        }

        private sealed class FakeTransport : IXmsgServerTransport
        {
            private ushort _nextPort = 0x0211;
            private int _nextSession = 1;

            internal ushort LastRemoteNode { get; private set; }

            internal ushort LastClientPort { get; private set; }

            internal ushort LastSourcePort { get; private set; }

            internal byte[] LastPayload { get; private set; } = Array.Empty<byte>();

            /// <summary>
            /// The Flags 1 the last send site said it was answering, or
            /// <see cref="XmsgAnsweredFlags1.None"/> when it said it was originating.
            /// </summary>
            internal int LastAnsweredFlags1 { get; private set; } = XmsgAnsweredFlags1.None;

            public ushort NodeNumber
            {
                get { return 102; }
            }

            public ushort AllocateSessionPort()
            {
                return _nextPort++;
            }

            /// <summary>
            /// Answers that every node is reachable.
            /// </summary>
            /// <param name="remoteNode">
            /// Ignored; these tests are about the kernel server, not about link state.
            /// </param>
            /// <returns>
            /// Always <c>true</c>.
            /// </returns>
            public bool CanReach(ushort remoteNode)
            {
                return true;
            }

            public int AllocateSessionNumber()
            {
                return _nextSession++;
            }

            /// <summary>
            /// Builds a datagram whose message body goes on the wire verbatim at offset 28.
            /// </summary>
            /// <param name="remoteNode">
            /// The node to send to.
            /// </param>
            /// <param name="clientSystem">
            /// The peer's system number.
            /// </param>
            /// <param name="clientPort">
            /// The peer's port.
            /// </param>
            /// <param name="sourcePort">
            /// Our source port.
            /// </param>
            /// <param name="xmcsm">
            /// XMCSM, the word at wire 26-27.
            /// </param>
            /// <param name="frameFlags">
            /// The sub-header frame-flags byte.
            /// </param>
            /// <param name="role">
            /// The sub-header role byte.
            /// </param>
            /// <param name="body">
            /// The message body from wire offset 28.
            /// </param>
            /// <param name="answeredFlags1">
            /// The Flags 1 answered, or XmsgAnsweredFlags1.None.
            /// </param>
            /// <returns>
            /// The assembled datagram.
            /// </returns>
            public XmsgFrame BuildBodyDatagram(
                ushort remoteNode,
                ushort clientSystem,
                ushort clientPort,
                ushort sourcePort,
                ushort xmcsm,
                byte frameFlags,
                byte role,
                byte[] body,
                int answeredFlags1)
            {
                LastRemoteNode = remoteNode;
                LastAnsweredFlags1 = answeredFlags1;
                LastClientPort = clientPort;
                LastSourcePort = sourcePort;
                LastPayload = body;

                XmsgFrame built = new XmsgFrame();
                built.Header.Marker1 = SintranHeader.Marker1Value;
                built.Header.Marker2 = SintranHeader.Marker2Normal;
                built.Header.Subtype = SintranPacketSubtype.Data;
                built.Header.DestinationNode = remoteNode;
                built.Header.SourceNode = NodeNumber;
                built.Header.Flags1 = 1;
                built.Header.Flags2 = xmcsm;

                XmsgSubHeader sub = new XmsgSubHeader();
                sub.FrameFlags = frameFlags;
                sub.Role = role;
                sub.DestinationSystem = clientSystem;
                sub.DestinationPort = clientPort;
                sub.SourceSystem = NodeNumber;
                sub.SourcePort = sourcePort;
                sub.Xmcsm = xmcsm;

                built.SubHeader = sub;
                built.TrailingBytes = body;
                return built;
            }

            /// <summary>
            /// Builds the datagram carrying one message body, declaring its own length.
            /// </summary>
            /// <param name="remoteNode">
            /// The node to send to.
            /// </param>
            /// <param name="clientSystem">
            /// The peer's system number.
            /// </param>
            /// <param name="clientPort">
            /// The peer's port.
            /// </param>
            /// <param name="sourcePort">
            /// Our source port.
            /// </param>
            /// <param name="frameFlags">
            /// The sub-header frame-flags byte.
            /// </param>
            /// <param name="role">
            /// The sub-header role byte.
            /// </param>
            /// <param name="body">
            /// The message body from wire offset 28.
            /// </param>
            /// <param name="answeredFlags1">
            /// The Flags 1 answered, or <see cref="XmsgAnsweredFlags1.None"/>.
            /// </param>
            /// <returns>
            /// The one assembled datagram.
            /// </returns>
            /// <remarks>
            /// This fake never fragments. The kernel server does not send messages anywhere near
            /// the split point, and a fake that reproduced the split would be asserting the frame
            /// layer's behaviour from a test that is not about it.
            /// </remarks>
            public IReadOnlyList<XmsgFrame> BuildFragmentedBodyDatagram(
                ushort remoteNode,
                ushort clientSystem,
                ushort clientPort,
                ushort sourcePort,
                byte frameFlags,
                byte role,
                byte[] body,
                int answeredFlags1)
            {
                List<XmsgFrame> frames = new List<XmsgFrame>(1);
                frames.Add(BuildBodyDatagram(
                    remoteNode, clientSystem, clientPort, sourcePort, (ushort)body.Length,
                    frameFlags, role, body, answeredFlags1));
                return frames;
            }

            public XmsgFrame BuildDatagram(
                ushort remoteNode,
                ushort clientSystem,
                ushort clientPort,
                ushort sourcePort,
                uint controlService,
                byte frameFlags,
                byte role,
                byte[] payload,
                int answeredFlags1)
            {
                LastRemoteNode = remoteNode;
                LastAnsweredFlags1 = answeredFlags1;
                LastClientPort = clientPort;
                LastSourcePort = sourcePort;
                LastPayload = payload;

                XmsgFrame built = new XmsgFrameBuilder()
                    .Between(remoteNode, NodeNumber)
                    .WithDatagramSequence(1)
                    .WithProtocol(SintranProtocolId.Tad)
                    .WithFlags2((ushort)(controlService >> 16))
                    .WithSubHeaderControl(0x10, frameFlags, role)
                    .WithEndpoints(clientSystem, clientPort, NodeNumber, sourcePort)
                    .WithControlService(controlService)
                    .Build();

                built.TrailingBytes = payload;
                return built;
            }
        }
    }
}
