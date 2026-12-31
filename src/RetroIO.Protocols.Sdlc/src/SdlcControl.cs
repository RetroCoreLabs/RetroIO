//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

namespace RetroIO.Protocols.Sdlc
{
    /// <summary>
    /// The control field codes of every SDLC command and response, and the names that go with them.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Source: GA27-3093-3 (IBM SDLC Concepts, June 1986), Figure 18 on pages 37 and 38. The manual
    /// writes each control byte with the first-sent (low-order) bit on the RIGHT, so its
    /// <c>100P 0011</c> for SNRM is the byte value X'83', or X'93' with the poll bit. The 3274 manual
    /// (GA23-0061-2 page 5-58) lists the same codes with the poll bit on: SNRM X'93', DISC X'53',
    /// UA X'73', DM X'1F', FRMR X'97', TEST X'F3', XID X'BF'.
    /// </para>
    /// <para>
    /// The unnumbered codes below are given WITHOUT the poll/final bit (<see cref="PollFinal"/>).
    /// Several codes mean one thing as a command and another as a response: X'07' is SIM or RIM,
    /// X'0F' is DM (or HDLC's SARM as a command), X'43' is DISC or RD.
    /// </para>
    /// </remarks>
    public static class SdlcControl
    {
        /// <summary>
        /// The poll bit in a command, the final bit in a response: bit 4 of a one-byte control field.
        /// </summary>
        public const byte PollFinal = 0x10;

        /// <summary>
        /// UI, Unnumbered Information: <c>000P 0011</c>.
        /// </summary>
        public const byte UnnumberedInformation = 0x03;

        /// <summary>
        /// SIM as a command, RIM as a response: <c>000P 0111</c>.
        /// </summary>
        public const byte SimOrRim = 0x07;

        /// <summary>
        /// DM as a response: <c>000F 1111</c>. As a command this is HDLC's SARM, not an SDLC command.
        /// </summary>
        public const byte DisconnectedMode = 0x0F;

        /// <summary>
        /// UP, Unnumbered Poll: <c>001P 0011</c>.
        /// </summary>
        public const byte UnnumberedPoll = 0x23;

        /// <summary>
        /// SABM (HDLC/LAPB, not SDLC): <c>001P 1111</c>. Named so a log can say what it is.
        /// </summary>
        public const byte Sabm = 0x2F;

        /// <summary>
        /// DISC as a command, RD as a response: <c>010P 0011</c>.
        /// </summary>
        public const byte DiscOrRequestDisconnect = 0x43;

        /// <summary>
        /// UA, Unnumbered Acknowledgment: <c>011F 0011</c>.
        /// </summary>
        public const byte UnnumberedAcknowledgment = 0x63;

        /// <summary>
        /// SABME (HDLC, not in GA27-3093-3): <c>011P 1111</c>.
        /// </summary>
        public const byte Sabme = 0x6F;

        /// <summary>
        /// SNRM, Set Normal Response Mode: <c>100P 0011</c>.
        /// </summary>
        public const byte Snrm = 0x83;

        /// <summary>
        /// FRMR, Frame Reject: <c>100F 0111</c>.
        /// </summary>
        public const byte FrameReject = 0x87;

        /// <summary>
        /// XID, Exchange Station Identification: <c>101P 1111</c>.
        /// </summary>
        public const byte Xid = 0xAF;

        /// <summary>
        /// CFGR, Configure: <c>110P 0111</c>.
        /// </summary>
        public const byte Configure = 0xC7;

        /// <summary>
        /// SNRME, Set Normal Response Mode Extended: <c>110P 1111</c>.
        /// </summary>
        public const byte Snrme = 0xCF;

        /// <summary>
        /// TEST: <c>111P 0011</c>.
        /// </summary>
        public const byte Test = 0xE3;

        /// <summary>
        /// BCN, Beacon: <c>111F 1111</c>.
        /// </summary>
        public const byte Beacon = 0xEF;

        /// <summary>
        /// The supervisory code field of RR, in bits 2-3 of the first control byte.
        /// </summary>
        public const byte ReceiveReady = 0x01;

        /// <summary>
        /// The first control byte of RNR without counts and poll bit.
        /// </summary>
        public const byte ReceiveNotReady = 0x05;

        /// <summary>
        /// The first control byte of REJ without counts and poll bit.
        /// </summary>
        public const byte Reject = 0x09;

        /// <summary>
        /// The first control byte of HDLC's SREJ (not SDLC) without counts and poll bit.
        /// </summary>
        public const byte Srej = 0x0D;

        /// <summary>
        /// Names an unnumbered control field, given the direction it was sent in.
        /// </summary>
        /// <param name="control">
        /// The control byte; the poll/final bit is ignored.
        /// </param>
        /// <param name="isCommand">
        /// True for a frame from the primary station, false for one from a secondary.
        /// </param>
        /// <returns>
        /// The frame type, or <see cref="SdlcFrameType.Unknown"/>.
        /// </returns>
        public static SdlcFrameType ClassifyUnnumbered(byte control, bool isCommand)
        {
            switch ((byte)(control & ~PollFinal))
            {
                case UnnumberedInformation:
                    return SdlcFrameType.UnnumberedInformation;
                case SimOrRim:
                    return isCommand ? SdlcFrameType.Sim : SdlcFrameType.Rim;
                case DisconnectedMode:
                    return isCommand ? SdlcFrameType.Sarm : SdlcFrameType.DisconnectedMode;
                case UnnumberedPoll:
                    return isCommand ? SdlcFrameType.UnnumberedPoll : SdlcFrameType.Unknown;
                case Sabm:
                    return isCommand ? SdlcFrameType.Sabm : SdlcFrameType.Unknown;
                case DiscOrRequestDisconnect:
                    return isCommand ? SdlcFrameType.Disc : SdlcFrameType.RequestDisconnect;
                case UnnumberedAcknowledgment:
                    return isCommand ? SdlcFrameType.Unknown : SdlcFrameType.UnnumberedAcknowledgment;
                case Sabme:
                    return isCommand ? SdlcFrameType.Sabme : SdlcFrameType.Unknown;
                case Snrm:
                    return isCommand ? SdlcFrameType.Snrm : SdlcFrameType.Unknown;
                case FrameReject:
                    return isCommand ? SdlcFrameType.Unknown : SdlcFrameType.FrameReject;
                case Xid:
                    return SdlcFrameType.Xid;
                case Configure:
                    return SdlcFrameType.Configure;
                case Snrme:
                    return isCommand ? SdlcFrameType.Snrme : SdlcFrameType.Unknown;
                case Test:
                    return SdlcFrameType.Test;
                case Beacon:
                    return isCommand ? SdlcFrameType.Unknown : SdlcFrameType.Beacon;
                default:
                    return SdlcFrameType.Unknown;
            }
        }

        /// <summary>
        /// The unnumbered control byte (without poll/final) for a frame type.
        /// </summary>
        /// <param name="type">
        /// An unnumbered frame type.
        /// </param>
        /// <param name="code">
        /// The control byte.
        /// </param>
        /// <returns>
        /// False when <paramref name="type"/> is not an unnumbered frame.
        /// </returns>
        public static bool TryGetUnnumberedCode(SdlcFrameType type, out byte code)
        {
            switch (type)
            {
                case SdlcFrameType.UnnumberedInformation: code = UnnumberedInformation; return true;
                case SdlcFrameType.Sim:
                case SdlcFrameType.Rim: code = SimOrRim; return true;
                case SdlcFrameType.Sarm:
                case SdlcFrameType.DisconnectedMode: code = DisconnectedMode; return true;
                case SdlcFrameType.UnnumberedPoll: code = UnnumberedPoll; return true;
                case SdlcFrameType.Sabm: code = Sabm; return true;
                case SdlcFrameType.Disc:
                case SdlcFrameType.RequestDisconnect: code = DiscOrRequestDisconnect; return true;
                case SdlcFrameType.UnnumberedAcknowledgment: code = UnnumberedAcknowledgment; return true;
                case SdlcFrameType.Sabme: code = Sabme; return true;
                case SdlcFrameType.Snrm: code = Snrm; return true;
                case SdlcFrameType.FrameReject: code = FrameReject; return true;
                case SdlcFrameType.Xid: code = Xid; return true;
                case SdlcFrameType.Configure: code = Configure; return true;
                case SdlcFrameType.Snrme: code = Snrme; return true;
                case SdlcFrameType.Test: code = Test; return true;
                case SdlcFrameType.Beacon: code = Beacon; return true;
                default: code = 0; return false;
            }
        }

        /// <summary>
        /// Whether a frame type is in the SDLC list of GA27-3093-3 Figure 18.
        /// </summary>
        /// <param name="type">
        /// The frame type.
        /// </param>
        /// <returns>
        /// False for the HDLC-only frames and for <see cref="SdlcFrameType.Unknown"/>.
        /// </returns>
        public static bool IsSdlc(SdlcFrameType type)
        {
            return type != SdlcFrameType.Unknown
                && type != SdlcFrameType.Srej
                && type != SdlcFrameType.Sarm
                && type != SdlcFrameType.Sabm
                && type != SdlcFrameType.Sabme;
        }

        /// <summary>
        /// Whether a frame type may carry an information field (GA27-3093-3 Figure 18, the column
        /// "Info. Field Prohibited").
        /// </summary>
        /// <param name="type">
        /// The frame type.
        /// </param>
        /// <returns>
        /// True for I, UI, FRMR, XID, CFGR and TEST.
        /// </returns>
        public static bool AllowsInformation(SdlcFrameType type)
        {
            return type == SdlcFrameType.Information
                || type == SdlcFrameType.UnnumberedInformation
                || type == SdlcFrameType.FrameReject
                || type == SdlcFrameType.Xid
                || type == SdlcFrameType.Configure
                || type == SdlcFrameType.Test;
        }

        /// <summary>
        /// The short name of a frame type, as the manuals write it (SNRM, RR, I, ...).
        /// </summary>
        /// <param name="type">
        /// The frame type.
        /// </param>
        /// <returns>
        /// The acronym.
        /// </returns>
        public static string ShortName(SdlcFrameType type)
        {
            switch (type)
            {
                case SdlcFrameType.Information: return "I";
                case SdlcFrameType.ReceiveReady: return "RR";
                case SdlcFrameType.ReceiveNotReady: return "RNR";
                case SdlcFrameType.Reject: return "REJ";
                case SdlcFrameType.Srej: return "SREJ";
                case SdlcFrameType.UnnumberedInformation: return "UI";
                case SdlcFrameType.Snrm: return "SNRM";
                case SdlcFrameType.Snrme: return "SNRME";
                case SdlcFrameType.Sarm: return "SARM";
                case SdlcFrameType.Sabm: return "SABM";
                case SdlcFrameType.Sabme: return "SABME";
                case SdlcFrameType.Disc: return "DISC";
                case SdlcFrameType.RequestDisconnect: return "RD";
                case SdlcFrameType.UnnumberedAcknowledgment: return "UA";
                case SdlcFrameType.DisconnectedMode: return "DM";
                case SdlcFrameType.FrameReject: return "FRMR";
                case SdlcFrameType.Xid: return "XID";
                case SdlcFrameType.Test: return "TEST";
                case SdlcFrameType.Sim: return "SIM";
                case SdlcFrameType.Rim: return "RIM";
                case SdlcFrameType.Configure: return "CFGR";
                case SdlcFrameType.Beacon: return "BCN";
                case SdlcFrameType.UnnumberedPoll: return "UP";
                default: return "unknown";
            }
        }

        /// <summary>
        /// The frame type in plain words.
        /// </summary>
        /// <param name="type">
        /// The frame type.
        /// </param>
        /// <returns>
        /// What the frame is, as a short phrase.
        /// </returns>
        public static string LongName(SdlcFrameType type)
        {
            switch (type)
            {
                case SdlcFrameType.Information: return "information";
                case SdlcFrameType.ReceiveReady: return "receive ready";
                case SdlcFrameType.ReceiveNotReady: return "receive not ready";
                case SdlcFrameType.Reject: return "reject, send again from N(R)";
                case SdlcFrameType.Srej: return "selective reject (HDLC, not SDLC)";
                case SdlcFrameType.UnnumberedInformation: return "unnumbered information";
                case SdlcFrameType.Snrm: return "set normal response mode";
                case SdlcFrameType.Snrme: return "set normal response mode extended, modulo 128";
                case SdlcFrameType.Sarm: return "set asynchronous response mode (HDLC, not SDLC)";
                case SdlcFrameType.Sabm: return "set asynchronous balanced mode (HDLC, not SDLC)";
                case SdlcFrameType.Sabme: return "set asynchronous balanced mode extended (HDLC, not SDLC)";
                case SdlcFrameType.Disc: return "disconnect";
                case SdlcFrameType.RequestDisconnect: return "request disconnect";
                case SdlcFrameType.UnnumberedAcknowledgment: return "unnumbered acknowledgment";
                case SdlcFrameType.DisconnectedMode: return "disconnected mode";
                case SdlcFrameType.FrameReject: return "frame reject";
                case SdlcFrameType.Xid: return "exchange station identification";
                case SdlcFrameType.Test: return "test";
                case SdlcFrameType.Sim: return "set initialization mode";
                case SdlcFrameType.Rim: return "request initialization mode";
                case SdlcFrameType.Configure: return "configure";
                case SdlcFrameType.Beacon: return "beacon, input lost";
                case SdlcFrameType.UnnumberedPoll: return "unnumbered poll";
                default: return "not an SDLC frame";
            }
        }
    }
}
