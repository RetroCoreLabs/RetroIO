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
    /// Four bytes of SNA sense data, as carried in a negative response, an EXR or after the RH when
    /// the sense data indicator is set (GA27-3136-5 chapter 8, "Sense Codes").
    /// </summary>
    /// <remarks>
    /// <para>Byte 0 is the category, byte 1 the modifier, bytes 2-3 sense-code specific information
    /// (often zero). The categories are: X'00' user sense data only, X'08' request reject, X'10' request
    /// error, X'20' state error, X'40' request header usage error and X'80' path error.</para>
    /// <para>Only the category-and-modifier titles are named here, not the long descriptions. The
    /// table holds every code listed on pages 8-3 to 8-27 (codes the manual marks reserved are left
    /// out), and an unknown modifier is shown by number.</para>
    /// </remarks>
    public readonly struct SnaSense
    {
        private static readonly ushort[] Codes =
        {
            0x0801, 0x0802, 0x0803, 0x0804, 0x0805, 0x0806, 0x0807, 0x0808, 0x0809, 0x080A, 0x080B, 0x080C,
            0x080D, 0x080E, 0x080F, 0x0810, 0x0811, 0x0812, 0x0813, 0x0814, 0x0815, 0x0816, 0x0817, 0x0818,
            0x0819, 0x081A, 0x081B, 0x081C, 0x081D, 0x081E, 0x0820, 0x0821, 0x0822, 0x0823, 0x0824, 0x0825,
            0x0826, 0x0827, 0x0828, 0x0829, 0x082A, 0x082B, 0x082C, 0x082D, 0x082E, 0x082F, 0x0831, 0x0832,
            0x0833, 0x0834, 0x0835, 0x0836, 0x0837, 0x0839, 0x083A, 0x083B, 0x083C, 0x083F, 0x0840, 0x0842,
            0x0843, 0x0844, 0x0845, 0x0846, 0x0847, 0x0848, 0x084A, 0x084B, 0x084C, 0x084D, 0x084E, 0x0850,
            0x0851, 0x0852, 0x0853, 0x0856, 0x0857, 0x0859, 0x0860, 0x0861, 0x0862, 0x0863, 0x0864, 0x0865,
            0x0866, 0x0867, 0x0868, 0x0869, 0x0871, 0x0872, 0x0873, 0x0874, 0x0875, 0x0876, 0x0878, 0x0879,
            0x087A, 0x1001, 0x1002, 0x1003, 0x1005, 0x1007, 0x1008, 0x1009, 0x2001, 0x2002, 0x2003, 0x2004,
            0x2005, 0x2006, 0x2007, 0x2008, 0x2009, 0x200A, 0x200B, 0x200C, 0x200D, 0x4001, 0x4003, 0x4004,
            0x4005, 0x4006, 0x4007, 0x4008, 0x4009, 0x400A, 0x400B, 0x400C, 0x400D, 0x400F, 0x4010, 0x4011,
            0x4012, 0x4013, 0x4014, 0x4015, 0x4016, 0x4017, 0x8001, 0x8002, 0x8003, 0x8004, 0x8005, 0x8006,
            0x8007, 0x8008, 0x8009, 0x800A, 0x800B, 0x800C, 0x800D, 0x800E, 0x800F, 0x8010, 0x8011, 0x8012,
            0x8013,
        };

        private static readonly string[] Titles =
        {
            "resource not available",
            "intervention required",
            "missing password",
            "invalid password",
            "session limit exceeded",
            "resource unknown",
            "resource not available--LUSTAT forthcoming",
            "invalid contents ID",
            "mode inconsistency",
            "permission rejected",
            "bracket race error",
            "procedure not supported",
            "NAU contention",
            "NAU not authorized",
            "end user not authorized",
            "missing requester ID",
            "break",
            "insufficient resource",
            "bracket bid reject--no RTR forthcoming",
            "bracket bid reject--RTR forthcoming",
            "function active",
            "function inactive",
            "link inactive",
            "link procedure in process",
            "RTR not required",
            "request sequence error",
            "receiver in transmit mode",
            "request not executable",
            "invalid station/SSCP ID",
            "session reference error",
            "control vector error",
            "invalid session parameters",
            "link procedure failure",
            "unknown control vector",
            "unit of work aborted",
            "component not available",
            "FM function not supported",
            "intermittent error--retry requested",
            "reply not allowed",
            "change direction required",
            "presentation space alteration",
            "presentation space integrity lost",
            "resource-sharing limit reached",
            "LU busy",
            "intervention required at LU subsidiary device",
            "request not executable because of LU subsidiary device",
            "LU component disconnected",
            "invalid count field",
            "invalid parameter (with pointer and complemented byte)",
            "RPO not initiated",
            "invalid parameter (with pointer only)",
            "PLU/SLU specification mismatch",
            "queuing limit exceeded",
            "LU-LU or SSCP-LU session being taken down",
            "LU not enabled",
            "invalid PCID",
            "dequeue retry unsuccessful--removed from queue",
            "terminate contention",
            "procedure invalid for resource",
            "SSCP-SSCP session not active",
            "required FMD synchronization not supplied",
            "initiation dequeue contention",
            "permission rejected--SSCP will be notified",
            "ERP message forthcoming",
            "restart mismatch",
            "cryptography function inoperative",
            "presentation space alteration",
            "requested resources not available",
            "permanent insufficient resource",
            "invalid session parameters--BF",
            "invalid session parameters--PRI",
            "link-level operation cannot be performed",
            "session busy",
            "session with larger activation request sequence identifier already active",
            "TERMINATE(Cleanup) required",
            "SSCP-SSCP session lost",
            "SSCP-LU session not active",
            "REQECHO data length error",
            "function not supported--continue session",
            "invalid COS name",
            "medium presentation space recovery",
            "referenced local character set identifier (LCID) not found",
            "function abort",
            "function abort",
            "function abort",
            "sync event response",
            "no panels loaded",
            "panel not loaded",
            "read partition state error",
            "orderly deactivation refused",
            "virtual route not defined",
            "ER not in a valid state",
            "incorrect or undefined explicit route requested",
            "nonreversible explicit route requested",
            "insufficient storage",
            "storage medium error",
            "format processing error",
            "RU data error",
            "RU length error",
            "function not supported",
            "parameter error",
            "category not supported",
            "invalid FM header",
            "format group not selected",
            "sequence number",
            "chaining",
            "bracket",
            "direction",
            "data traffic reset",
            "data traffic quiesced",
            "data traffic not reset",
            "no begin bracket",
            "session control protocol violation",
            "immediate request mode error",
            "queued response error",
            "ERP sync event error",
            "response owed before sending request",
            "invalid SC or NC RH",
            "BB not allowed",
            "EB not allowed",
            "incomplete RH",
            "exception response not allowed",
            "definite response not allowed",
            "pacing not supported",
            "CD not allowed",
            "no-response not allowed",
            "chaining not supported",
            "brackets not supported",
            "CD not supported",
            "incorrect use of format indicator",
            "alternate code not supported",
            "incorrect specification of RU category",
            "incorrect specification of request code",
            "incorrect specification of (SDI, RTI)",
            "incorrect use of (DR1I, DR2I, ERI)",
            "incorrect use of QRI",
            "incorrect use of EDI",
            "incorrect use of PDI",
            "intermediate node failure",
            "link failure",
            "NAU inoperative",
            "unrecognized destination address",
            "no session",
            "invalid FID",
            "segmenting error",
            "PU not active",
            "LU not active",
            "too-long PIU",
            "incomplete TH",
            "DCF error",
            "lost contact",
            "unrecognized origin",
            "invalid address combination",
            "segmented RU length error",
            "ER inoperative or undefined",
            "subarea PU not active or invalid virtual route",
            "COS not available",
        };

        /// <summary>
        /// Makes sense data from its four bytes, read big-endian.
        /// </summary>
        /// <param name="value">
        /// The four bytes as one big-endian number.
        /// </param>
        public SnaSense(uint value)
        {
            Value = value;
        }

        /// <summary>
        /// Gets the four bytes as one big-endian number.
        /// </summary>
        public uint Value { get; }

        /// <summary>
        /// Gets byte 0, the category.
        /// </summary>
        public byte Category => (byte)(Value >> 24);

        /// <summary>
        /// Gets byte 1, the modifier.
        /// </summary>
        public byte Modifier => (byte)(Value >> 16);

        /// <summary>
        /// Gets bytes 2-3, the sense-code specific information.
        /// </summary>
        public ushort SpecificInformation => (ushort)Value;

        /// <summary>
        /// Gets the category and modifier together, as the manual writes a sense code (for example X'0801').
        /// </summary>
        public ushort Code => (ushort)(Value >> 16);

        /// <summary>
        /// Reads sense data from the front of an RU.
        /// </summary>
        /// <param name="bytes">
        /// At least four bytes.
        /// </param>
        /// <param name="sense">
        /// The sense data.
        /// </param>
        /// <returns>
        /// False when fewer than four bytes are given.
        /// </returns>
        public static bool TryDecode(ReadOnlySpan<byte> bytes, out SnaSense sense)
        {
            if (bytes.Length < 4)
            {
                sense = default;
                return false;
            }

            sense = new SnaSense(BinaryPrimitives.ReadUInt32BigEndian(bytes));
            return true;
        }

        /// <summary>
        /// Names a category byte.
        /// </summary>
        /// <param name="category">
        /// Byte 0 of the sense data.
        /// </param>
        /// <returns>
        /// The category name, or "unknown category".
        /// </returns>
        public static string CategoryName(byte category) => category switch
        {
            0x00 => "user sense data only",
            0x08 => "request reject",
            0x10 => "request error",
            0x20 => "state error",
            0x40 => "request header usage error",
            0x80 => "path error",
            _ => "unknown category",
        };

        /// <summary>
        /// Names a category-and-modifier sense code.
        /// </summary>
        /// <param name="code">
        /// For example 0x0801.
        /// </param>
        /// <param name="title">
        /// The title from the manual's list.
        /// </param>
        /// <returns>
        /// False when the code is not in the table.
        /// </returns>
        public static bool TryGetTitle(ushort code, out string title)
        {
            for (int i = 0; i < Codes.Length; i++)
            {
                if (Codes[i] == code)
                {
                    title = Titles[i];
                    return true;
                }
            }

            title = string.Empty;
            return false;
        }

        /// <summary>
        /// The sense data in plain words.
        /// </summary>
        /// <returns>
        /// For example "X'08010000' request reject: resource not available".
        /// </returns>
        public override string ToString()
        {
            StringBuilder text = new StringBuilder(80);
            text.Append("X'").Append(Value.ToString("X8")).Append("' ").Append(CategoryName(Category));
            if (Category == 0x00)
            {
                text.Append(" (user sense data X'").Append(SpecificInformation.ToString("X4")).Append("')");
            }
            else if (TryGetTitle(Code, out string title))
            {
                text.Append(": ").Append(title);
            }
            else
            {
                text.Append(": modifier X'").Append(Modifier.ToString("X2")).Append("' not in the table");
            }

            return text.ToString();
        }
    }
}
