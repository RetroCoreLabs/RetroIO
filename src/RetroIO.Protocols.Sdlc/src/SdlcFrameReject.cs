//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Text;

namespace RetroIO.Protocols.Sdlc
{
    /// <summary>
    /// The information field of an FRMR response (GA27-3093-3 page 41, Figure 19).
    /// </summary>
    /// <remarks>
    /// <para>Modulo 8, three bytes: the rejected control field as received; this station's N(S) and
    /// N(R) laid out like an information-frame control byte (<c>0 sss 0 rrr</c>, first-sent bit on the
    /// left: N(S) in bits 1-3, N(R) in bits 5-7); the status byte.</para>
    /// <para>Modulo 128, five bytes: the rejected control field (two bytes; a one-byte unnumbered
    /// control goes in byte 0 with byte 1 all zeros); N(S) in bits 1-7 of byte 2; N(R) in bits 1-7 of
    /// byte 3; the status byte.</para>
    /// <para>The status byte is drawn <c>wxyz 0000</c> in Figure 19, and that figure is drawn with the
    /// first-sent (low-order) bit on the LEFT: the same drawing puts N(S) before N(R) in byte 1,
    /// which is only right if the left end is bit 0. So w is the low-order bit X'01', x is X'02', y is
    /// X'04' and z is X'08'. This is also where ISO 4335 puts W, X, Y and Z.</para>
    /// </remarks>
    public readonly struct SdlcFrameReject
    {
        /// <summary>
        /// Status bit w: the control field is invalid or the command is not implemented.
        /// </summary>
        public const byte InvalidCommandBit = 0x01;

        /// <summary>
        /// Status bit x: an information field came with a frame that does not allow one.
        /// </summary>
        public const byte ProhibitedInformationBit = 0x02;

        /// <summary>
        /// Status bit y: buffer overrun, the information field is too long.
        /// </summary>
        public const byte BufferOverrunBit = 0x04;

        /// <summary>
        /// Status bit z: the received N(R) is invalid.
        /// </summary>
        public const byte InvalidNrBit = 0x08;

        /// <summary>
        /// Makes a frame reject description.
        /// </summary>
        /// <param name="rejectedControl">
        /// The rejected control field: one byte, or two for a modulo-128 information or supervisory frame (first byte in the low half).
        /// </param>
        /// <param name="sendCount">
        /// The rejecting station's N(S).
        /// </param>
        /// <param name="receiveCount">
        /// The rejecting station's N(R).
        /// </param>
        /// <param name="status">
        /// The status byte (w, x, y, z bits).
        /// </param>
        /// <param name="modulus">
        /// The link's numbering.
        /// </param>
        public SdlcFrameReject(ushort rejectedControl, int sendCount, int receiveCount, byte status, SdlcModulus modulus)
        {
            RejectedControl = rejectedControl;
            SendCount = sendCount;
            ReceiveCount = receiveCount;
            Status = status;
            Modulus = modulus;
        }

        /// <summary>
        /// Gets the rejected control field, the first byte in the low half.
        /// </summary>
        public ushort RejectedControl { get; }

        /// <summary>
        /// Gets the rejecting station's present N(S) count.
        /// </summary>
        public int SendCount { get; }

        /// <summary>
        /// Gets the rejecting station's present N(R) count.
        /// </summary>
        public int ReceiveCount { get; }

        /// <summary>
        /// Gets the status byte.
        /// </summary>
        public byte Status { get; }

        /// <summary>
        /// Gets the numbering the field was decoded or built for.
        /// </summary>
        public SdlcModulus Modulus { get; }

        /// <summary>
        /// Gets a value indicating whether bit w is set: invalid or not implemented command.
        /// </summary>
        public bool InvalidCommand => (Status & InvalidCommandBit) != 0;

        /// <summary>
        /// Gets a value indicating whether bit x is set: an information field that is not allowed.
        /// </summary>
        public bool ProhibitedInformation => (Status & ProhibitedInformationBit) != 0;

        /// <summary>
        /// Gets a value indicating whether bit y is set: information field too long.
        /// </summary>
        public bool BufferOverrun => (Status & BufferOverrunBit) != 0;

        /// <summary>
        /// Gets a value indicating whether bit z is set: invalid N(R).
        /// </summary>
        public bool InvalidNr => (Status & InvalidNrBit) != 0;

        /// <summary>
        /// Gets the length of the field for a modulus: 3 bytes modulo 8, 5 bytes modulo 128.
        /// </summary>
        /// <param name="modulus">
        /// The numbering.
        /// </param>
        /// <returns>
        /// The length in bytes.
        /// </returns>
        public static int LengthFor(SdlcModulus modulus) => modulus == SdlcModulus.Modulo128 ? 5 : 3;

        /// <summary>
        /// Reads an FRMR information field.
        /// </summary>
        /// <param name="information">
        /// The information field of the FRMR frame.
        /// </param>
        /// <param name="modulus">
        /// The link's numbering.
        /// </param>
        /// <param name="reject">
        /// The decoded field.
        /// </param>
        /// <returns>
        /// False when the field is shorter than <see cref="LengthFor"/>.
        /// </returns>
        public static bool TryDecode(ReadOnlySpan<byte> information, SdlcModulus modulus, out SdlcFrameReject reject)
        {
            if (information.Length < LengthFor(modulus))
            {
                reject = default;
                return false;
            }

            if (modulus == SdlcModulus.Modulo128)
            {
                reject = new SdlcFrameReject(
                    (ushort)(information[0] | (information[1] << 8)),
                    information[2] >> 1,
                    information[3] >> 1,
                    information[4],
                    modulus);
                return true;
            }

            reject = new SdlcFrameReject(
                information[0],
                (information[1] >> 1) & 7,
                (information[1] >> 5) & 7,
                information[2],
                modulus);
            return true;
        }

        /// <summary>
        /// Writes the field.
        /// </summary>
        /// <param name="destination">
        /// At least <see cref="LengthFor"/> bytes.
        /// </param>
        /// <returns>
        /// The bytes written.
        /// </returns>
        public int Write(Span<byte> destination)
        {
            if (Modulus == SdlcModulus.Modulo128)
            {
                destination[0] = (byte)RejectedControl;
                destination[1] = (byte)(RejectedControl >> 8);
                destination[2] = (byte)((SendCount & 0x7F) << 1);
                destination[3] = (byte)((ReceiveCount & 0x7F) << 1);
                destination[4] = Status;
                return 5;
            }

            destination[0] = (byte)RejectedControl;
            destination[1] = (byte)(((ReceiveCount & 7) << 5) | ((SendCount & 7) << 1));
            destination[2] = Status;
            return 3;
        }

        /// <summary>
        /// The field in plain words.
        /// </summary>
        /// <returns>
        /// For example "rejected control X'09', its N(S)=2 N(R)=1, reason: invalid or not implemented command".
        /// </returns>
        public override string ToString()
        {
            StringBuilder text = new StringBuilder(96);
            text.Append("rejected control X'");
            if (Modulus == SdlcModulus.Modulo128)
            {
                text.Append(((byte)RejectedControl).ToString("X2"));
                text.Append(((byte)(RejectedControl >> 8)).ToString("X2"));
            }
            else
            {
                text.Append(((byte)RejectedControl).ToString("X2"));
            }

            text.Append("', its N(S)=").Append(SendCount).Append(" N(R)=").Append(ReceiveCount);
            text.Append(", reason: ");
            int reasons = 0;
            if (InvalidCommand) Reason(text, ref reasons, "invalid or not implemented command");
            if (ProhibitedInformation) Reason(text, ref reasons, "information field not allowed");
            if (BufferOverrun) Reason(text, ref reasons, "information field too long");
            if (InvalidNr) Reason(text, ref reasons, "invalid N(R)");
            if (reasons == 0) text.Append("none given");
            if ((Status & 0xF0) != 0) text.Append(" (reserved status bits X'").Append((Status & 0xF0).ToString("X2")).Append("' set)");
            return text.ToString();
        }

        private static void Reason(StringBuilder text, ref int count, string reason)
        {
            if (count != 0) text.Append(", ");
            text.Append(reason);
            count++;
        }
    }
}
