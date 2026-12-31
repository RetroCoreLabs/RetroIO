//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Text;

namespace RetroIO.Protocols.Sna
{
    /// <summary>
    /// The protocol half of one LU's BIND FM usage: byte 4 (primary) or byte 5 (secondary).
    /// </summary>
    public readonly struct SnaBindLuProtocols
    {
        /// <summary>
        /// Makes the field from its byte.
        /// </summary>
        /// <param name="value">
        /// BIND byte 4 or 5.
        /// </param>
        public SnaBindLuProtocols(byte value)
        {
            Value = value;
        }

        /// <summary>
        /// Gets the byte.
        /// </summary>
        public byte Value { get; }

        /// <summary>
        /// Gets bit 0: multiple-RU chains allowed (0 = only single-RU chains).
        /// </summary>
        public bool MultipleRuChains => (Value & 0x80) != 0;

        /// <summary>
        /// Gets bit 1: delayed request mode (0 = immediate request mode).
        /// </summary>
        public bool DelayedRequestMode => (Value & 0x40) != 0;

        /// <summary>
        /// Gets bits 2-3: the chain response protocol, 0 no response, 1 exception, 2 definite, 3 definite or exception.
        /// </summary>
        public int ChainResponse => (Value >> 4) & 3;

        /// <summary>
        /// Gets bit 4: 2-phase commit for sync point supported.
        /// </summary>
        public bool TwoPhaseCommit => (Value & 0x08) != 0;

        /// <summary>
        /// Gets bit 6: compression may be used on requests from this LU.
        /// </summary>
        public bool Compression => (Value & 0x02) != 0;

        /// <summary>
        /// Gets bit 7: this LU may send end bracket.
        /// </summary>
        public bool MaySendEndBracket => (Value & 0x01) != 0;

        /// <summary>
        /// Names a chain response protocol.
        /// </summary>
        /// <param name="value">
        /// Bits 2-3.
        /// </param>
        /// <returns>
        /// The plain-words name.
        /// </returns>
        public static string ChainResponseName(int value) => value switch
        {
            0 => "no response",
            1 => "exception response",
            2 => "definite response",
            _ => "definite or exception response",
        };

        /// <summary>
        /// The field in plain words.
        /// </summary>
        /// <returns>
        /// For example "multiple-RU chains, immediate request mode, chains ask for exception response, may send EB".
        /// </returns>
        public override string ToString()
        {
            StringBuilder text = new StringBuilder(96);
            text.Append(MultipleRuChains ? "multiple-RU chains" : "single-RU chains only");
            text.Append(DelayedRequestMode ? ", delayed request mode" : ", immediate request mode");
            text.Append(", chains ask for ").Append(ChainResponseName(ChainResponse));
            if (TwoPhaseCommit) text.Append(", 2-phase commit");
            if (Compression) text.Append(", compression");
            text.Append(MaySendEndBracket ? ", may send EB" : ", will not send EB");
            return text.ToString();
        }
    }

    /// <summary>
    /// A BIND SESSION request RU, decoded field by field (GA27-3136-5 pages 4-19 to 4-28).
    /// </summary>
    /// <remarks>
    /// <para>Byte numbers are those of the manual, where byte 0 is the X'31' request code: byte 1 format
    /// and type, byte 2 FM profile, byte 3 TS profile, bytes 4-7 FM usage (primary, secondary and
    /// common protocols), bytes 8-13 TS usage (pacing windows and maximum RU sizes), byte 14 PS
    /// profile (LU type), bytes 15-25 PS usage, byte 26 onward cryptography options, then the primary
    /// LU name, user data, user request correlation and secondary LU name, each led by a length byte.</para>
    /// <para>The fields after byte 25 are optional: a BIND may end anywhere after byte 25, and a
    /// missing length byte means the field is absent.</para>
    /// <para>For LU type 2 the PS usage bytes 20-24 give the screen sizes (GA23-0061-2 Figure 1-11):
    /// byte 20/21 default rows and columns, byte 22/23 alternate rows and columns, byte 24 the
    /// session screen size.</para>
    /// </remarks>
    public readonly ref struct SnaBind
    {
        /// <summary>
        /// The BIND request code.
        /// </summary>
        public const byte RequestCode = 0x31;

        /// <summary>
        /// The shortest BIND: the request code through byte 25.
        /// </summary>
        public const int MinimumLength = 26;

        private SnaBind(ReadOnlySpan<byte> bytes)
        {
            Bytes = bytes;
        }

        /// <summary>
        /// Gets the whole RU.
        /// </summary>
        public ReadOnlySpan<byte> Bytes { get; }

        /// <summary>
        /// Gets byte 1 bits 0-3, the format (only 0 is defined).
        /// </summary>
        public int Format => Bytes[1] >> 4;

        /// <summary>
        /// Gets byte 1 bits 4-7: true = nonnegotiable (0001), false = negotiable (0000).
        /// </summary>
        public bool Nonnegotiable => (Bytes[1] & 0x0F) == 1;

        /// <summary>
        /// Gets byte 2, the FM profile.
        /// </summary>
        public byte FmProfile => Bytes[2];

        /// <summary>
        /// Gets byte 3, the TS profile.
        /// </summary>
        public byte TsProfile => Bytes[3];

        /// <summary>
        /// Gets byte 4, the primary LU protocols for FM data.
        /// </summary>
        public SnaBindLuProtocols Primary => new SnaBindLuProtocols(Bytes[4]);

        /// <summary>
        /// Gets byte 5, the secondary LU protocols for FM data.
        /// </summary>
        public SnaBindLuProtocols Secondary => new SnaBindLuProtocols(Bytes[5]);

        /// <summary>
        /// Gets byte 6 bit 1: FM headers allowed.
        /// </summary>
        public bool FmHeaders => (Bytes[6] & 0x40) != 0;

        /// <summary>
        /// Gets byte 6 bit 2: with brackets in use, 1 = bracket reset state BETB, 0 = INB (or no brackets
        /// when neither LU may send EB).
        /// </summary>
        public bool BracketResetBetweenBrackets => (Bytes[6] & 0x20) != 0;

        /// <summary>
        /// Gets a value indicating whether brackets are used: byte 6 bit 2, or either LU may send EB.
        /// </summary>
        public bool BracketsUsed => BracketResetBetweenBrackets || Primary.MaySendEndBracket || Secondary.MaySendEndBracket;

        /// <summary>
        /// Gets byte 6 bit 3: 1 = bracket termination rule 1 (conditional), 0 = rule 2 (unconditional).
        /// </summary>
        public bool BracketRule1 => (Bytes[6] & 0x10) != 0;

        /// <summary>
        /// Gets byte 6 bit 4: alternate code set may be used.
        /// </summary>
        public bool AlternateCode => (Bytes[6] & 0x08) != 0;

        /// <summary>
        /// Gets byte 6 bit 5: sequence numbers available for sync point resynchronization.
        /// </summary>
        public bool SequenceNumbersAvailable => (Bytes[6] & 0x04) != 0;

        /// <summary>
        /// Gets byte 6 bit 6: BIS sent.
        /// </summary>
        public bool BisSent => (Bytes[6] & 0x02) != 0;

        /// <summary>
        /// Gets byte 7 bits 0-1: normal-flow send/receive mode, 0 full-duplex, 1 half-duplex contention, 2 half-duplex flip-flop, 3 reserved.
        /// </summary>
        public int SendReceiveMode => Bytes[7] >> 6;

        /// <summary>
        /// Gets byte 7 bit 2: 1 = symmetric responsibility for recovery, 0 = the contention loser is responsible.
        /// </summary>
        public bool SymmetricRecovery => (Bytes[7] & 0x20) != 0;

        /// <summary>
        /// Gets byte 7 bit 3: 1 = primary is contention winner, 0 = secondary is.
        /// </summary>
        public bool PrimaryContentionWinner => (Bytes[7] & 0x10) != 0;

        /// <summary>
        /// Gets byte 7 bit 7: half-duplex flip-flop reset state, 1 = primary sends first, 0 = secondary sends first.
        /// </summary>
        public bool PrimarySendsFirst => (Bytes[7] & 0x01) != 0;

        /// <summary>
        /// Gets byte 8 bit 0: secondary-to-primary pacing in two stages (1) or one stage (0).
        /// </summary>
        public bool SecondaryToPrimaryTwoStage => (Bytes[8] & 0x80) != 0;

        /// <summary>
        /// Gets byte 8 bits 2-7: secondary send window (0 = no pacing).
        /// </summary>
        public int SecondarySendWindow => Bytes[8] & 0x3F;

        /// <summary>
        /// Gets byte 9 bits 2-7: secondary receive window.
        /// </summary>
        public int SecondaryReceiveWindow => Bytes[9] & 0x3F;

        /// <summary>
        /// Gets byte 10 decoded: the largest RU the secondary sends on the normal flow, or 0 for no maximum.
        /// </summary>
        public int SecondaryMaxRu => RuSize(Bytes[10]);

        /// <summary>
        /// Gets byte 11 decoded: the largest RU the primary sends on the normal flow, or 0 for no maximum.
        /// </summary>
        public int PrimaryMaxRu => RuSize(Bytes[11]);

        /// <summary>
        /// Gets byte 12 bit 0: primary-to-secondary pacing in ONE stage (1) or two stages (0); the meaning is the reverse of byte 8 bit 0.
        /// </summary>
        public bool PrimaryToSecondaryOneStage => (Bytes[12] & 0x80) != 0;

        /// <summary>
        /// Gets byte 12 bits 2-7: primary send window.
        /// </summary>
        public int PrimarySendWindow => Bytes[12] & 0x3F;

        /// <summary>
        /// Gets byte 13 bits 2-7: primary receive window.
        /// </summary>
        public int PrimaryReceiveWindow => Bytes[13] & 0x3F;

        /// <summary>
        /// Gets byte 14 bit 0: PS usage field format, 0 basic, 1 reserved.
        /// </summary>
        public bool PsUsageReservedFormat => (Bytes[14] & 0x80) != 0;

        /// <summary>
        /// Gets byte 14 bits 1-7: the LU-LU session type (LU type).
        /// </summary>
        public int LuType => Bytes[14] & 0x7F;

        /// <summary>
        /// Gets bytes 15-25, the PS characteristics.
        /// </summary>
        public ReadOnlySpan<byte> PsCharacteristics => Bytes.Slice(15, 11);

        /// <summary>
        /// Gets byte 26 bits 0-1, private cryptography options (0 none, 1 supported), or 0 when absent.
        /// </summary>
        public int PrivateCryptography => Bytes.Length > 26 ? Bytes[26] >> 6 : 0;

        /// <summary>
        /// Gets byte 26 bits 2-3, session-level cryptography (0 none, 1 selective, 3 mandatory), or 0 when absent.
        /// </summary>
        public int SessionCryptography => Bytes.Length > 26 ? (Bytes[26] >> 4) & 3 : 0;

        /// <summary>
        /// Gets byte 26 bits 4-7: how many more cryptography bytes follow (0 or 9).
        /// </summary>
        public int CryptographyLength => Bytes.Length > 26 ? Bytes[26] & 0x0F : 0;

        /// <summary>
        /// Gets the primary LU name bytes (EBCDIC), or empty when absent.
        /// </summary>
        public ReadOnlySpan<byte> PrimaryLuName => Field(0);

        /// <summary>
        /// Gets the user data bytes, or empty when absent.
        /// </summary>
        public ReadOnlySpan<byte> UserData => Field(1);

        /// <summary>
        /// Gets the user request correlation bytes, or empty when absent.
        /// </summary>
        public ReadOnlySpan<byte> UserRequestCorrelation => Field(2);

        /// <summary>
        /// Gets the secondary LU name bytes (EBCDIC), or empty when absent.
        /// </summary>
        public ReadOnlySpan<byte> SecondaryLuName => Field(3);

        /// <summary>
        /// Gets the LU type 2 session screen size from byte 24 (GA23-0061-2 Figure 1-11), as rows and
        /// columns; the rows are 0 when the code is not one of the defined values or the BIND is not LU 2.
        /// </summary>
        public (int Rows, int Columns) Lu2ScreenSize
        {
            get
            {
                if (LuType != 2) return (0, 0);
                int code = Bytes[24] & 0x7F;
                return code switch
                {
                    0x01 => (12, 40),
                    0x02 => (24, 80),
                    0x7E => (Bytes[20], Bytes[21]),
                    0x7F => (Bytes[22], Bytes[23]),
                    _ => (0, 0),
                };
            }
        }

        /// <summary>
        /// Reads a BIND RU.
        /// </summary>
        /// <param name="ru">
        /// The RU, starting at the X'31' request code.
        /// </param>
        /// <param name="bind">
        /// The BIND.
        /// </param>
        /// <returns>
        /// False when the RU does not start with X'31' or is shorter than 26 bytes.
        /// </returns>
        public static bool TryDecode(ReadOnlySpan<byte> ru, out SnaBind bind)
        {
            if (ru.Length < MinimumLength || ru[0] != RequestCode)
            {
                bind = default;
                return false;
            }

            bind = new SnaBind(ru);
            return true;
        }

        /// <summary>
        /// Decodes a maximum RU size byte (bytes 10 and 11): bit 0 off means no maximum; otherwise
        /// X'ab' = a * 2**b.
        /// </summary>
        /// <param name="value">
        /// The byte.
        /// </param>
        /// <returns>
        /// The size in bytes, or 0 for no maximum.
        /// </returns>
        public static int RuSize(byte value) => (value & 0x80) == 0 ? 0 : (value >> 4) << (value & 0x0F);

        /// <summary>
        /// Names a send/receive mode.
        /// </summary>
        /// <param name="mode">
        /// Byte 7 bits 0-1.
        /// </param>
        /// <returns>
        /// The plain-words name.
        /// </returns>
        public static string SendReceiveModeName(int mode) => mode switch
        {
            0 => "full-duplex",
            1 => "half-duplex contention",
            2 => "half-duplex flip-flop",
            _ => "reserved send/receive mode",
        };

        /// <summary>
        /// The BIND in plain words, one field per line.
        /// </summary>
        /// <returns>
        /// The text.
        /// </returns>
        public string Describe()
        {
            StringBuilder text = new StringBuilder(640);
            text.Append("BIND ").Append(Nonnegotiable ? "nonnegotiable" : "negotiable");
            if (Format != 0) text.Append(" (format ").Append(Format).Append(", not defined)");
            text.Append(", FM profile ").Append(FmProfile).Append(", TS profile ").Append(TsProfile).Append('\n');
            text.Append("  primary: ").Append(Primary.ToString()).Append('\n');
            text.Append("  secondary: ").Append(Secondary.ToString()).Append('\n');
            text.Append("  common: FM headers ").Append(FmHeaders ? "allowed" : "not allowed");
            if (BracketsUsed)
            {
                text.Append(", brackets used, reset state ").Append(BracketResetBetweenBrackets ? "BETB" : "INB");
                text.Append(BracketRule1 ? ", rule 1 (conditional termination)" : ", rule 2 (unconditional termination)");
            }
            else
            {
                text.Append(", no brackets");
            }

            if (AlternateCode) text.Append(", alternate code allowed");
            if (SequenceNumbersAvailable) text.Append(", sequence numbers available");
            if (BisSent) text.Append(", BIS sent");
            text.Append(", ").Append(SendReceiveModeName(SendReceiveMode));
            if (SendReceiveMode != 0)
            {
                text.Append(SymmetricRecovery ? ", symmetric recovery" : ", contention loser recovers");
                text.Append(PrimaryContentionWinner ? ", primary wins contention" : ", secondary wins contention");
            }

            if (SendReceiveMode == 2) text.Append(PrimarySendsFirst ? ", primary sends first" : ", secondary sends first");
            text.Append('\n');
            text.Append("  pacing: secondary send ").Append(SecondarySendWindow).Append(" receive ").Append(SecondaryReceiveWindow);
            text.Append(", primary send ").Append(PrimarySendWindow).Append(" receive ").Append(PrimaryReceiveWindow).Append('\n');
            text.Append("  max RU: secondary sends ").Append(SizeText(SecondaryMaxRu)).Append(", primary sends ").Append(SizeText(PrimaryMaxRu)).Append('\n');
            text.Append("  LU type ").Append(LuType);
            (int rows, int columns) = Lu2ScreenSize;
            if (rows != 0) text.Append(", screen ").Append(rows).Append('x').Append(columns);
            text.Append('\n');
            text.Append("  cryptography: ");
            text.Append(SessionCryptography == 0 ? "none" : SessionCryptography == 1 ? "selective" : SessionCryptography == 3 ? "mandatory" : "reserved");
            if (PrivateCryptography != 0) text.Append(", private");
            if (PrimaryLuName.Length > 0) text.Append("\n  primary LU ").Append(SnaEbcdic.Decode(PrimaryLuName));
            if (UserData.Length > 0) text.Append("\n  user data X'").Append(Convert.ToHexString(UserData)).Append('\'');
            if (UserRequestCorrelation.Length > 0) text.Append("\n  URC X'").Append(Convert.ToHexString(UserRequestCorrelation)).Append('\'');
            if (SecondaryLuName.Length > 0) text.Append("\n  secondary LU ").Append(SnaEbcdic.Decode(SecondaryLuName));
            return text.ToString();
        }

        private static string SizeText(int size) => size == 0 ? "no maximum" : size.ToString();

        private ReadOnlySpan<byte> Field(int which)
        {
            // Byte 26 is the cryptography byte; with session-level cryptography another 9 bytes follow.
            if (Bytes.Length <= 26) return ReadOnlySpan<byte>.Empty;
            int offset = 27 + CryptographyLength;
            for (int i = 0; ; i++)
            {
                if (offset >= Bytes.Length) return ReadOnlySpan<byte>.Empty;
                int length = Bytes[offset];
                if (offset + 1 + length > Bytes.Length) return ReadOnlySpan<byte>.Empty;
                if (i == which) return Bytes.Slice(offset + 1, length);
                offset += 1 + length;
            }
        }
    }
}
