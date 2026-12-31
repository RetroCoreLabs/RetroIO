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
    /// One SDLC frame, named: address, control field, counts, poll/final and the information field.
    /// No state; one frame in, one description out.
    /// </summary>
    /// <remarks>
    /// <para>The input is the frame between the flags WITHOUT the two frame check bytes: what
    /// <c>RetroIO.Protocols.Hdlc.HdlcDecoder.Frame</c> gives, minus its last two bytes. Framing, zero
    /// insertion or byte escaping and the frame check are <c>RetroIO.Protocols.Hdlc</c>'s job; this type never
    /// touches them.</para>
    /// <para>The address does not say whether a frame is a command or a response: in SDLC it is
    /// always the secondary's address (GA27-3093-3 page 23). The caller knows the direction (from
    /// the primary = command), and passes it. The modulus is a property of the link (set by SNRM or
    /// SNRME), and the caller passes that too: a modulo-128 information or supervisory frame has a
    /// two-byte control field (GA27-3093-3 page 24, Figure 13; page 36).</para>
    /// <para>A view: the <see cref="Information"/> span points into the caller's buffer.</para>
    /// </remarks>
    public readonly ref struct SdlcFrame
    {
        private SdlcFrame(
            byte address,
            byte control0,
            byte control1,
            int controlLength,
            bool isCommand,
            SdlcModulus modulus,
            SdlcFormat format,
            SdlcFrameType type,
            bool pollFinal,
            int sendCount,
            int receiveCount,
            ReadOnlySpan<byte> information)
        {
            Address = address;
            Control0 = control0;
            Control1 = control1;
            ControlLength = controlLength;
            IsCommand = isCommand;
            Modulus = modulus;
            Format = format;
            Type = type;
            PollFinal = pollFinal;
            SendCount = sendCount;
            ReceiveCount = receiveCount;
            Information = information;
        }

        /// <summary>
        /// Gets the address field: always a secondary station's address.
        /// </summary>
        public byte Address { get; }

        /// <summary>
        /// Gets the first (or only) control byte.
        /// </summary>
        public byte Control0 { get; }

        /// <summary>
        /// Gets the second control byte of a modulo-128 information or supervisory frame, else 0.
        /// </summary>
        public byte Control1 { get; }

        /// <summary>
        /// Gets the length of the control field: 1, or 2 for modulo-128 information and supervisory frames.
        /// </summary>
        public int ControlLength { get; }

        /// <summary>
        /// Gets a value indicating whether the frame is a command (sent by the primary).
        /// </summary>
        public bool IsCommand { get; }

        /// <summary>
        /// Gets the numbering the frame was decoded with.
        /// </summary>
        public SdlcModulus Modulus { get; }

        /// <summary>
        /// Gets the control field format.
        /// </summary>
        public SdlcFormat Format { get; }

        /// <summary>
        /// Gets the frame type.
        /// </summary>
        public SdlcFrameType Type { get; }

        /// <summary>
        /// Gets a value indicating whether the poll bit (command) or final bit (response) is on.
        /// </summary>
        public bool PollFinal { get; }

        /// <summary>
        /// Gets N(S) of an information frame, else -1.
        /// </summary>
        public int SendCount { get; }

        /// <summary>
        /// Gets N(R) of an information or supervisory frame, else -1.
        /// </summary>
        public int ReceiveCount { get; }

        /// <summary>
        /// Gets the information field: everything after the control field.
        /// </summary>
        public ReadOnlySpan<byte> Information { get; }

        /// <summary>
        /// Gets a value indicating whether the frame type is an SDLC frame of GA27-3093-3 Figure 18.
        /// </summary>
        public bool IsSdlc => SdlcControl.IsSdlc(Type);

        /// <summary>
        /// Gets a value indicating whether an information field is present although the frame
        /// type does not allow one (a reason for FRMR bit x, GA27-3093-3 page 40).
        /// </summary>
        public bool HasProhibitedInformation => Information.Length != 0 && !SdlcControl.AllowsInformation(Type);

        /// <summary>
        /// Gets the control field as one number, the first byte in the low half.
        /// </summary>
        public ushort Control => (ushort)(Control0 | (Control1 << 8));

        /// <summary>
        /// Decodes a frame.
        /// </summary>
        /// <param name="frame">
        /// Address, control and information bytes; no flags, no frame check.
        /// </param>
        /// <param name="isCommand">
        /// True for a frame sent by the primary station.
        /// </param>
        /// <param name="modulus">
        /// The link's numbering.
        /// </param>
        /// <param name="decoded">
        /// The frame.
        /// </param>
        /// <returns>
        /// False when the frame is too short to hold an address and a whole control field.
        /// </returns>
        public static bool TryDecode(ReadOnlySpan<byte> frame, bool isCommand, SdlcModulus modulus, out SdlcFrame decoded)
        {
            decoded = default;
            if (frame.Length < 2) return false;
            byte address = frame[0];
            byte c0 = frame[1];
            bool extended = modulus == SdlcModulus.Modulo128;

            if ((c0 & 0x01) == 0)
            {
                // Information format (Figure 18 part 2): rrrP sss0, or ssss sss0 then rrrr rrrP.
                if (extended)
                {
                    if (frame.Length < 3) return false;
                    byte c1 = frame[2];
                    decoded = new SdlcFrame(address, c0, c1, 2, isCommand, modulus, SdlcFormat.Information, SdlcFrameType.Information,
                        (c1 & 0x01) != 0, c0 >> 1, c1 >> 1, frame.Slice(3));
                    return true;
                }

                decoded = new SdlcFrame(address, c0, 0, 1, isCommand, modulus, SdlcFormat.Information, SdlcFrameType.Information,
                    (c0 & SdlcControl.PollFinal) != 0, (c0 >> 1) & 7, c0 >> 5, frame.Slice(2));
                return true;
            }

            if ((c0 & 0x03) == 0x01)
            {
                // Supervisory format: rrrP cc01, or 0000 cc01 then rrrr rrrP.
                SdlcFrameType type;
                switch ((c0 >> 2) & 3)
                {
                    case 0: type = SdlcFrameType.ReceiveReady; break;
                    case 1: type = SdlcFrameType.ReceiveNotReady; break;
                    case 2: type = SdlcFrameType.Reject; break;
                    default: type = SdlcFrameType.Srej; break;
                }

                if (extended)
                {
                    if (frame.Length < 3) return false;
                    byte c1 = frame[2];

                    // Bits 4-7 of the first byte are 0 in every modulo-128 supervisory frame of
                    // Figure 18; with any of them set the code is not one the manual has.
                    if ((c0 & 0xF0) != 0) type = SdlcFrameType.Unknown;
                    decoded = new SdlcFrame(address, c0, c1, 2, isCommand, modulus, SdlcFormat.Supervisory, type,
                        (c1 & 0x01) != 0, -1, c1 >> 1, frame.Slice(3));
                    return true;
                }

                decoded = new SdlcFrame(address, c0, 0, 1, isCommand, modulus, SdlcFormat.Supervisory, type,
                    (c0 & SdlcControl.PollFinal) != 0, -1, c0 >> 5, frame.Slice(2));
                return true;
            }

            // Unnumbered: a one-byte control field in both moduli (GA27-3093-3 page 36).
            decoded = new SdlcFrame(address, c0, 0, 1, isCommand, modulus, SdlcFormat.Unnumbered,
                SdlcControl.ClassifyUnnumbered(c0, isCommand), (c0 & SdlcControl.PollFinal) != 0, -1, -1, frame.Slice(2));
            return true;
        }

        /// <summary>
        /// Reads the information field of an FRMR frame.
        /// </summary>
        /// <param name="reject">
        /// The decoded field.
        /// </param>
        /// <returns>
        /// False when this is not an FRMR frame or its field is too short.
        /// </returns>
        public bool TryGetFrameReject(out SdlcFrameReject reject)
        {
            if (Type != SdlcFrameType.FrameReject)
            {
                reject = default;
                return false;
            }

            return SdlcFrameReject.TryDecode(Information, Modulus, out reject);
        }

        /// <summary>
        /// The frame in plain words, for a log.
        /// </summary>
        /// <returns>
        /// For example <c>X'C1' command SNRM (set normal response mode), poll</c> or <c>X'C1' response I N(S)=0 N(R)=1, final, 12 bytes of information</c>.
        /// </returns>
        public string Describe()
        {
            StringBuilder text = new StringBuilder(96);
            text.Append(SdlcAddressFilter.Describe(Address));
            text.Append(IsCommand ? " command " : " response ");
            if (Type == SdlcFrameType.Unknown)
            {
                text.Append("unknown control X'").Append(Control0.ToString("X2"));
                if (ControlLength == 2) text.Append(Control1.ToString("X2"));
                text.Append('\'');
            }
            else
            {
                text.Append(SdlcControl.ShortName(Type));
                if (Type != SdlcFrameType.Information) text.Append(" (").Append(SdlcControl.LongName(Type)).Append(')');
            }

            if (SendCount >= 0) text.Append(" N(S)=").Append(SendCount);
            if (ReceiveCount >= 0) text.Append(" N(R)=").Append(ReceiveCount);
            if (PollFinal) text.Append(IsCommand ? ", poll" : ", final");
            if (Modulus == SdlcModulus.Modulo128 && ControlLength == 2) text.Append(", modulo 128");

            if (Type == SdlcFrameType.FrameReject && TryGetFrameReject(out SdlcFrameReject reject))
            {
                text.Append(": ").Append(reject.ToString());
            }
            else if (Information.Length != 0)
            {
                text.Append(", ").Append(Information.Length).Append(Information.Length == 1 ? " byte" : " bytes").Append(" of information");
                if (HasProhibitedInformation) text.Append(" (not allowed in this frame)");
            }

            return text.ToString();
        }

        /// <summary>
        /// Same as <see cref="Describe"/>.
        /// </summary>
        /// <returns>
        /// The frame in plain words.
        /// </returns>
        public override string ToString() => Describe();
    }
}
