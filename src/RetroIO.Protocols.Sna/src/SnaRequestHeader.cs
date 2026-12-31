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
    /// The RU category: byte 0 bits 1-2 of the request/response header.
    /// </summary>
    public enum SnaRuCategory : byte
    {
        /// <summary>
        /// B'00': function management data (FMD).
        /// </summary>
        FunctionManagementData = 0,

        /// <summary>
        /// B'01': network control (NC).
        /// </summary>
        NetworkControl = 1,

        /// <summary>
        /// B'10': data flow control (DFC).
        /// </summary>
        DataFlowControl = 2,

        /// <summary>
        /// B'11': session control (SC).
        /// </summary>
        SessionControl = 3,
    }

    /// <summary>
    /// The three-byte request or response header (RH), every bit named (GA27-3136-5 chapter 3,
    /// pages 3-1 to 3-7). Bit numbers count from the leftmost bit 0.
    /// </summary>
    /// <remarks>
    /// <para>Byte 0: bit 0 request/response indicator (RRI), bits 1-2 RU category, bit 3 reserved,
    /// bit 4 format indicator (FI), bit 5 sense data included (SDI), bit 6 begin chain (BCI), bit 7
    /// end chain (ECI).</para>
    /// <para>Byte 1: bit 0 definite response 1 (DR1I), bit 1 reserved, bit 2 definite response 2
    /// (DR2I), bit 3 exception response (ERI) in a request or response type (RTI, 0 positive, 1
    /// negative) in a response, bits 4-5 reserved, bit 6 queued response (QRI), bit 7 pacing (PI).</para>
    /// <para>Byte 2 (requests): bit 0 begin bracket (BBI), bit 1 end bracket (EBI), bit 2 change
    /// direction (CDI), bit 3 reserved, bit 4 code selection (CSI), bit 5 enciphered data (EDI), bit 6
    /// padded data (PDI), bit 7 reserved. In a response byte 2 is reserved.</para>
    /// </remarks>
    public readonly struct SnaRequestHeader
    {
        /// <summary>
        /// Byte 0 bit 0: 1 = response.
        /// </summary>
        public const byte ResponseBit = 0x80;

        /// <summary>
        /// Byte 0 bit 4: format indicator.
        /// </summary>
        public const byte FormatBit = 0x08;

        /// <summary>
        /// Byte 0 bit 5: sense data included.
        /// </summary>
        public const byte SenseBit = 0x04;

        /// <summary>
        /// Byte 0 bit 6: begin chain.
        /// </summary>
        public const byte BeginChainBit = 0x02;

        /// <summary>
        /// Byte 0 bit 7: end chain.
        /// </summary>
        public const byte EndChainBit = 0x01;

        /// <summary>
        /// Makes a header from its three bytes.
        /// </summary>
        /// <param name="byte0">
        /// Byte 0.
        /// </param>
        /// <param name="byte1">
        /// Byte 1.
        /// </param>
        /// <param name="byte2">
        /// Byte 2.
        /// </param>
        public SnaRequestHeader(byte byte0, byte byte1, byte byte2)
        {
            Byte0 = byte0;
            Byte1 = byte1;
            Byte2 = byte2;
        }

        /// <summary>
        /// Gets byte 0.
        /// </summary>
        public byte Byte0 { get; }

        /// <summary>
        /// Gets byte 1.
        /// </summary>
        public byte Byte1 { get; }

        /// <summary>
        /// Gets byte 2.
        /// </summary>
        public byte Byte2 { get; }

        /// <summary>
        /// Gets a value indicating whether this is a response header (RRI = 1).
        /// </summary>
        public bool IsResponse => (Byte0 & ResponseBit) != 0;

        /// <summary>
        /// Gets the RU category.
        /// </summary>
        public SnaRuCategory Category => (SnaRuCategory)((Byte0 >> 5) & 3);

        /// <summary>
        /// Gets byte 0 bit 3, reserved.
        /// </summary>
        public bool Reserved0Bit3 => (Byte0 & 0x10) != 0;

        /// <summary>
        /// Gets the format indicator: for LU-LU FMD, 1 = an FM header follows; for SSCP FMD, 1 =
        /// field-formatted RU, 0 = character-coded; for NC, DFC and SC always 1.
        /// </summary>
        public bool FormatIndicator => (Byte0 & FormatBit) != 0;

        /// <summary>
        /// Gets the sense data included indicator: four bytes of sense data start the RU.
        /// </summary>
        public bool SenseDataIncluded => (Byte0 & SenseBit) != 0;

        /// <summary>
        /// Gets the begin chain indicator.
        /// </summary>
        public bool BeginChain => (Byte0 & BeginChainBit) != 0;

        /// <summary>
        /// Gets the end chain indicator.
        /// </summary>
        public bool EndChain => (Byte0 & EndChainBit) != 0;

        /// <summary>
        /// Gets the definite response 1 indicator (DR1I).
        /// </summary>
        public bool DefiniteResponse1 => (Byte1 & 0x80) != 0;

        /// <summary>
        /// Gets byte 1 bit 1, reserved.
        /// </summary>
        public bool Reserved1Bit1 => (Byte1 & 0x40) != 0;

        /// <summary>
        /// Gets the definite response 2 indicator (DR2I).
        /// </summary>
        public bool DefiniteResponse2 => (Byte1 & 0x20) != 0;

        /// <summary>
        /// Gets byte 1 bit 3: in a request the exception response indicator (ERI).
        /// </summary>
        public bool ExceptionResponse => !IsResponse && (Byte1 & 0x10) != 0;

        /// <summary>
        /// Gets byte 1 bit 3 in a response: the response type indicator, 1 = negative response.
        /// </summary>
        public bool Negative => IsResponse && (Byte1 & 0x10) != 0;

        /// <summary>
        /// Gets byte 1 bits 4-5, reserved.
        /// </summary>
        public int Reserved1Bits4To5 => (Byte1 >> 2) & 3;

        /// <summary>
        /// Gets the queued response indicator (QRI): 1 = enqueue the response in the transmission control queues.
        /// </summary>
        public bool QueuedResponse => (Byte1 & 0x02) != 0;

        /// <summary>
        /// Gets the pacing indicator (PI).
        /// </summary>
        public bool Pacing => (Byte1 & 0x01) != 0;

        /// <summary>
        /// Gets the begin bracket indicator (requests only).
        /// </summary>
        public bool BeginBracket => !IsResponse && (Byte2 & 0x80) != 0;

        /// <summary>
        /// Gets the end bracket indicator (requests only).
        /// </summary>
        public bool EndBracket => !IsResponse && (Byte2 & 0x40) != 0;

        /// <summary>
        /// Gets the change direction indicator (requests only).
        /// </summary>
        public bool ChangeDirection => !IsResponse && (Byte2 & 0x20) != 0;

        /// <summary>
        /// Gets byte 2 bit 3, reserved.
        /// </summary>
        public bool Reserved2Bit3 => (Byte2 & 0x10) != 0;

        /// <summary>
        /// Gets the code selection indicator: 0 = code 0, 1 = code 1 (requests only).
        /// </summary>
        public bool CodeSelection => !IsResponse && (Byte2 & 0x08) != 0;

        /// <summary>
        /// Gets the enciphered data indicator (requests only).
        /// </summary>
        public bool Enciphered => !IsResponse && (Byte2 & 0x04) != 0;

        /// <summary>
        /// Gets the padded data indicator: the RU was padded before encipherment (requests only).
        /// </summary>
        public bool Padded => !IsResponse && (Byte2 & 0x02) != 0;

        /// <summary>
        /// Gets byte 2 bit 7, reserved.
        /// </summary>
        public bool Reserved2Bit7 => (Byte2 & 0x01) != 0;

        /// <summary>
        /// Gets the response a request asks for, from DR1I, DR2I and ERI (page 3-3): none, definite or exception.
        /// </summary>
        public string ResponseRequested
        {
            get
            {
                if (IsResponse) return "not a request";
                if (!DefiniteResponse1 && !DefiniteResponse2) return ExceptionResponse ? "no response (ERI set without DR1I or DR2I: reserved)" : "no response";
                string which = DefiniteResponse1 && DefiniteResponse2 ? "DR1 and DR2" : DefiniteResponse1 ? "DR1" : "DR2";
                return (ExceptionResponse ? "exception response (" : "definite response (") + which + ")";
            }
        }

        /// <summary>
        /// Reads a header.
        /// </summary>
        /// <param name="bytes">
        /// At least three bytes.
        /// </param>
        /// <param name="header">
        /// The header.
        /// </param>
        /// <returns>
        /// False when fewer than three bytes are given.
        /// </returns>
        public static bool TryDecode(ReadOnlySpan<byte> bytes, out SnaRequestHeader header)
        {
            if (bytes.Length < 3)
            {
                header = default;
                return false;
            }

            header = new SnaRequestHeader(bytes[0], bytes[1], bytes[2]);
            return true;
        }

        /// <summary>
        /// The name of a category, as the manuals write it.
        /// </summary>
        /// <param name="category">
        /// The category.
        /// </param>
        /// <returns>
        /// FMD, NC, DFC or SC.
        /// </returns>
        public static string CategoryName(SnaRuCategory category) => category switch
        {
            SnaRuCategory.FunctionManagementData => "FMD",
            SnaRuCategory.NetworkControl => "NC",
            SnaRuCategory.DataFlowControl => "DFC",
            _ => "SC",
        };

        /// <summary>
        /// The header in plain words: every bit that is on, by name.
        /// </summary>
        /// <returns>
        /// For example "request, SC, FI, only in chain, definite response (DR1)".
        /// </returns>
        public override string ToString()
        {
            StringBuilder text = new StringBuilder(96);
            text.Append(IsResponse ? (Negative ? "negative response" : "positive response") : "request");
            text.Append(", ").Append(CategoryName(Category));
            if (FormatIndicator) text.Append(", FI");
            if (SenseDataIncluded) text.Append(", sense data included");
            text.Append(", ").Append(BeginChain ? (EndChain ? "only in chain" : "first in chain") : (EndChain ? "last in chain" : "middle of chain"));
            if (IsResponse)
            {
                if (DefiniteResponse1) text.Append(", DR1");
                if (DefiniteResponse2) text.Append(", DR2");
            }
            else
            {
                text.Append(", ").Append(ResponseRequested);
            }

            if (QueuedResponse) text.Append(", queued response");
            if (Pacing) text.Append(", pacing");
            if (BeginBracket) text.Append(", begin bracket");
            if (EndBracket) text.Append(", end bracket");
            if (ChangeDirection) text.Append(", change direction");
            if (CodeSelection) text.Append(", code 1");
            if (Enciphered) text.Append(", enciphered");
            if (Padded) text.Append(", padded");
            if (Reserved0Bit3 || Reserved1Bit1 || Reserved1Bits4To5 != 0 || Reserved2Bit3 || Reserved2Bit7 || (IsResponse && (Byte2 & 0xEE) != 0))
            {
                text.Append(", reserved bits set (X'").Append(Byte0.ToString("X2")).Append(Byte1.ToString("X2")).Append(Byte2.ToString("X2")).Append("')");
            }

            return text.ToString();
        }
    }
}
