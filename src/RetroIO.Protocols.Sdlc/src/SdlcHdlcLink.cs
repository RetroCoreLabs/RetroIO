//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using RetroIO.Protocols.Hdlc;

namespace RetroIO.Protocols.Sdlc
{
    /// <summary>
    /// Carries SDLC frames over a byte stream (TCP, a pipe, a capture) as byte-stuffed HDLC frames,
    /// using <c>RetroIO.Protocols.Hdlc</c> unchanged: <see cref="HdlcEncoder"/> on the way out, one
    /// <see cref="HdlcDecoder"/> on the way in.
    /// </summary>
    /// <remarks>
    /// <para>On a real SDLC line the same frame is sent bit by bit with zero insertion and an ISO 3309
    /// frame check (GA27-3093-3 pages 31-32); in the byte stream the zero insertion is replaced by
    /// escaping X'7E' and X'7D'. The frame check is the same 16-bit check either way, so
    /// <see cref="HdlcFcs"/> checks it as it is.</para>
    /// <para>The framing policy is the caller's: it must match the other end (for example the
    /// RetroCore 3705 line with <c>station=hdlc</c>). Frames the decoder drops (bad check, runt,
    /// overlong, abort) never reach <see cref="FrameReceived"/>; they are counted in
    /// <see cref="Statistics"/>.</para>
    /// <para>Not thread-safe; one caller at a time. Dispose it: the decoder rents a buffer.</para>
    /// </remarks>
    public sealed class SdlcHdlcLink : IDisposable
    {
        private readonly HdlcFramerOptions _options;
        private readonly HdlcDecoder _decoder;
        private byte[] _encoded;

        /// <summary>
        /// Makes a link.
        /// </summary>
        /// <param name="options">
        /// The framing policy of the byte stream.
        /// </param>
        public SdlcHdlcLink(HdlcFramerOptions options)
        {
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _decoder = new HdlcDecoder(options);
            _encoded = new byte[HdlcEncoder.GetMaxEncodedLength(300)];
        }

        /// <summary>
        /// Raised for each whole frame received: address, control and information, the frame check removed.
        /// </summary>
        public event SdlcFrameReady? FrameReceived;

        /// <summary>
        /// Raised with the bytes to write to the stream for each frame sent.
        /// </summary>
        public event SdlcBytesReady? BytesReady;

        /// <summary>
        /// Gets the decoder's counters.
        /// </summary>
        public HdlcStatistics Statistics => _decoder.Statistics;

        /// <summary>
        /// Takes bytes from the stream; any number, split anywhere.
        /// </summary>
        /// <param name="bytes">
        /// The bytes received.
        /// </param>
        public void ReceiveBytes(ReadOnlySpan<byte> bytes)
        {
            int offset = 0;
            while (offset < bytes.Length)
            {
                HdlcDecodeStatus status = _decoder.Decode(bytes.Slice(offset), out int consumed);
                offset += consumed;
                if (status == HdlcDecodeStatus.NeedMoreData) break;
                if (status != HdlcDecodeStatus.FrameComplete) continue;
                ReadOnlySpan<byte> frame = _decoder.Frame;
                if (_options.UseFcs) frame = frame.Slice(0, frame.Length - 2);
                FrameReceived?.Invoke(frame);
            }
        }

        /// <summary>
        /// Sends one frame: frames it and raises <see cref="BytesReady"/>. Fits a station's
        /// <c>FrameReady</c> event directly.
        /// </summary>
        /// <param name="frame">
        /// Address, control and information; no frame check.
        /// </param>
        public void SendFrame(ReadOnlySpan<byte> frame)
        {
            int needed = HdlcEncoder.GetMaxEncodedLength(frame.Length);
            if (_encoded.Length < needed) _encoded = new byte[needed];
            int length = HdlcEncoder.Encode(frame, _encoded, _options);
            BytesReady?.Invoke(new ReadOnlySpan<byte>(_encoded, 0, length));
        }

        /// <summary>
        /// Gives back the decoder's buffer.
        /// </summary>
        public void Dispose() => _decoder.Dispose();
    }
}
