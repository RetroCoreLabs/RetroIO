//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Buffers;

using RetroIO.Protocols.Hdlc;

namespace RetroIO.Protocols.Link.Framing
{
    /// <summary>
    /// HDLC/PPP (RFC 1662) byte-stuffed framing codec.
    /// </summary>
    /// <remarks>
    /// RFC 1662 "PPP in HDLC-like Framing" — the standard way to carry HDLC/LAPB frames over
    /// byte-oriented links (async serial, TCP). This is NOT full PPP: there is no LCP/NCP negotiation,
    /// no authentication and no PPP Protocol field — only the framing. Like <see cref="SlipFrameCodec"/>,
    /// it performs delimiting and escaping ONLY and carries no checksum; LAPB supplies the FCS.
    ///
    /// Wire format (RFC 1662):
    ///  - Frames are delimited by FLAG (<c>0x7E</c>). A leading FLAG is emitted to flush line noise.
    ///  - FLAG and ESC (<c>0x7D</c>) inside the payload are escaped as ESC then (byte XOR <c>0x20</c>).
    ///  - On transmit, control octets below <c>0x20</c> are also escaped (RFC 1662 async transparency /
    ///    ACCM). This is a superset of minimal FLAG/ESC escaping; it remains interoperable because the
    ///    receiver decodes every escaped byte by XOR <c>0x20</c> regardless.
    ///
    /// Receive mirrors <see cref="SlipFrameCodec"/>: a FLAG always delimits; an empty frame between flags
    /// is skipped; buffer overflow discards and resynchronizes. Behavior follows RFC 1662.
    /// <para>
    /// Since 2026-09-06 this is a thin adapter over the shared engine in
    /// <see cref="RetroIO.Protocols.Hdlc"/> rather than its own hand-rolled loop - one of five separate
    /// HDLC framers that were merged. The wire format is unchanged and
    /// <c>FramingCodecTests</c> asserts the exact on-the-wire bytes either way. What the shared
    /// engine adds here is per-condition counters and an overlong frame that is discarded up to its
    /// closing flag rather than silently restarting mid-stream.
    /// </para>
    /// </remarks>
    public sealed class HdlcFrameCodec : FrameCodecBase, IDisposable
    {
        /// <summary>
        /// Maximum de-framed payload size in bytes (no FCS here): LAPB address 1 + control 2 (modulo 128) + the largest
        /// X.25 packet 4100 (header 4 + 4096 data octets) = 4103.
        /// </summary>
        public const int FrameMaxPayload = 4103;

        /// <summary>
        /// The framing policy this codec drives the shared engine with: RFC 1662 transmit escaping,
        /// and no FCS, because <c>CodecLinkBridge</c> owns the checksum at the layer above.
        /// </summary>
        private static readonly HdlcFramerOptions Policy = HdlcFramerOptions.FramingOnly with
        {
            MaxFrameLength = FrameMaxPayload,
        };

        private readonly HdlcDecoder _decoder = new HdlcDecoder(Policy);

        /// <summary>
        /// Initializes an HDLC/PPP codec.
        /// </summary>
        /// <param name="linkId">
        /// Identifier of the owning link.
        /// </param>
        /// <param name="transport">
        /// The transport sink that framed bytes are written to.
        /// </param>
        public HdlcFrameCodec(string linkId, IFrameTransport transport)
            : base(linkId, transport)
        {
        }

        /// <summary>
        /// Feeds raw bytes received from the transport into the shared HDLC decoder.
        /// </summary>
        /// <remarks>
        /// Each complete frame is raised upward through <see cref="FrameCodecBase.FrameReceived"/>.
        /// Runt, overlong and aborted frames are dropped here; the decoder counts each kind.
        /// </remarks>
        /// <param name="data">
        /// Bytes as they arrived from the medium; may contain zero, part of one, or several frames.
        /// Only valid for the duration of the call.
        /// </param>
        public override void ProcessBytes(ReadOnlySpan<byte> data)
        {
            int offset = 0;
            while (offset < data.Length)
            {
                HdlcDecodeStatus status = _decoder.Decode(data.Slice(offset), out int consumed);
                offset += consumed;

                if (status == HdlcDecodeStatus.NeedMoreData)
                {
                    break;
                }

                if (status == HdlcDecodeStatus.FrameComplete)
                {
                    // Hand over a COPY, not the decoder's own buffer. The decoder has already reset
                    // its state for the next frame, but Frame is a view into its assembly buffer. A
                    // listener may answer at once, and over an in-process wire the reply comes back
                    // into this codec inside RaiseFrameReceived and is assembled into that same buffer,
                    // over the frame the listener is still reading (found 2026-11-17, same pattern as
                    // the SlipFrameCodec fix; test Hdlc_AFrameArrivingDuringTheHandOver_...).
                    ReadOnlySpan<byte> decoded = _decoder.Frame;
                    int frameLength = decoded.Length;
                    byte[] frameCopy = ArrayPool<byte>.Shared.Rent(frameLength);
                    decoded.CopyTo(frameCopy);
                    try
                    {
                        RaiseFrameReceived(frameCopy.AsSpan(0, frameLength));
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(frameCopy);
                    }
                }

                // Runt, Overlong and Aborted are discarded here, as they were before. The decoder
                // has already counted each of them separately, which the hand-rolled loop this
                // replaces could not do - it lumped an oversized frame in with everything else.
            }
        }

        /// <summary>
        /// Encodes one outgoing frame with the shared HDLC encoder and writes it to the transport below.
        /// </summary>
        /// <remarks>
        /// The encoder uses this codec's framing-only policy: RFC 1662 escaping and no FCS.
        /// </remarks>
        /// <param name="frame">
        /// The raw payload to frame (opaque to the codec). Only valid for the duration of the call.
        /// </param>
        public override void SendFrame(ReadOnlySpan<byte> frame)
        {
            int max = HdlcEncoder.GetMaxEncodedLength(frame.Length);
            byte[] rented = ArrayPool<byte>.Shared.Rent(max);
            try
            {
                int written = HdlcEncoder.Encode(frame, rented, Policy);
                Transport.Send(rented.AsSpan(0, written));
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }

        /// <summary>
        /// Discards any partially received frame by resetting the HDLC decoder.
        /// </summary>
        public override void Reset()
        {
            _decoder.Reset();
        }

        /// <summary>
        /// Returns the decoder's pooled assembly buffer.
        /// </summary>
        public void Dispose()
        {
            _decoder.Dispose();
        }
    }
}
