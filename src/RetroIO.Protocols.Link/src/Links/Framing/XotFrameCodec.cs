//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Buffers;

namespace RetroIO.Protocols.Link.Framing
{
    /// <summary>
    /// XOT (X.25 over TCP, RFC 1613) length-prefixed framing codec.
    /// </summary>
    /// <remarks>
    /// XOT carries raw X.25 Layer 3 packets directly over TCP with no LAPB and no checksum, since TCP
    /// provides reliable ordered delivery. Used for Cisco router interoperability (default port TCP 1998).
    ///
    /// Wire format (RFC 1613): a 4-byte header followed by the payload:
    ///  - version: 2 bytes, big-endian, always <c>0x0000</c>.
    ///  - length: 2 bytes, big-endian, the payload byte count.
    ///  - payload: the raw X.25 packet.
    ///
    /// Receive is a streaming parser: bytes are accumulated until a full header plus its declared payload
    /// are present, then the payload is delivered and the buffer is compacted. It handles partial reads
    /// (a frame split across several TCP segments) and several frames arriving in one read. A non-zero
    /// version or an over-length declaration is fatal: <see cref="FrameCodecBase.FramingFailed"/> is
    /// raised and the caller closes the connection. RFC 1613 gives no marker to resynchronize on, so
    /// once a header is wrong every byte after it is at an unknown offset; carrying on would read
    /// whatever came next as a header and hand rubbish up as X.25 packets.
    /// </remarks>
    public sealed class XotFrameCodec : FrameCodecBase
    {
        // RFC 1613 header layout.
        private const int Version = 0x0000;

        /// <summary>
        /// Length of the XOT header in octets: 2 for the version, 2 for the packet length (RFC 1613).
        /// </summary>
        public const int HeaderSize = 4;

        /// <summary>
        /// Maximum payload (X.25 packet) size in bytes: the largest data packet, a header of 4 octets (modulo 128; 3 for
        /// modulo 8) and 4096 data octets (X.25 clause 4.3.2 lists 4096 as the largest user data field length).
        /// RFC 1613 asks for a legal X.25 packet length; before 2026-11-14 this was 4096, which refused a full-size packet.
        /// </summary>
        public const int FrameMaxPayload = 4100;

        /// <summary>
        /// The shortest legal payload: a whole X.25 packet is at least three octets.
        /// </summary>
        /// <remarks>
        /// X.25 5.1 gives every packet a general format identifier with the logical channel group
        /// number, a logical channel number, and a packet type identifier. RFC 1613 says the XOT
        /// length field carries a legal X.25 packet length and that an illegal one closes the
        /// connection, so a length below this is fatal. There is no XOT keep-alive: a zero length is
        /// simply an illegal length. This decoder used to deliver one as an empty frame, and the
        /// links above skipped it as a keep-alive.
        /// </remarks>
        public const int FrameMinPayload = 3;

        // Staging buffer holds at most one full frame; partial data carries across calls.
        private readonly byte[] _rx = new byte[HeaderSize + FrameMaxPayload];
        private int _rxLen;
        private bool _failed;

        /// <summary>
        /// Initializes an XOT codec.
        /// </summary>
        /// <param name="linkId">
        /// Identifier of the owning link.
        /// </param>
        /// <param name="transport">
        /// The transport sink that framed bytes are written to.
        /// </param>
        public XotFrameCodec(string linkId, IFrameTransport transport)
            : base(linkId, transport)
        {
        }

        /// <summary>
        /// Feeds raw bytes received from the transport into the XOT length-prefix parser.
        /// </summary>
        /// <remarks>
        /// Every complete frame in the buffer is raised upward. A non-zero version, an illegal length,
        /// or a full buffer with no complete frame raises <see cref="FrameCodecBase.FramingFailed"/>;
        /// after that all further bytes are ignored until <see cref="Reset"/> is called.
        /// </remarks>
        /// <param name="data">
        /// Bytes as they arrived from the medium; may contain zero, part of one, or several frames.
        /// Only valid for the duration of the call.
        /// </param>
        public override void ProcessBytes(ReadOnlySpan<byte> data)
        {
            int i = 0;
            while (i < data.Length)
            {
                if (_failed)
                {
                    return;   // the connection is going; nothing more can be framed from this stream
                }

                int space = _rx.Length - _rxLen;
                if (space == 0)
                {
                    // A full staging buffer with no complete frame in it means the length we read
                    // was not a length. There is nothing to resynchronize on.
                    Fail($"no complete frame in {_rxLen} buffered bytes");
                    return;
                }

                int take = Math.Min(space, data.Length - i);
                data.Slice(i, take).CopyTo(_rx.AsSpan(_rxLen));
                _rxLen += take;
                i += take;
                DrainFrames();
            }
        }

        /// <summary>
        /// Writes one outgoing X.25 packet to the transport below behind a 4-byte XOT header.
        /// </summary>
        /// <remarks>
        /// The header is a version of zero and the payload length, both big-endian 16-bit values.
        /// </remarks>
        /// <param name="frame">
        /// The X.25 packet to send. Only valid for the duration of the call.
        /// </param>
        /// <exception cref="ArgumentException">
        /// Thrown when the length of <paramref name="frame"/> is shorter than
        /// <see cref="FrameMinPayload"/> or longer than <see cref="FrameMaxPayload"/>.
        /// </exception>
        public override void SendFrame(ReadOnlySpan<byte> frame)
        {
            if (frame.Length > FrameMaxPayload || frame.Length < FrameMinPayload)
            {
                // The same rule on the way out. A conforming peer closes the connection on an
                // illegal length, which is a confusing way to find out about a caller's own bug.
                throw new ArgumentException(
                    $"XOT payload {frame.Length} is not a legal X.25 packet length ({FrameMinPayload}..{FrameMaxPayload}).",
                    nameof(frame));
            }

            int total = HeaderSize + frame.Length;
            byte[] rented = ArrayPool<byte>.Shared.Rent(total);
            try
            {
                WriteHeader(rented.AsSpan(0, HeaderSize), frame.Length);
                frame.CopyTo(rented.AsSpan(HeaderSize));
                Transport.Send(rented.AsSpan(0, total));
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }

        /// <summary>
        /// Writes the 4-octet XOT header for a packet of the given length: version 0, then the length,
        /// both big-endian 16-bit values (RFC 1613 section 4).
        /// </summary>
        /// <remarks>
        /// The one place an XOT header is built. Every XOT sender in RetroIO calls this, so the layout
        /// and the length rule cannot drift apart between copies.
        /// </remarks>
        /// <param name="destination">
        /// Where the header goes; at least <see cref="HeaderSize"/> octets.
        /// </param>
        /// <param name="payloadLength">
        /// The length of the X.25 packet that follows the header.
        /// </param>
        /// <exception cref="ArgumentException">
        /// Thrown when <paramref name="payloadLength"/> is shorter than <see cref="FrameMinPayload"/> or longer
        /// than <see cref="FrameMaxPayload"/>, or <paramref name="destination"/> is shorter than the header.
        /// </exception>
        public static void WriteHeader(Span<byte> destination, int payloadLength)
        {
            if (payloadLength > FrameMaxPayload || payloadLength < FrameMinPayload)
            {
                throw new ArgumentException(
                    $"XOT payload {payloadLength} is not a legal X.25 packet length ({FrameMinPayload}..{FrameMaxPayload}).",
                    nameof(payloadLength));
            }

            if (destination.Length < HeaderSize)
            {
                throw new ArgumentException("The destination is shorter than an XOT header.", nameof(destination));
            }

            destination[0] = 0x00;                          // version high
            destination[1] = 0x00;                          // version low
            destination[2] = (byte)(payloadLength >> 8);    // length high
            destination[3] = (byte)(payloadLength & 0xFF);  // length low
        }

        /// <summary>
        /// Checks a received 4-octet XOT header and gives the packet length it declares.
        /// </summary>
        /// <remarks>
        /// The one place an XOT header is read. A version other than 0, or a length that is not a legal
        /// X.25 packet length, is refused; RFC 1613 says the TCP connection must then be closed, since
        /// nothing after a bad header is at a known offset.
        /// </remarks>
        /// <param name="header">
        /// The first <see cref="HeaderSize"/> octets of the frame.
        /// </param>
        /// <param name="length">
        /// The declared packet length; set even when the header is refused, for the log.
        /// </param>
        /// <returns>
        /// <c>null</c> when the header is good; otherwise what is wrong with it, for the log.
        /// </returns>
        public static string? CheckHeader(ReadOnlySpan<byte> header, out int length)
        {
            int version = (header[0] << 8) | header[1];
            length = (header[2] << 8) | header[3];

            if (version != Version)
            {
                return $"XOT version 0x{version:X4}, expected 0x0000 (RFC 1613)";
            }

            if (length > FrameMaxPayload || length < FrameMinPayload)
            {
                // RFC 1613: "Values must be legal X.25 packet lengths. If the Length field has
                // an illegal value, then the TCP connection MUST be closed."
                return $"XOT length {length} is not a legal X.25 packet length ({FrameMinPayload}..{FrameMaxPayload})";
            }

            return null;
        }

        /// <summary>
        /// Discards any partially received frame and clears the failed state, so parsing starts again.
        /// </summary>
        public override void Reset()
        {
            _rxLen = 0;
            _failed = false;
        }

        /// <summary>
        /// Gives up on the stream: the buffer is dropped, nothing further is parsed, and the caller
        /// is told to close the connection.
        /// </summary>
        /// <param name="reason">
        /// What was wrong, for the log.
        /// </param>
        private void Fail(string reason)
        {
            _rxLen = 0;
            _failed = true;
            RaiseFramingFailed(reason);
        }

        // Parses and delivers every complete frame currently in the staging buffer. Each frame is
        // copied out and removed from the buffer BEFORE it is handed over: a listener may answer at
        // once, and over an in-process wire the reply comes back into this codec inside
        // RaiseFrameReceived. With the frame still in the buffer, that nested call parsed from the
        // start again and handed the same frame over a second time, and the reply's bytes could
        // land over the frame being read (found 2026-11-17, same pattern as the SlipFrameCodec fix;
        // test Xot_AFrameArrivingDuringTheHandOver_...).
        private void DrainFrames()
        {
            while (!_failed && _rxLen >= HeaderSize)
            {
                string? bad = CheckHeader(_rx.AsSpan(0, HeaderSize), out int length);
                if (bad != null)
                {
                    Fail(bad);
                    return;
                }

                int frameSize = HeaderSize + length;
                if (_rxLen < frameSize)
                {
                    // Header present but payload incomplete -- wait for more bytes.
                    break;
                }

                byte[] frameCopy = ArrayPool<byte>.Shared.Rent(length);
                _rx.AsSpan(HeaderSize, length).CopyTo(frameCopy);

                // Compact now, so the buffer holds only what follows this frame.
                int remain = _rxLen - frameSize;
                if (remain > 0)
                {
                    _rx.AsSpan(frameSize, remain).CopyTo(_rx.AsSpan(0));
                }
                _rxLen = remain;

                try
                {
                    RaiseFrameReceived(frameCopy.AsSpan(0, length));
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(frameCopy);
                }
            }
        }
    }
}
