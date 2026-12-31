//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.Text;

namespace RetroIO.Protocols.X25.Models
{
    /// <summary>
    /// X.25 Packet Parser - Parses all X.25 packet types according to ITU-T X.25 standard
    /// Provides 100% accurate packet parsing with proper GFI, LCN, and PTI decoding
    /// </summary>
    public static class X25PacketParser
    {
        /// <summary>
        /// Parse any X.25 packet and return structured information
        /// </summary>
        public static X25PacketInfo ParsePacket(byte[] data)
        {
            return ParsePacket(data, false);
        }

        /// <summary>
        /// Parses a packet; with <paramref name="x75"/> set, as an X.75 packet between signalling terminals, whose Call
        /// Request, Call Connected and extended Clear Request carry the network utility length and field after the
        /// address block (X.75 4.2.1.4-5, 4.2.2, 4.2.3.3). Every other packet is laid out as in X.25.
        /// </summary>
        public static X25PacketInfo ParsePacket(byte[] data, bool x75)
        {
            if (data == null || data.Length < 3)
                throw new ArgumentException("X.25 packet must be at least 3 bytes (GFI + LCN + PTI)");

            var info = new X25PacketInfo();
            info.X75 = x75;

            // Parse GFI
            byte gfi = data[0];
            info.QBit = (gfi & X25PacketBuilder.GFI.Q_BIT_MASK) != 0;
            info.DBit = (gfi & X25PacketBuilder.GFI.D_BIT_MASK) != 0;
            info.Modulo128 = (gfi & X25PacketBuilder.GFI.MODULO_MASK) == X25PacketBuilder.GFI.MODULO_128;

            // Parse LCN
            info.LCN = X25PacketBuilder.ExtractLCN(gfi, data[1]);

            // Parse PTI and packet-specific fields
            byte pti = data[2];
            info.PacketType = GetPacketType(pti);
            info.RawPTI = pti;

            // Parse packet-specific content
            ParsePacketContent(data, info);

            return info;
        }

        /// <summary>
        /// Parse packet-specific content based on packet type
        /// </summary>
        private static void ParsePacketContent(byte[] data, X25PacketInfo info)
        {
            switch (info.PacketType)
            {
                case X25PacketType.Data:
                    ParseDataPacket(data, info);
                    break;
                case X25PacketType.RR:
                case X25PacketType.RNR:
                case X25PacketType.REJ:
                    ParseSupervisoryPacket(data, info);
                    break;
                case X25PacketType.CallRequest:
                    ParseCallRequestPacket(data, info);
                    break;
                case X25PacketType.CallAccepted:
                    ParseCallAcceptedPacket(data, info);
                    break;
                case X25PacketType.ClearRequest:
                    ParseClearRequestPacket(data, info);
                    break;
                case X25PacketType.ClearConfirmation:
                    // X.75 Figure 8: between signalling terminals the clear confirmation is the three header octets
                    // and nothing else.
                    if (info.X75)
                    {
                        if (data.Length > 3)
                        {
                            info.ParseError = "an X.75 clear confirmation is three octets (X.75 Figure 8)";
                        }

                        break;
                    }

                    // The extended DCE clear confirmation carries charging information (X.25 5.2.5,
                    // Figure 5-7): address block, facility length, facilities, no user data.
                    ParseExtendedClearTail(data, 3, info, allowUserData: false);
                    break;
                case X25PacketType.Interrupt:
                    ParseInterruptPacket(data, info);
                    break;
                case X25PacketType.ResetRequest:
                    ParseResetRequestPacket(data, info);
                    break;
                case X25PacketType.RestartRequest:
                    ParseRestartRequestPacket(data, info);
                    break;
                case X25PacketType.RegistrationRequest:
                    ParseRegistrationRequestPacket(data, info);
                    break;
                case X25PacketType.RegistrationConfirmation:
                    ParseRegistrationConfirmationPacket(data, info);
                    break;
                case X25PacketType.Diagnostic:
                    ParseDiagnosticPacket(data, info);
                    break;
            }
        }

        /// <summary>
        /// Parse data packet content
        /// </summary>
        private static void ParseDataPacket(byte[] data, X25PacketInfo info)
        {
            if (info.Modulo128)
            {
                // Modulo 128: PTI=0x00, followed by P(S), P(R), then user data
                if (data.Length >= 5)
                {
                    info.PS = data[3];
                    info.PR = data[4];
                    info.MBit = (data[0] & 0x20) != 0; // M-bit in GFI

                    if (data.Length > 5)
                    {
                        info.UserData = new byte[data.Length - 5];
                        Array.Copy(data, 5, info.UserData, 0, data.Length - 5);
                    }
                }
            }
            else
            {
                // Modulo 8: P(S) and P(R) in PTI
                info.PS = X25PacketBuilder.ExtractPS(data[2]);
                info.PR = X25PacketBuilder.ExtractPR(data[2]);
                info.MBit = (data[2] & 0x10) != 0; // M-bit in PTI

                if (data.Length > 3)
                {
                    info.UserData = new byte[data.Length - 3];
                    Array.Copy(data, 3, info.UserData, 0, data.Length - 3);
                }
            }
        }

        /// <summary>
        /// Parse supervisory packet (RR, RNR, REJ)
        /// </summary>
        private static void ParseSupervisoryPacket(byte[] data, X25PacketInfo info)
        {
            if (info.Modulo128)
            {
                // Modulo 128: P(R) in separate byte
                if (data.Length >= 4)
                {
                    info.PR = data[3];
                }
            }
            else
            {
                // Modulo 8: P(R) in PTI
                info.PR = X25PacketBuilder.ExtractPR(data[2]);
            }
        }

        /// <summary>
        /// Parse CALL REQUEST packet
        /// </summary>
        private static void ParseCallRequestPacket(byte[] data, X25PacketInfo info)
        {
            if (data.Length < 4) return;

            int offset = 3; // Skip GFI, LCN, PTI

            // Address length octet: calling length in the high nibble, called length in the low nibble
            // (ITU-T X.25). The called and calling digits then follow as ONE contiguous BCD nibble stream,
            // called first: the calling address may begin mid-octet when the called length is odd.
            byte addressLengths = data[offset++];
            int callingLength = (addressLengths >> 4) & 0x0F;
            int calledLength = addressLengths & 0x0F;
            int totalDigits = calledLength + callingLength;
            int addressBytes = (totalDigits + 1) / 2;

            if (offset + addressBytes > data.Length)
            {
                info.ParseError = "address lengths " + calledLength + "+" + callingLength + " digits exceed the packet";
                return;
            }

            string digits = ExtractBcdDigits(data, offset, totalDigits);
            info.CalledAddress = digits.Substring(0, calledLength);
            info.CallingAddress = digits.Substring(calledLength, callingLength);
            offset += addressBytes;

            if (info.X75 && !ReadNetworkUtilities(data, ref offset, info))
            {
                return;
            }

            ParseFacilitiesAndUserData(data, offset, info);
        }

        /// <summary>
        /// Reads the X.75 network utility length octet and field at <paramref name="offset"/> (X.75 4.2.1.4: bits 6-1
        /// the length, bits 8 and 7 "unassigned and set to 0"; 4.2.1.5: at most 63 octets) and moves past them.
        /// </summary>
        /// <returns>
        /// False, with <see cref="X25PacketInfo.ParseError"/> set, when the field is missing or does not fit.
        /// </returns>
        private static bool ReadNetworkUtilities(byte[] data, ref int offset, X25PacketInfo info)
        {
            if (offset >= data.Length)
            {
                info.ParseError = "an X.75 packet needs its network utility length here (X.75 4.2.1.4)";
                return false;
            }

            byte lengthOctet = data[offset++];
            if ((lengthOctet & 0xC0) != 0)
            {
                info.ParseError = "network utility length octet has bit 8 or 7 set (X.75 4.2.1.4)";
                return false;
            }

            int length = lengthOctet & 0x3F;
            if (offset + length > data.Length)
            {
                info.ParseError = "network utility length " + length + " exceeds the packet";
                return false;
            }

            info.NetworkUtilities = new byte[length];
            Array.Copy(data, offset, info.NetworkUtilities, 0, length);
            offset += length;
            return true;
        }

        /// <summary>
        /// Parses the facility length, facilities and user data that end a call set-up packet.
        /// A facility length that runs past the body is an error, never user data.
        /// </summary>
        private static void ParseFacilitiesAndUserData(byte[] data, int offset, X25PacketInfo info)
        {
            if (offset >= data.Length)
            {
                return;
            }

            byte facilitiesLength = data[offset++];
            if (offset + facilitiesLength > data.Length)
            {
                info.ParseError = "facility length " + facilitiesLength + " exceeds the packet";
                return;
            }

            if (facilitiesLength > 0)
            {
                info.Facilities = new byte[facilitiesLength];
                Array.Copy(data, offset, info.Facilities, 0, facilitiesLength);
                offset += facilitiesLength;
            }

            if (offset < data.Length)
            {
                info.CallUserData = new byte[data.Length - offset];
                Array.Copy(data, offset, info.CallUserData, 0, data.Length - offset);
            }
        }

        /// <summary>
        /// Parse CALL ACCEPTED packet
        /// </summary>
        private static void ParseCallAcceptedPacket(byte[] data, X25PacketInfo info)
        {
            // X.25 5.2.3.1: the basic format is the three header octets alone. When anything follows,
            // it starts with the address block (5.2.3.1.2: the address length octet "is only
            // mandatory when the called DTE address field, the calling DTE address field or the
            // facility length field is present" - so if a facility length is present, the address
            // octet is too). Until 2026-09-06 this parser, and the builder, left the address octet
            // out and read the facility length where the address lengths belong; the vector
            // pkt-call-accepted-with-facilities pinned it.
            if (data.Length < 4)
            {
                // X.75 5.4.1: "The network utility field is present in all call request and call connected packets",
                // so an X.75 Call Connected has no three-octet basic format.
                if (info.X75)
                {
                    info.ParseError = "an X.75 call connected packet carries the network utility field (X.75 5.4.1)";
                }

                return;
            }

            int offset = 3;
            byte addressLengths = data[offset++];
            int callingLength = (addressLengths >> 4) & 0x0F;
            int calledLength = addressLengths & 0x0F;
            int totalDigits = calledLength + callingLength;
            int addressBytes = (totalDigits + 1) / 2;

            if (offset + addressBytes > data.Length)
            {
                info.ParseError = "address lengths " + calledLength + "+" + callingLength + " digits exceed the packet";
                return;
            }

            if (totalDigits > 0)
            {
                string digits = ExtractBcdDigits(data, offset, totalDigits);
                info.CalledAddress = digits.Substring(0, calledLength);
                info.CallingAddress = digits.Substring(calledLength, callingLength);
            }

            offset += addressBytes;
            if (info.X75 && !ReadNetworkUtilities(data, ref offset, info))
            {
                return;
            }

            ParseFacilitiesAndUserData(data, offset, info);
        }

        /// <summary>
        /// Parse CLEAR REQUEST packet
        /// </summary>
        private static void ParseClearRequestPacket(byte[] data, X25PacketInfo info)
        {
            // X.25 Figure 5-6 draws the packet octet by octet: the clearing cause is
            // octet 5 and carries no footnote, so it is mandatory. The diagnostic code
            // in octet 6 carries footnote a) - "this field is not mandatory in the basic
            // format of clear request packets (see 5.2.4.1)" - so it is not.
            //
            // The old test was "length < 5, give up quietly", which got both halves
            // wrong. A three-octet clear request, with no cause at all, was accepted as
            // a well-formed one with cause 0 - that is the shared vector
            // mal-clear-request-no-cause, which the C stack rejects and this one did
            // not. And a four-octet clear request, which is legal and says why the call
            // is being cleared, was dropped on the floor with its cause unread.
            if (data.Length < 4)
            {
                info.ParseError = "a clear request needs its clearing cause (X.25 Figure 5-6, octet 5)";
                return;
            }

            info.ClearingCause = data[3];

            if (data.Length < 5)
            {
                // The basic format: a cause and nothing after it. Legal, and complete.
                return;
            }

            info.DiagnosticCode = data[4];

            // Anything after the diagnostic is the extended format, and it is not ambiguous: X.25
            // 5.2.4.2 - "When the extended format is used, the diagnostic code field, the DTE address
            // length fields and the facility length field must be present" - and clear user data is
            // allowed only in the extended format (5.2.4.2.4). So the next octet is the address
            // lengths, then the addresses, the facility length, the facilities, and the rest is clear
            // user data. Until 2026-11-16 this parser guessed ("ambiguous - implementation dependent")
            // and read the address length octet as a facility length.
            ParseExtendedClearTail(data, 5, info, allowUserData: true);
        }

        /// <summary>
        /// Parse the part of an extended clear request, clear indication or DCE clear confirmation that follows the fixed
        /// fields: the address block (X.25 5.2.1), the facility length, the facilities and, in a clear request only, clear
        /// user data.
        /// </summary>
        private static void ParseExtendedClearTail(byte[] data, int offset, X25PacketInfo info, bool allowUserData)
        {
            if (offset >= data.Length)
            {
                return;
            }

            byte addressLengths = data[offset++];
            int callingLength = (addressLengths >> 4) & 0x0F;
            int calledLength = addressLengths & 0x0F;
            int totalDigits = calledLength + callingLength;
            int addressBytes = (totalDigits + 1) / 2;
            if (offset + addressBytes > data.Length)
            {
                info.ParseError = "address lengths " + calledLength + "+" + callingLength + " digits exceed the packet";
                return;
            }

            if (totalDigits > 0)
            {
                string digits = ExtractBcdDigits(data, offset, totalDigits);
                info.CalledAddress = digits.Substring(0, calledLength);
                info.CallingAddress = digits.Substring(calledLength, callingLength);
            }

            offset += addressBytes;

            // X.75 4.2.3.3 (Figure 7): the network utility length and field follow the addresses in an extended Clear
            // Request. Only the Clear Request: X.75's Clear Confirmation is three octets (Figure 8).
            if (info.X75 && allowUserData && !ReadNetworkUtilities(data, ref offset, info))
            {
                return;
            }

            if (offset >= data.Length)
            {
                info.ParseError = "the extended format needs a facility length (X.25 5.2.4.2)";
                return;
            }

            int facilityLength = data[offset++];
            if (offset + facilityLength > data.Length)
            {
                info.ParseError = "facility length " + facilityLength + " exceeds the packet";
                return;
            }

            info.Facilities = new byte[facilityLength];
            Array.Copy(data, offset, info.Facilities, 0, facilityLength);
            offset += facilityLength;

            if (offset < data.Length)
            {
                if (!allowUserData)
                {
                    info.ParseError = "a clear confirmation carries no user data (X.25 Figure 5-7)";
                    return;
                }

                info.ClearUserData = new byte[data.Length - offset];
                Array.Copy(data, offset, info.ClearUserData, 0, data.Length - offset);
            }
        }

        /// <summary>
        /// Parse INTERRUPT packet
        /// </summary>
        private static void ParseInterruptPacket(byte[] data, X25PacketInfo info)
        {
            if (data.Length > 3)
            {
                info.InterruptData = new byte[data.Length - 3];
                Array.Copy(data, 3, info.InterruptData, 0, data.Length - 3);
            }
        }

        /// <summary>
        /// Parse RESET REQUEST packet
        /// </summary>
        private static void ParseResetRequestPacket(byte[] data, X25PacketInfo info)
        {
            if (data.Length >= 4) info.ResetCause = data[3];
            if (data.Length >= 5) info.DiagnosticCode = data[4];
        }

        /// <summary>
        /// Parse RESTART REQUEST packet
        /// </summary>
        private static void ParseRestartRequestPacket(byte[] data, X25PacketInfo info)
        {
            if (data.Length >= 4) info.RestartCause = data[3];
            if (data.Length >= 5) info.DiagnosticCode = data[4];
        }

        /// <summary>
        /// Parse REGISTRATION REQUEST packet
        /// </summary>
        private static void ParseRegistrationRequestPacket(byte[] data, X25PacketInfo info)
        {
            if (data.Length < 4) return;

            int offset = 3; // Skip GFI, LCN, PTI

            // DTE address length
            byte addressLength = data[offset++];

            // DTE address
            if (addressLength > 0 && offset + addressLength <= data.Length)
            {
                info.DTEAddress = ParseAddressBCD(data, offset, addressLength);
                offset += addressLength;
            }

            // Registration parameters length
            if (offset < data.Length)
            {
                byte paramLength = data[offset++];

                if (paramLength > 0 && offset + paramLength <= data.Length)
                {
                    info.RegistrationParameters = new byte[paramLength];
                    Array.Copy(data, offset, info.RegistrationParameters, 0, paramLength);
                }
            }
        }

        /// <summary>
        /// Parse REGISTRATION CONFIRMATION packet
        /// </summary>
        private static void ParseRegistrationConfirmationPacket(byte[] data, X25PacketInfo info)
        {
            if (data.Length >= 4) info.RegistrationCause = data[3];
            if (data.Length >= 5) info.DiagnosticCode = data[4];
        }

        /// <summary>
        /// Parse DIAGNOSTIC packet
        /// </summary>
        private static void ParseDiagnosticPacket(byte[] data, X25PacketInfo info)
        {
            if (data.Length >= 4)
            {
                info.DiagnosticCode = data[3];

                if (data.Length > 4)
                {
                    info.DiagnosticInfo = new byte[data.Length - 4];
                    Array.Copy(data, 4, info.DiagnosticInfo, 0, data.Length - 4);
                }
            }
        }

        /// <summary>
        /// Parse BCD-encoded address
        /// </summary>
        private static string ParseAddressBCD(byte[] data, int offset, int length)
        {
            var address = new StringBuilder();

            for (int i = 0; i < length; i++)
            {
                if (offset + i >= data.Length) break;

                byte b = data[offset + i];
                int high = (b >> 4) & 0x0F;
                int low = b & 0x0F;

                if (high <= 9) address.Append((char)('0' + high));
                if (low <= 9) address.Append((char)('0' + low));
            }

            return address.ToString();
        }

        /// <summary>
        /// Extracts a run of BCD digits from a contiguous nibble stream (high nibble first within each
        /// octet), returning them as a decimal string. Used for the packed called+calling address field.
        /// </summary>
        /// <param name="data">
        /// The packet buffer.
        /// </param>
        /// <param name="offset">
        /// Byte offset where the nibble stream starts.
        /// </param>
        /// <param name="digitCount">
        /// Number of digits (nibbles) to extract.
        /// </param>
        /// <returns>
        /// The extracted digits as a string.
        /// </returns>
        private static string ExtractBcdDigits(byte[] data, int offset, int digitCount)
        {
            var digits = new StringBuilder(digitCount);
            for (int i = 0; i < digitCount; i++)
            {
                int byteIndex = offset + (i / 2);
                if (byteIndex >= data.Length)
                {
                    break;
                }

                int b = data[byteIndex];
                int nibble = (i % 2 == 0) ? (b >> 4) & 0x0F : b & 0x0F;
                digits.Append((char)('0' + nibble));
            }

            return digits.ToString();
        }

        /// <summary>
        /// Get packet type from PTI - same logic as X25Packet.GetPacketType
        /// </summary>
        private static X25PacketType GetPacketType(byte pti)
        {
            // Data packets: LSB = 0
            if ((pti & 0x01) == 0)
            {
                return X25PacketType.Data;
            }

            // Supervisory (Flow Control) packets: Check base type (bits 1-4)
            byte baseType = (byte)(pti & 0x1F);
            switch (baseType)
            {
                case 0x01: return X25PacketType.RR;   // RR with any P(R)
                case 0x05: return X25PacketType.RNR;  // RNR with any P(R)
                case 0x09: return X25PacketType.REJ;  // REJ with any P(R)
            }

            // Fixed PTI values for other packet types
            return pti switch
            {
                0x0B => X25PacketType.CallRequest,
                0x0F => X25PacketType.CallAccepted,
                0x13 => X25PacketType.ClearRequest,
                0x17 => X25PacketType.ClearConfirmation,
                0x1B => X25PacketType.ResetRequest,
                0x1F => X25PacketType.ResetConfirmation,
                0x23 => X25PacketType.Interrupt,
                0x27 => X25PacketType.InterruptConfirmation,
                0xFB => X25PacketType.RestartRequest,
                0xFF => X25PacketType.RestartConfirmation,
                0xF3 => X25PacketType.RegistrationRequest,
                0xF7 => X25PacketType.RegistrationConfirmation,
                0xF1 => X25PacketType.Diagnostic,
                _ => X25PacketType.Unknown
            };
        }
    }

    /// <summary>
    /// Comprehensive X.25 packet information structure
    /// Contains all possible fields from any X.25 packet type
    /// </summary>
    public class X25PacketInfo
    {
        // Header fields
        /// <summary>
        /// Gets or sets the qualifier bit.
        /// </summary>
        public bool QBit { get; set; }
        /// <summary>
        /// Gets or sets the delivery confirmation bit.
        /// </summary>
        public bool DBit { get; set; }
        /// <summary>
        /// Gets or sets whether the packet uses modulo 128 sequence numbering.
        /// </summary>
        public bool Modulo128 { get; set; }
        /// <summary>
        /// Gets or sets the logical channel number.
        /// </summary>
        public ushort LCN { get; set; }
        /// <summary>
        /// Gets or sets the packet type.
        /// </summary>
        public X25PacketType PacketType { get; set; }
        /// <summary>
        /// Gets or sets the raw packet type identifier octet.
        /// </summary>
        public byte RawPTI { get; set; }

        // Data packet fields
        /// <summary>
        /// Gets or sets the send sequence number P(S) of a data packet.
        /// </summary>
        public byte PS { get; set; }
        /// <summary>
        /// Gets or sets the receive sequence number P(R).
        /// </summary>
        public byte PR { get; set; }
        /// <summary>
        /// Gets or sets the more data bit of a data packet.
        /// </summary>
        public bool MBit { get; set; }
        /// <summary>
        /// Gets or sets the user data of a data packet.
        /// </summary>
        public byte[] UserData { get; set; } = Array.Empty<byte>();

        // Call establishment fields
        /// <summary>
        /// Gets or sets the called address of a call packet.
        /// </summary>
        public string CalledAddress { get; set; } = "";
        /// <summary>
        /// Gets or sets the calling address of a call packet.
        /// </summary>
        public string CallingAddress { get; set; } = "";
        /// <summary>
        /// Gets or sets the facilities bytes of a call packet.
        /// </summary>
        public byte[] Facilities { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// True when the packet was parsed as X.75 (between signalling terminals).
        /// </summary>
        public bool X75 { get; set; }

        /// <summary>
        /// The X.75 network utility field, without its length octet (X.75 4.2.1.5); empty for an X.25 packet. Decode it
        /// with <see cref="X75Utilities.TryDecode"/>.
        /// </summary>
        public byte[] NetworkUtilities { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// Null when the packet's fields fitted its body. Otherwise says what did not - a facility
        /// length or an address length running past the end - so the engine can reject the packet
        /// (X.25 Annex E 69, "Invalid facility length"; 67/68 for the addresses) instead of treating
        /// the leftover octets as call user data, which is what this parser did until 2026-09-06.
        /// </summary>
        public string? ParseError { get; set; }
        /// <summary>
        /// Gets or sets the call user data of a call packet.
        /// </summary>
        public byte[] CallUserData { get; set; } = Array.Empty<byte>();

        // Clearing fields
        /// <summary>
        /// Gets or sets the cause code of a clear packet.
        /// </summary>
        public byte ClearingCause { get; set; }
        /// <summary>
        /// Gets or sets the user data of a clear packet.
        /// </summary>
        public byte[] ClearUserData { get; set; } = Array.Empty<byte>();

        // Reset fields
        /// <summary>
        /// Gets or sets the cause code of a reset packet.
        /// </summary>
        public byte ResetCause { get; set; }

        // Restart fields
        /// <summary>
        /// Gets or sets the cause code of a restart packet.
        /// </summary>
        public byte RestartCause { get; set; }

        // Interrupt fields
        /// <summary>
        /// Gets or sets the user data of an interrupt packet.
        /// </summary>
        public byte[] InterruptData { get; set; } = Array.Empty<byte>();

        // Registration fields
        /// <summary>
        /// Gets or sets the DTE address of a registration packet.
        /// </summary>
        public string DTEAddress { get; set; } = "";
        /// <summary>
        /// Gets or sets the cause code of a registration packet.
        /// </summary>
        public byte RegistrationCause { get; set; }
        /// <summary>
        /// Gets or sets the parameter bytes of a registration packet.
        /// </summary>
        public byte[] RegistrationParameters { get; set; } = Array.Empty<byte>();

        // Diagnostic fields
        /// <summary>
        /// Gets or sets the diagnostic code of a clear, reset, restart, registration or diagnostic packet.
        /// </summary>
        public byte DiagnosticCode { get; set; }
        /// <summary>
        /// Gets or sets the diagnostic information bytes of a diagnostic packet.
        /// </summary>
        public byte[] DiagnosticInfo { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// Get packet type name with alternative names
        /// </summary>
        public string GetPacketTypeName()
        {
            return PacketType switch
            {
                X25PacketType.CallRequest => "Call Request (Call, Incoming Call)",
                X25PacketType.CallAccepted => "Call Accepted (Call Confirm, Call Connected)",
                X25PacketType.ClearRequest => "Clear Request (Clear, Clear Indication)",
                X25PacketType.ClearConfirmation => "Clear Confirmation (DTE/DCE Clear Confirmation)",
                X25PacketType.Data => "Data (DTE Data, DCE Data)",
                X25PacketType.RR => "RR (DTE RR, DCE RR)",
                X25PacketType.RNR => "RNR (DTE RNR, DCE RNR)",
                X25PacketType.REJ => "REJ (Reject, DTE REJ)",
                X25PacketType.Interrupt => "Interrupt (DTE Interrupt, DCE Interrupt)",
                X25PacketType.InterruptConfirmation => "Interrupt Confirmation (DTE/DCE Interrupt Confirmation)",
                X25PacketType.ResetRequest => "Reset Request (Reset, Reset Indication)",
                X25PacketType.ResetConfirmation => "Reset Confirmation (DTE/DCE Reset Confirmation)",
                X25PacketType.RestartRequest => "Restart Request (Restart, Restart Indication)",
                X25PacketType.RestartConfirmation => "Restart Confirmation (DTE/DCE Restart Confirmation)",
                X25PacketType.RegistrationRequest => "Registration Request",
                X25PacketType.RegistrationConfirmation => "Registration Confirmation",
                X25PacketType.Diagnostic => "Diagnostic",
                _ => "Unknown"
            };
        }

        /// <summary>
        /// Get detailed packet information as string
        /// </summary>
        public override string ToString()
        {
            var sb = new StringBuilder();
            sb.AppendLine($"X.25 Packet: {GetPacketTypeName()}");
            sb.AppendLine($"LCN: {LCN}, PTI: 0x{RawPTI:X2}");
            sb.AppendLine($"Q-bit: {QBit}, D-bit: {DBit}, Modulo: {(Modulo128 ? "128" : "8")}");

            if (PacketType == X25PacketType.Data)
            {
                sb.AppendLine($"P(S): {PS}, P(R): {PR}, M-bit: {MBit}");
                sb.AppendLine($"User Data: {UserData.Length} bytes");
            }
            else if (PacketType == X25PacketType.RR || PacketType == X25PacketType.RNR || PacketType == X25PacketType.REJ)
            {
                sb.AppendLine($"P(R): {PR}");
            }
            else if (PacketType == X25PacketType.CallRequest)
            {
                sb.AppendLine($"Called: {CalledAddress}, Calling: {CallingAddress}");
                sb.AppendLine($"Facilities: {Facilities.Length} bytes, CUD: {CallUserData.Length} bytes");
            }

            return sb.ToString();
        }
    }
}