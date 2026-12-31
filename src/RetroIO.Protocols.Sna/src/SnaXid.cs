//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Buffers.Binary;
using System.Text;

namespace RetroIO.Protocols.Sna
{
    /// <summary>
    /// The information field of an XID command or response: formats 0, 1, 2 and 3.
    /// </summary>
    /// <remarks>
    /// <para>Formats 0, 1 and 2 follow GA27-3136-5 pages 4-195 to 4-202 ("DLC XID Information-Field
    /// Formats"). Format 3 is not in that edition; it follows GA27-3136-10 ("SNA Formats") pages 2-4 to
    /// 2-7. Bytes are numbered from 0, bits from the leftmost bit 0, as in the manuals.</para>
    /// <para>All formats: byte 0 bits 0-3 the format, bits 4-7 the type of the sending node (1 PU T1,
    /// 2 PU T2, 4 subarea node PU T4 or T5); byte 1 the length of a variable-format field (reserved for
    /// format 0); bytes 2-5 the node identification, a 12-bit block number then a 20-bit ID number.
    /// Format 0 is those six bytes only.</para>
    /// <para>Format 1 (PU T1/T2 to subarea node): byte 8 link-station flags, byte 9 node
    /// characteristics, bytes 10-11 maximum I-field length, byte 12 SDLC command/response profile,
    /// byte 13 SIM/RIM support, byte 16 maximum I-frames before an acknowledgment (this also gives
    /// the modulus), bytes 18 onward the SDLC address assignment field and dial digits.</para>
    /// <para>Format 2 (subarea node to subarea node): byte 8 TG status and segment assembly, byte 9 FID
    /// types, bytes 11-12 maximum PIU, byte 13 TG number, bytes 14-17 subarea address, byte 18 error
    /// status, byte 19 contact or load status, bytes 20-27 the IPL load module name in EBCDIC, byte 30
    /// the DLC type, and for SDLC bytes 31-38.</para>
    /// <para>Format 3 (GA27-3136-10): bytes 8-9 node characteristics, byte 10 BIND pacing, byte 17 DLC
    /// type, byte 18 length of the DLC dependent section, and for SDLC byte 19 link-station flags,
    /// bytes 21-22 maximum BTU length, byte 23 profile, byte 24 SIM/RIM support, byte 27 maximum
    /// I-frames.</para>
    /// </remarks>
    public readonly ref struct SnaXid
    {
        private SnaXid(ReadOnlySpan<byte> bytes)
        {
            Bytes = bytes;
        }

        /// <summary>
        /// Gets the whole information field.
        /// </summary>
        public ReadOnlySpan<byte> Bytes { get; }

        /// <summary>
        /// Gets the format, byte 0 bits 0-3.
        /// </summary>
        public int Format => Bytes[0] >> 4;

        /// <summary>
        /// Gets the type of the sending node, byte 0 bits 4-7: 1 PU T1, 2 PU T2, 4 subarea node.
        /// </summary>
        public int NodeType => Bytes[0] & 0x0F;

        /// <summary>
        /// Gets the length of a variable-format field, byte 1 (reserved in format 0).
        /// </summary>
        public int VariableLength => Bytes[1];

        /// <summary>
        /// Gets the block number, bytes 2-5 bits 0-11: the product-specific IDBLK.
        /// </summary>
        public int BlockNumber => (int)(BinaryPrimitives.ReadUInt32BigEndian(Bytes.Slice(2)) >> 20);

        /// <summary>
        /// Gets the ID number, bytes 2-5 bits 12-31: the IDNUM.
        /// </summary>
        public int IdNumber => (int)(BinaryPrimitives.ReadUInt32BigEndian(Bytes.Slice(2)) & 0xFFFFF);

        /// <summary>
        /// Gets a value indicating whether the sender says it is a primary link station (format 1 byte 8 bit 2).
        /// </summary>
        public bool Format1SenderIsPrimary => Format == 1 && Bytes.Length > 8 && (Bytes[8] & 0x20) != 0;

        /// <summary>
        /// Gets a value indicating two-way simultaneous rather than two-way alternating (format 1 byte 8 bits 4-7 = 1; format 2 byte 31 bits 6-7 = 01; format 3 byte 19 bits 6-7 = 01).
        /// </summary>
        public bool TwoWaySimultaneous => Format switch
        {
            1 => Bytes.Length > 8 && (Bytes[8] & 0x0F) == 1,
            2 => Bytes.Length > 31 && Bytes[30] == 1 && (Bytes[31] & 0x03) == 1,
            3 => Bytes.Length > 19 && Bytes[17] == 1 && (Bytes[19] & 0x03) == 1,
            _ => false,
        };

        /// <summary>
        /// Gets the segment assembly capability (format 1 byte 9 bits 2-3, format 2 byte 8 bits 2-3), or -1.
        /// </summary>
        public int SegmentAssembly => Format switch
        {
            1 => Bytes.Length > 9 ? (Bytes[9] >> 4) & 3 : -1,
            2 => Bytes.Length > 8 ? (Bytes[8] >> 4) & 3 : -1,
            _ => -1,
        };

        /// <summary>
        /// Gets the largest I-field (format 1 bytes 10-11, format 2 bytes 32-33 for SDLC) or BTU (format 3 bytes 21-22 for SDLC) the sender can receive, or -1.
        /// </summary>
        public int MaximumReceive => Format switch
        {
            1 => Bytes.Length > 11 ? BinaryPrimitives.ReadUInt16BigEndian(Bytes.Slice(10)) & 0x7FFF : -1,
            2 => Bytes.Length > 33 && Bytes[30] == 1 ? BinaryPrimitives.ReadUInt16BigEndian(Bytes.Slice(32)) : -1,
            3 => Bytes.Length > 22 && Bytes[17] == 1 ? BinaryPrimitives.ReadUInt16BigEndian(Bytes.Slice(21)) & 0x7FFF : -1,
            _ => -1,
        };

        /// <summary>
        /// Gets the SDLC command/response profile (0 = SNA link profile), or -1.
        /// </summary>
        public int Profile => Format switch
        {
            1 => Bytes.Length > 12 ? Bytes[12] & 0x0F : -1,
            2 => Bytes.Length > 34 && Bytes[30] == 1 ? Bytes[34] & 0x0F : -1,
            3 => Bytes.Length > 23 && Bytes[17] == 1 ? Bytes[23] & 0x0F : -1,
            _ => -1,
        };

        /// <summary>
        /// Gets the most I-frames the sender takes before it acknowledges (below 8 means modulo 8, 8 or more modulo 128), or -1.
        /// </summary>
        public int MaximumOutstanding => Format switch
        {
            1 => Bytes.Length > 16 ? Bytes[16] & 0x7F : -1,
            2 => Bytes.Length > 38 && Bytes[30] == 1 ? Bytes[38] & 0x7F : -1,
            3 => Bytes.Length > 27 && Bytes[17] == 1 ? Bytes[27] & 0x7F : -1,
            _ => -1,
        };

        /// <summary>
        /// Gets the maximum PIU length (format 2 bytes 11-12), or -1.
        /// </summary>
        public int MaximumPiu => Format == 2 && Bytes.Length > 12 ? BinaryPrimitives.ReadUInt16BigEndian(Bytes.Slice(11)) : -1;

        /// <summary>
        /// Gets the transmission group number (format 2 byte 13), or -1.
        /// </summary>
        public int TransmissionGroup => Format == 2 && Bytes.Length > 13 ? Bytes[13] : -1;

        /// <summary>
        /// Gets the subarea address (format 2 bytes 14-17), or 0.
        /// </summary>
        public uint SubareaAddress => Format == 2 && Bytes.Length > 17 ? BinaryPrimitives.ReadUInt32BigEndian(Bytes.Slice(14)) : 0;

        /// <summary>
        /// Gets the DLC type (format 2 byte 30, format 3 byte 17): 1 SDLC, 2 System/370 channel; or -1.
        /// </summary>
        public int DlcType => Format switch
        {
            2 => Bytes.Length > 30 ? Bytes[30] : -1,
            3 => Bytes.Length > 17 ? Bytes[17] : -1,
            _ => -1,
        };

        /// <summary>
        /// Gets the SDLC address to be assigned (format 1, bytes 19 onward, length in byte 18), or an empty span.
        /// </summary>
        public ReadOnlySpan<byte> AssignedAddress
        {
            get
            {
                if (Format != 1 || Bytes.Length < 19) return ReadOnlySpan<byte>.Empty;
                int length = Bytes[18];
                return Bytes.Length >= 19 + length ? Bytes.Slice(19, length) : ReadOnlySpan<byte>.Empty;
            }
        }

        /// <summary>
        /// Reads an XID information field.
        /// </summary>
        /// <param name="bytes">
        /// The information field.
        /// </param>
        /// <param name="xid">
        /// The field.
        /// </param>
        /// <returns>
        /// False when it is shorter than six bytes, or a variable format is shorter than its length byte says.
        /// </returns>
        public static bool TryDecode(ReadOnlySpan<byte> bytes, out SnaXid xid)
        {
            xid = default;
            if (bytes.Length < 6) return false;
            int format = bytes[0] >> 4;
            if (format != 0 && bytes[1] > bytes.Length) return false;
            xid = new SnaXid(format == 0 ? bytes.Slice(0, 6) : (bytes[1] >= 6 ? bytes.Slice(0, bytes[1]) : bytes));
            return true;
        }

        /// <summary>
        /// Names a node type.
        /// </summary>
        /// <param name="type">
        /// Byte 0 bits 4-7.
        /// </param>
        /// <returns>
        /// For example "PU T2".
        /// </returns>
        public static string NodeTypeName(int type) => type switch
        {
            1 => "PU T1",
            2 => "PU T2",
            4 => "subarea node (PU T4 or T5)",
            _ => "reserved type " + type,
        };

        /// <summary>
        /// The field in plain words.
        /// </summary>
        /// <returns>
        /// For example "XID format 0, PU T2, block X'017' ID X'00001'".
        /// </returns>
        public string Describe()
        {
            StringBuilder text = new StringBuilder(160);
            text.Append("XID format ").Append(Format).Append(", ").Append(NodeTypeName(NodeType));
            text.Append(", block X'").Append(BlockNumber.ToString("X3")).Append("' ID X'").Append(IdNumber.ToString("X5")).Append('\'');
            if (Format == 0) return text.ToString();
            if (Format > 3)
            {
                text.Append(", format not known");
                return text.ToString();
            }

            text.Append(", length ").Append(VariableLength);
            if (Format == 1 && Bytes.Length > 8) text.Append(Format1SenderIsPrimary ? ", sender is primary" : ", sender is secondary");
            if (Format == 2)
            {
                if (Bytes.Length > 8) text.Append((Bytes[8] & 0x80) != 0 ? ", TG active" : ", TG inactive");
                if (MaximumPiu >= 0) text.Append(", max PIU ").Append(MaximumPiu);
                if (TransmissionGroup >= 0) text.Append(", TG ").Append(TransmissionGroup);
                if (Bytes.Length > 17) text.Append(", subarea ").Append(SubareaAddress);
                if (Bytes.Length > 27 && Bytes[20] != 0x40) text.Append(", IPL module ").Append(SnaEbcdic.Decode(Bytes.Slice(20, 8)));
            }

            if (Format == 3 && Bytes.Length > 19 && Bytes[17] == 1)
            {
                int role = (Bytes[19] >> 4) & 3;
                text.Append(role switch
                {
                    0 => ", sender is secondary",
                    1 => ", sender is primary",
                    3 => ", role negotiable",
                    _ => ", role reserved",
                });
                if ((Bytes[19] & 0x40) != 0) text.Append(", ABM capable");
            }

            if (DlcType > 0) text.Append(DlcType == 1 ? ", SDLC" : DlcType == 2 ? ", System/370 channel" : ", DLC type " + DlcType);
            if (Format != 2 || DlcType == 1)
            {
                text.Append(TwoWaySimultaneous ? ", two-way simultaneous" : ", two-way alternating");
            }

            if (MaximumReceive >= 0) text.Append(", max receive ").Append(MaximumReceive);
            if (MaximumOutstanding >= 0)
            {
                text.Append(", window ").Append(MaximumOutstanding).Append(MaximumOutstanding < 8 ? " (modulo 8)" : " (modulo 128)");
            }

            if (AssignedAddress.Length > 0) text.Append(", assigns address X'").Append(Convert.ToHexString(AssignedAddress)).Append('\'');
            return text.ToString();
        }
    }
}
