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
    /// The format identification (FID) type of a transmission header: the first four bits of byte 0
    /// (GA27-3136-5 chapter 2, pages 2-1 to 2-8).
    /// </summary>
    public enum SnaFid : byte
    {
        /// <summary>
        /// FID0, 10 bytes: non-SNA devices between adjacent subarea nodes without explicit and virtual routes.
        /// </summary>
        Fid0 = 0x0,

        /// <summary>
        /// FID1, 10 bytes: between adjacent subarea nodes without explicit and virtual routes.
        /// </summary>
        Fid1 = 0x1,

        /// <summary>
        /// FID2, 6 bytes: between a subarea node and an adjacent PU type 2 peripheral node (a 3274).
        /// </summary>
        Fid2 = 0x2,

        /// <summary>
        /// FID3, 2 bytes: between a subarea node and an adjacent PU type 1 peripheral node.
        /// </summary>
        Fid3 = 0x3,

        /// <summary>
        /// FID4, 26 bytes: between adjacent subarea nodes with explicit and virtual routes.
        /// </summary>
        Fid4 = 0x4,

        /// <summary>
        /// FIDF, 26 bytes: commands (such as transmission group control) between such nodes.
        /// </summary>
        FidF = 0xF,

        /// <summary>
        /// Any other value: reserved.
        /// </summary>
        Unknown = 0xFF,
    }

    /// <summary>
    /// The mapping field (MPF): which segment of a basic information unit this PIU carries.
    /// </summary>
    public enum SnaMapping : byte
    {
        /// <summary>
        /// B'00': a middle segment.
        /// </summary>
        Middle = 0,

        /// <summary>
        /// B'01': the last segment.
        /// </summary>
        Last = 1,

        /// <summary>
        /// B'10': the first segment.
        /// </summary>
        First = 2,

        /// <summary>
        /// B'11': the whole unit in one PIU.
        /// </summary>
        Only = 3,
    }

    /// <summary>
    /// A transmission header (TH), decoded. Every FID type is recognised; FID0, FID1, FID2, FID3,
    /// FID4 and FIDF fields are all read (GA27-3136-5 pages 2-3 to 2-8).
    /// </summary>
    /// <remarks>
    /// <para>Bit numbers count from the leftmost bit 0, as in the manual. Byte 0 of FID0 to FID3:
    /// bits 0-3 FID, bits 4-5 mapping field, bit 6 reserved, bit 7 expedited flow indicator. In
    /// FID2 bit 6 is reserved in GA27-3136-5; later editions call it ODAI (the OAF'-DAF' assignor
    /// indicator, GA27-3136-10); <see cref="Odai"/> gives it under that name.</para>
    /// <para>FID4 byte 16 holds the mapping field in bits 4-5 and the expedited flow indicator in
    /// bit 7, with the SNA indicator in bit 3.</para>
    /// </remarks>
    public readonly struct SnaTransmissionHeader
    {
        private SnaTransmissionHeader(SnaFid fid, int length, byte[] bytes)
        {
            Fid = fid;
            Length = length;
            Raw = bytes;
        }

        /// <summary>
        /// Gets the FID type.
        /// </summary>
        public SnaFid Fid { get; }

        /// <summary>
        /// Gets the header's length in bytes: 10 (FID0, FID1), 6 (FID2), 2 (FID3), 26 (FID4, FIDF).
        /// </summary>
        public int Length { get; }

        /// <summary>
        /// Gets the header's bytes.
        /// </summary>
        public ReadOnlySpan<byte> Bytes => Raw;

        /// <summary>
        /// Gets the mapping field: from byte 0 bits 4-5, or byte 16 bits 4-5 in FID4.
        /// </summary>
        public SnaMapping Mapping => Fid == SnaFid.Fid4 ? (SnaMapping)((Raw[16] >> 2) & 3) : Fid == SnaFid.FidF ? SnaMapping.Only : (SnaMapping)((Raw[0] >> 2) & 3);

        /// <summary>
        /// Gets a value indicating whether the expedited flow indicator is on: byte 0 bit 7, or byte 16 bit 7 in FID4.
        /// </summary>
        public bool Expedited => Fid == SnaFid.Fid4 ? (Raw[16] & 0x01) != 0 : Fid != SnaFid.FidF && (Raw[0] & 0x01) != 0;

        /// <summary>
        /// Gets FID2 byte 0 bit 6 (ODAI in later editions, reserved in GA27-3136-5).
        /// </summary>
        public bool Odai => Fid == SnaFid.Fid2 && (Raw[0] & 0x02) != 0;

        /// <summary>
        /// Gets the destination address: DAF (FID0/1, two bytes), DAF' (FID2, one byte), DEF (FID4, two bytes), else 0.
        /// </summary>
        public int Destination => Fid switch
        {
            SnaFid.Fid0 or SnaFid.Fid1 => BinaryPrimitives.ReadUInt16BigEndian(Raw.AsSpan(2)),
            SnaFid.Fid2 => Raw[2],
            SnaFid.Fid4 => BinaryPrimitives.ReadUInt16BigEndian(Raw.AsSpan(18)),
            _ => 0,
        };

        /// <summary>
        /// Gets the origin address: OAF (FID0/1), OAF' (FID2), OEF (FID4), else 0.
        /// </summary>
        public int Origin => Fid switch
        {
            SnaFid.Fid0 or SnaFid.Fid1 => BinaryPrimitives.ReadUInt16BigEndian(Raw.AsSpan(4)),
            SnaFid.Fid2 => Raw[3],
            SnaFid.Fid4 => BinaryPrimitives.ReadUInt16BigEndian(Raw.AsSpan(20)),
            _ => 0,
        };

        /// <summary>
        /// Gets the sequence number field (SNF): FID0/1 bytes 6-7, FID2 bytes 4-5, FID4 bytes 22-23, FIDF the command sequence number (bytes 4-5); FID3 has none (0).
        /// </summary>
        public int SequenceNumber => Fid switch
        {
            SnaFid.Fid0 or SnaFid.Fid1 => BinaryPrimitives.ReadUInt16BigEndian(Raw.AsSpan(6)),
            SnaFid.Fid2 => BinaryPrimitives.ReadUInt16BigEndian(Raw.AsSpan(4)),
            SnaFid.Fid4 => BinaryPrimitives.ReadUInt16BigEndian(Raw.AsSpan(22)),
            SnaFid.FidF => BinaryPrimitives.ReadUInt16BigEndian(Raw.AsSpan(4)),
            _ => 0,
        };

        /// <summary>
        /// Gets the data count field (DCF): FID0/1 bytes 8-9, FID4 and FIDF bytes 24-25; -1 when the FID has none.
        /// </summary>
        public int DataCount => Fid switch
        {
            SnaFid.Fid0 or SnaFid.Fid1 => BinaryPrimitives.ReadUInt16BigEndian(Raw.AsSpan(8)),
            SnaFid.Fid4 or SnaFid.FidF => BinaryPrimitives.ReadUInt16BigEndian(Raw.AsSpan(24)),
            _ => -1,
        };

        /// <summary>
        /// Gets the FID3 local session identification (byte 1), else 0.
        /// </summary>
        public byte LocalSessionId => Fid == SnaFid.Fid3 ? Raw[1] : (byte)0;

        /// <summary>
        /// FID4 byte 0 bit 4: transmission group sweep indicator (1 = this PIU may not pass PIUs sent before it).
        /// </summary>
        public bool TgSweep => Fid == SnaFid.Fid4 && (Raw[0] & 0x08) != 0;

        /// <summary>
        /// FID4 byte 0 bit 5: explicit and virtual route support indicator (1 = a node on the path does not support them).
        /// </summary>
        public bool ErVrSupport => Fid == SnaFid.Fid4 && (Raw[0] & 0x04) != 0;

        /// <summary>
        /// FID4 byte 0 bit 6: VR pacing count indicator (1 = the count is 0).
        /// </summary>
        public bool VrPacingCountZero => Fid == SnaFid.Fid4 && (Raw[0] & 0x02) != 0;

        /// <summary>
        /// FID4 byte 0 bit 7: network priority (1 = this flow is network priority).
        /// </summary>
        public bool NetworkPriority => Fid == SnaFid.Fid4 && (Raw[0] & 0x01) != 0;

        /// <summary>
        /// FID4 byte 2 bits 0-3: initial explicit route number.
        /// </summary>
        public int InitialExplicitRoute => Fid == SnaFid.Fid4 ? Raw[2] >> 4 : 0;

        /// <summary>
        /// FID4 byte 2 bits 4-7: explicit route number.
        /// </summary>
        public int ExplicitRoute => Fid == SnaFid.Fid4 ? Raw[2] & 0x0F : 0;

        /// <summary>
        /// FID4 byte 3 bits 0-3: virtual route number.
        /// </summary>
        public int VirtualRoute => Fid == SnaFid.Fid4 ? Raw[3] >> 4 : 0;

        /// <summary>
        /// FID4 byte 3 bits 6-7: transmission priority (0 low, 1 medium, 2 high).
        /// </summary>
        public int TransmissionPriority => Fid == SnaFid.Fid4 ? Raw[3] & 0x03 : 0;

        /// <summary>
        /// FID4 byte 4 bit 0: VR change window indicator (0 increment, 1 decrement the window size).
        /// </summary>
        public bool VrChangeWindowDecrement => Fid == SnaFid.Fid4 && (Raw[4] & 0x80) != 0;

        /// <summary>
        /// FID4 byte 4 bit 1: TG non-FIFO indicator (1 = FIFO not required).
        /// </summary>
        public bool TgNonFifo => Fid == SnaFid.Fid4 && (Raw[4] & 0x40) != 0;

        /// <summary>
        /// FID4 byte 4 bits 2-3: TG sequence indicator (0 non-sequenced non-supervisory, 1 non-sequenced supervisory, 2 singly sequenced).
        /// </summary>
        public int TgSequenceType => Fid == SnaFid.Fid4 ? (Raw[4] >> 4) & 3 : 0;

        /// <summary>
        /// FID4 bytes 4-5 bits 4-15: transmission group sequence number.
        /// </summary>
        public int TgSequenceNumber => Fid == SnaFid.Fid4 ? BinaryPrimitives.ReadUInt16BigEndian(Raw.AsSpan(4)) & 0x0FFF : 0;

        /// <summary>
        /// FID4 byte 6 bit 0: VR pacing request.
        /// </summary>
        public bool VrPacingRequest => Fid == SnaFid.Fid4 && (Raw[6] & 0x80) != 0;

        /// <summary>
        /// FID4 byte 6 bit 1: VR pacing response.
        /// </summary>
        public bool VrPacingResponse => Fid == SnaFid.Fid4 && (Raw[6] & 0x40) != 0;

        /// <summary>
        /// FID4 byte 6 bit 2: VR change window reply indicator.
        /// </summary>
        public bool VrChangeWindowReply => Fid == SnaFid.Fid4 && (Raw[6] & 0x20) != 0;

        /// <summary>
        /// FID4 byte 6 bit 3: VR reset window indicator (1 = reset the window size to its minimum).
        /// </summary>
        public bool VrResetWindow => Fid == SnaFid.Fid4 && (Raw[6] & 0x10) != 0;

        /// <summary>
        /// FID4 bytes 6-7 bits 4-15: VR send sequence number.
        /// </summary>
        public int VrSendSequenceNumber => Fid == SnaFid.Fid4 ? BinaryPrimitives.ReadUInt16BigEndian(Raw.AsSpan(6)) & 0x0FFF : 0;

        /// <summary>
        /// FID4 bytes 8-11: destination subarea address.
        /// </summary>
        public uint DestinationSubarea => Fid == SnaFid.Fid4 ? BinaryPrimitives.ReadUInt32BigEndian(Raw.AsSpan(8)) : 0;

        /// <summary>
        /// FID4 bytes 12-15: origin subarea address.
        /// </summary>
        public uint OriginSubarea => Fid == SnaFid.Fid4 ? BinaryPrimitives.ReadUInt32BigEndian(Raw.AsSpan(12)) : 0;

        /// <summary>
        /// FID4 byte 16 bit 3: SNA indicator (1 = SNA, 0 = not SNA).
        /// </summary>
        public bool SnaIndicator => Fid == SnaFid.Fid4 && (Raw[16] & 0x10) != 0;

        /// <summary>
        /// FIDF byte 2: command format (X'01' the only value defined).
        /// </summary>
        public byte CommandFormat => Fid == SnaFid.FidF ? Raw[2] : (byte)0;

        /// <summary>
        /// FIDF byte 3: command type (X'01' TG SNF wrap acknowledgment, the only value defined).
        /// </summary>
        public byte CommandType => Fid == SnaFid.FidF ? Raw[3] : (byte)0;

        private byte[] Raw { get; }

        /// <summary>
        /// The header length for a FID type, from the first byte of a PIU.
        /// </summary>
        /// <param name="first">
        /// Byte 0 of the PIU.
        /// </param>
        /// <returns>
        /// The length, or 0 for a reserved FID.
        /// </returns>
        public static int LengthFor(byte first)
        {
            switch (first >> 4)
            {
                case 0x0:
                case 0x1: return 10;
                case 0x2: return 6;
                case 0x3: return 2;
                case 0x4:
                case 0xF: return 26;
                default: return 0;
            }
        }

        /// <summary>
        /// Reads the transmission header at the start of a PIU.
        /// </summary>
        /// <param name="piu">
        /// The PIU.
        /// </param>
        /// <param name="header">
        /// The header.
        /// </param>
        /// <returns>
        /// False for a reserved FID or a PIU shorter than its header.
        /// </returns>
        public static bool TryDecode(ReadOnlySpan<byte> piu, out SnaTransmissionHeader header)
        {
            header = default;
            if (piu.Length < 1) return false;
            int length = LengthFor(piu[0]);
            if (length == 0 || piu.Length < length) return false;
            int fid = piu[0] >> 4;
            header = new SnaTransmissionHeader(fid == 0xF ? SnaFid.FidF : (SnaFid)fid, length, piu.Slice(0, length).ToArray());
            return true;
        }

        /// <summary>
        /// The header in plain words.
        /// </summary>
        /// <returns>
        /// For example "FID2, only segment, expedited, DAF' 0, OAF' 0, SNF 1".
        /// </returns>
        public override string ToString()
        {
            if (Raw == null) return "no transmission header";
            StringBuilder text = new StringBuilder(80);
            text.Append(Fid == SnaFid.FidF ? "FIDF" : "FID" + (int)Fid);
            if (Fid == SnaFid.FidF)
            {
                text.Append(", command format X'").Append(CommandFormat.ToString("X2")).Append("' type X'").Append(CommandType.ToString("X2")).Append('\'');
                if (CommandType == 0x01) text.Append(" (TG sequence number wrap acknowledgment)");
                text.Append(", command SNF ").Append(SequenceNumber);
                return text.ToString();
            }

            text.Append(", ").Append(MappingText(Mapping));
            text.Append(Expedited ? ", expedited" : ", normal flow");
            switch (Fid)
            {
                case SnaFid.Fid0:
                case SnaFid.Fid1:
                    text.Append(", DAF X'").Append(Destination.ToString("X4")).Append("', OAF X'").Append(Origin.ToString("X4"))
                        .Append("', SNF ").Append(SequenceNumber).Append(", DCF ").Append(DataCount);
                    break;
                case SnaFid.Fid2:
                    text.Append(", DAF' ").Append(Destination).Append(", OAF' ").Append(Origin).Append(", SNF ").Append(SequenceNumber);
                    if (Odai) text.Append(", ODAI 1");
                    break;
                case SnaFid.Fid3:
                    text.Append(", LSID X'").Append(LocalSessionId.ToString("X2")).Append("' (").Append(LsidText(LocalSessionId)).Append(')');
                    break;
                case SnaFid.Fid4:
                    text.Append(", ER ").Append(ExplicitRoute).Append(" (initial ").Append(InitialExplicitRoute).Append("), VR ").Append(VirtualRoute)
                        .Append(", priority ").Append(PriorityText(TransmissionPriority))
                        .Append(", DSAF X'").Append(DestinationSubarea.ToString("X8")).Append("' DEF X'").Append(Destination.ToString("X4"))
                        .Append("', OSAF X'").Append(OriginSubarea.ToString("X8")).Append("' OEF X'").Append(Origin.ToString("X4"))
                        .Append("', SNF ").Append(SequenceNumber).Append(", DCF ").Append(DataCount)
                        .Append(", TG SNF ").Append(TgSequenceNumber).Append(", VR SNF ").Append(VrSendSequenceNumber);
                    if (TgSweep) text.Append(", TG sweep");
                    if (NetworkPriority) text.Append(", network priority");
                    if (VrPacingRequest) text.Append(", VR pacing request");
                    if (VrPacingResponse) text.Append(", VR pacing response");
                    if (!SnaIndicator) text.Append(", not SNA");
                    break;
            }

            return text.ToString();
        }

        private static string MappingText(SnaMapping mapping) => mapping switch
        {
            SnaMapping.First => "first segment",
            SnaMapping.Middle => "middle segment",
            SnaMapping.Last => "last segment",
            _ => "only segment",
        };

        private static string PriorityText(int priority) => priority switch
        {
            0 => "low",
            1 => "medium",
            2 => "high",
            _ => "reserved",
        };

        /// <summary>
        /// The FID3 LSID: 00000000 SSCP-PU, 01xxxxxx SSCP-LU, 10xxxxxx reserved, 11xxxxxx LU-LU (page 2-3).
        /// </summary>
        private static string LsidText(byte lsid)
        {
            if (lsid == 0) return "SSCP-PU session";
            return (lsid >> 6) switch
            {
                1 => "SSCP-LU session",
                3 => "LU-LU session",
                _ => "reserved",
            };
        }
    }
}
