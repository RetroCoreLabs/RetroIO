//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;

namespace RetroIO.Protocols.Sdlc
{
    /// <summary>
    /// Builds SDLC frames: address, control field and information, without flags or frame check
    /// (give the result to <c>RetroIO.Protocols.Hdlc.HdlcEncoder</c>, or to a bit-level sender, for those).
    /// </summary>
    /// <remarks>
    /// Control field layouts: GA27-3093-3 page 24 (Figure 13) and pages 37-38 (Figure 18).
    /// Modulo 8, information <c>rrrP sss0</c>, supervisory <c>rrrP cc01</c>. Modulo 128, information
    /// <c>ssss sss0</c> then <c>rrrr rrrP</c>, supervisory <c>0000 cc01</c> then <c>rrrr rrrP</c>.
    /// Unnumbered frames have one control byte in both.
    /// </remarks>
    public static class SdlcFrameWriter
    {
        /// <summary>
        /// The most bytes a frame takes besides its information field: address and two control bytes.
        /// </summary>
        public const int HeaderMaximum = 3;

        /// <summary>
        /// Writes an information frame.
        /// </summary>
        /// <param name="destination">
        /// Room for the header and the information.
        /// </param>
        /// <param name="address">
        /// The secondary station's address.
        /// </param>
        /// <param name="sendCount">
        /// N(S).
        /// </param>
        /// <param name="receiveCount">
        /// N(R).
        /// </param>
        /// <param name="pollFinal">
        /// Poll (command) or final (response).
        /// </param>
        /// <param name="modulus">
        /// The link's numbering.
        /// </param>
        /// <param name="information">
        /// The information field.
        /// </param>
        /// <returns>
        /// The bytes written.
        /// </returns>
        public static int WriteInformation(Span<byte> destination, byte address, int sendCount, int receiveCount, bool pollFinal, SdlcModulus modulus, ReadOnlySpan<byte> information)
        {
            int n = WriteNumberedHeader(destination, address, (byte)0, sendCount, receiveCount, pollFinal, modulus, true);
            information.CopyTo(destination.Slice(n));
            return n + information.Length;
        }

        /// <summary>
        /// Writes a supervisory frame: RR, RNR or REJ (or SREJ, which is HDLC, not SDLC).
        /// </summary>
        /// <param name="destination">
        /// Room for 3 bytes.
        /// </param>
        /// <param name="address">
        /// The secondary station's address.
        /// </param>
        /// <param name="type">
        /// RR, RNR, REJ or SREJ.
        /// </param>
        /// <param name="receiveCount">
        /// N(R).
        /// </param>
        /// <param name="pollFinal">
        /// Poll (command) or final (response).
        /// </param>
        /// <param name="modulus">
        /// The link's numbering.
        /// </param>
        /// <returns>
        /// The bytes written.
        /// </returns>
        /// <exception cref="ArgumentException">
        /// <paramref name="type"/> is not a supervisory frame.
        /// </exception>
        public static int WriteSupervisory(Span<byte> destination, byte address, SdlcFrameType type, int receiveCount, bool pollFinal, SdlcModulus modulus)
        {
            byte code;
            switch (type)
            {
                case SdlcFrameType.ReceiveReady: code = SdlcControl.ReceiveReady; break;
                case SdlcFrameType.ReceiveNotReady: code = SdlcControl.ReceiveNotReady; break;
                case SdlcFrameType.Reject: code = SdlcControl.Reject; break;
                case SdlcFrameType.Srej: code = SdlcControl.Srej; break;
                default: throw new ArgumentException("Not a supervisory frame: " + type + ".", nameof(type));
            }

            return WriteNumberedHeader(destination, address, code, 0, receiveCount, pollFinal, modulus, false);
        }

        /// <summary>
        /// Writes an unnumbered frame.
        /// </summary>
        /// <param name="destination">
        /// Room for 2 bytes and the information.
        /// </param>
        /// <param name="address">
        /// The secondary station's address.
        /// </param>
        /// <param name="type">
        /// An unnumbered frame type.
        /// </param>
        /// <param name="pollFinal">
        /// Poll (command) or final (response).
        /// </param>
        /// <param name="information">
        /// The information field; empty for most types.
        /// </param>
        /// <returns>
        /// The bytes written.
        /// </returns>
        /// <exception cref="ArgumentException">
        /// <paramref name="type"/> is not an unnumbered frame.
        /// </exception>
        public static int WriteUnnumbered(Span<byte> destination, byte address, SdlcFrameType type, bool pollFinal, ReadOnlySpan<byte> information)
        {
            if (!SdlcControl.TryGetUnnumberedCode(type, out byte code))
            {
                throw new ArgumentException("Not an unnumbered frame: " + type + ".", nameof(type));
            }

            destination[0] = address;
            destination[1] = (byte)(code | (pollFinal ? SdlcControl.PollFinal : 0));
            information.CopyTo(destination.Slice(2));
            return 2 + information.Length;
        }

        private static int WriteNumberedHeader(Span<byte> destination, byte address, byte code, int sendCount, int receiveCount, bool pollFinal, SdlcModulus modulus, bool information)
        {
            destination[0] = address;
            if (modulus == SdlcModulus.Modulo128)
            {
                destination[1] = information ? (byte)((sendCount & 0x7F) << 1) : code;
                destination[2] = (byte)(((receiveCount & 0x7F) << 1) | (pollFinal ? 1 : 0));
                return 3;
            }

            int control = ((receiveCount & 7) << 5) | (pollFinal ? SdlcControl.PollFinal : 0);
            control |= information ? (sendCount & 7) << 1 : code;
            destination[1] = (byte)control;
            return 2;
        }
    }
}
