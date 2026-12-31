//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Collections.Generic;

using Xunit;

namespace RetroIO.Protocols.Xmsg.Ethernet.Tests
{
    /// <summary>
    /// Both sides ask for a connection at the same moment, so two connections are open.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The order and D100's ids are from a capture of 2026-12-09: RetroCommander (19999) asked, D100
    /// asked for its own as 0694 and confirmed ours as 0693 in the same millisecond. Our side sent
    /// everything on 0694; D100 acknowledged it and never answered.
    /// </para>
    /// <para>
    /// Why, MEASURED 2026-12-25 on a freshly started D100 copy: a reachability request sent on the
    /// connection D100 had asked for (0292) was acknowledged, and its answer was held back while D100
    /// went on repeating its confirm of ours (0291). The first data frame on 0291, four seconds
    /// later, released both answers, on 0291.
    /// </para>
    /// <para>
    /// The Ethernet card's program ENCOS-SER keeps both connections: it takes the request on a free
    /// connection (<c>0x9F96</c>) and opens our own when its confirm comes (<c>0x9A56</c>).
    /// </para>
    /// </remarks>
    public sealed class NdLinkCrossedRequestsTests
    {
        private const ushort LocalSystem = 19999;
        private const ushort PeerSystem = 100;
        private const ushort OldLinkId = 0x0001;

        /// <summary>
        /// D100's id of the connection it asked for.
        /// </summary>
        private const ushort AskedByPeer = 0x0694;

        /// <summary>
        /// D100's id of the connection we asked for.
        /// </summary>
        private const ushort ConfirmedByPeer = 0x0693;

        private static readonly byte[] Datagram = { 0x21, 0x13, 0x00, 0x19 };

        private readonly List<NdLinkHeader> _sent = new List<NdLinkHeader>();
        private readonly NdLinkLayer _layer;
        private int _opened;
        private int _delivered;

        public NdLinkCrossedRequestsTests()
        {
            _layer = new NdLinkLayer(LocalSystem, OldLinkId, Record);
            _layer.OnConnectionOpened += delegate { _opened++; };
            _layer.PayloadReceived += delegate { _delivered++; };
        }

        private NdLinkHeader Last
        {
            get { return _sent[_sent.Count - 1]; }
        }

        private void Record(byte[] data, int length)
        {
            Assert.True(Ieee8023Frame.TryParse(
                new System.ReadOnlySpan<byte>(data, 0, length),
                out NdMacAddress _, out NdMacAddress _, out int offset, out int payloadLength));
            Assert.True(NdLinkHeader.TryParse(
                new System.ReadOnlySpan<byte>(data, offset, payloadLength), out NdLinkHeader header));
            _sent.Add(header);
        }

        /// <summary>
        /// Hands the layer a frame from D100: the destination's id first, D100's own second.
        /// </summary>
        private void FromPeer(byte kind, byte sequence, ushort to, ushort from, ushort trailing, byte[]? datagram = null)
        {
            byte[] payload = new byte[NdLinkHeader.Length + (datagram == null ? 0 : datagram.Length)];
            new NdLinkHeader(kind, sequence, to, from, trailing).Write(payload);
            datagram?.CopyTo(payload, NdLinkHeader.Length);
            byte[] buffer = new byte[Ieee8023Frame.PayloadOffset + payload.Length + Ieee8023Frame.MinimumFrameLength];
            int written = Ieee8023Frame.Build(
                NdMacAddress.FromSystemNumber(LocalSystem), NdMacAddress.FromSystemNumber(PeerSystem), payload, buffer);
            _layer.HandleFrame(buffer, written);
        }

        /// <summary>
        /// Our request, D100's own request, D100's confirm of ours.
        /// </summary>
        /// <param name="requested">
        /// Our id of the connection we asked for.
        /// </param>
        /// <param name="taken">
        /// Our id of the connection D100 asked for.
        /// </param>
        private void Cross(out ushort requested, out ushort taken)
        {
            _layer.Reopen(NdMacAddress.FromSystemNumber(PeerSystem));
            Assert.Equal(0x0F, Last.Kind);
            requested = Last.ReceiverLinkId;

            FromPeer(0x0F, 0x00, 0x0000, AskedByPeer, PeerSystem);
            Assert.Equal(0x1F, Last.Kind);
            Assert.Equal(AskedByPeer, Last.SenderLinkId);
            taken = Last.ReceiverLinkId;

            FromPeer(0x1F, 0x00, requested, ConfirmedByPeer, PeerSystem);
        }

        /// <summary>
        /// Two connections need two ids of ours, or D100 cannot tell them apart.
        /// </summary>
        [Fact]
        public void ThePeersRequest_IsConfirmedWithAnIdOfItsOwn()
        {
            Cross(out ushort requested, out ushort taken);

            Assert.NotEqual(requested, taken);
            Assert.NotEqual(0, taken);
        }

        /// <summary>
        /// Data goes out on the connection D100 confirmed, from sequence 0, and the layer above is
        /// told so it can send its XMSG INIT there. A repeat of the confirm changes nothing.
        /// </summary>
        [Fact]
        public void DataGoesOutOnTheConnectionThePeerConfirmed()
        {
            Cross(out ushort requested, out ushort _);
            Assert.Equal(2, _opened);

            Assert.Equal(NdSendOutcome.Transmitted, _layer.SendDatagram(Datagram));
            Assert.Equal(0x20, Last.Kind);
            Assert.Equal(0x00, Last.Sequence);
            Assert.Equal(ConfirmedByPeer, Last.SenderLinkId);
            Assert.Equal(requested, Last.ReceiverLinkId);

            int sent = _sent.Count;
            FromPeer(0x1F, 0x00, requested, ConfirmedByPeer, PeerSystem);
            Assert.Equal(2, _opened);
            Assert.Equal(sent, _sent.Count);
        }

        /// <summary>
        /// D100 sent its first data on the connection it had asked for. It is delivered and
        /// acknowledged there, and our own sending stays where it was.
        /// </summary>
        [Fact]
        public void DataOnTheOtherConnection_IsDeliveredAndAcknowledgedThere()
        {
            Cross(out ushort requested, out ushort taken);

            FromPeer(0x20, 0x00, taken, AskedByPeer, (ushort)Datagram.Length, Datagram);
            Assert.Equal(1, _delivered);
            Assert.Equal(0x3F, Last.Kind);
            Assert.Equal(0x01, Last.Sequence);
            Assert.Equal(AskedByPeer, Last.SenderLinkId);
            Assert.Equal(taken, Last.ReceiverLinkId);

            FromPeer(0x20, 0x00, requested, ConfirmedByPeer, (ushort)Datagram.Length, Datagram);
            Assert.Equal(2, _delivered);
            Assert.Equal(ConfirmedByPeer, Last.SenderLinkId);
            Assert.Equal(requested, Last.ReceiverLinkId);
            Assert.Equal(0, _layer.DuplicateDataFramesReceived);

            _layer.SendDatagram(Datagram);
            Assert.Equal(ConfirmedByPeer, Last.SenderLinkId);
        }

        /// <summary>
        /// D100 closes the other connection: it is confirmed, and the one we send on goes on.
        /// </summary>
        [Fact]
        public void ClosingTheOtherConnection_LeavesOursOpen()
        {
            Cross(out ushort requested, out ushort taken);
            int disconnects = 0;
            _layer.OnDisconnectRequested += delegate { disconnects++; };

            FromPeer(0x60, 0x00, taken, AskedByPeer, 0x0001);
            Assert.Equal(0x7F, Last.Kind);
            Assert.Equal(AskedByPeer, Last.SenderLinkId);
            Assert.Equal(taken, Last.ReceiverLinkId);
            Assert.Equal(0, disconnects);

            _layer.SendDatagram(Datagram);
            Assert.Equal(ConfirmedByPeer, Last.SenderLinkId);
            Assert.Equal(requested, Last.ReceiverLinkId);
        }

        /// <summary>
        /// Ending closes both. A connection left open stays in D100, and D100 was measured
        /// (2026-12-25) answering the next program on it.
        /// </summary>
        [Fact]
        public void CloseConnections_ClosesBoth_AndOnlyOnce()
        {
            Cross(out ushort requested, out ushort taken);
            int before = _sent.Count;

            _layer.CloseConnections();
            Assert.Equal(before + 2, _sent.Count);
            Assert.Equal(0x60, _sent[before].Kind);
            Assert.Equal(AskedByPeer, _sent[before].SenderLinkId);
            Assert.Equal(taken, _sent[before].ReceiverLinkId);
            Assert.Equal(0x60, _sent[before + 1].Kind);
            Assert.Equal(ConfirmedByPeer, _sent[before + 1].SenderLinkId);
            Assert.Equal(requested, _sent[before + 1].ReceiverLinkId);

            _layer.CloseConnections();
            Assert.Equal(before + 2, _sent.Count);
        }
    }
}
