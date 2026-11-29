//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;

namespace RetroIO.Protocols.Xmsg.Fa
{
    /// <summary>
    /// Builds the 62-byte block a directory-walk request carries, as a client.
    /// </summary>
    /// <remarks>
    /// <para><b>Where it sits</b></para>
    /// <para>
    /// In a directory-walk request the block follows the escaped constructed tag:
    /// </para>
    /// <code>
    /// ... F2 0002 8C 80 46 | B0 3E block(62) | A2 0000 | A2 cursor | F2 00FF
    /// </code>
    /// <para><b>What a real SINTRAN puts in it - measured 2026-11-29 on D100 (SINTRAN K)</b></para>
    /// <para>
    /// D100 was the client, listing files on a RetroIO node with LIST-FILES and FILE-STAT. The 62
    /// bytes are a SINTRAN buffer that is never cleared between commands. Each command writes only
    /// the front of it:
    /// </para>
    ///  - at offset 0, the directory and file part as typed, without the system prefix, ended by
    ///    the SINTRAN terminator 0x27, for example <c>(SYSTEM)'</c> or <c>(SYSTEM)ABC:DATA'</c>.
    ///    Call its length n, the terminator counted;
    ///  - at offset n, a copy of the last 7 bytes of that same string;
    ///  - the rest is whatever an earlier command, or memory from before, left there.
    /// <para>
    /// The block is the same in every request of one walk. The user inside it is the REMOTE user,
    /// the one whose files are listed, not the user the client is logged in as.
    /// </para>
    /// <para><b>What this client sends</b></para>
    /// <para>
    /// The string, then the 7-byte copy, the same as SINTRAN. The left-over part is ZERO here.
    /// That is a choice, not a copy of the machine: a real client sends stale memory there, and
    /// zero is the one value that says "nothing" without pretending to be anybody's leftovers.
    /// A server reads the string up to its first 0x27 and nothing past it (the RetroIO server does
    /// exactly that, see <see cref="FaListFilesCodec.TryReadRequestedFileName"/>), so the tail is
    /// never read. Zero fill was checked against D100 as a server on 2026-11-29; see the live
    /// COSMOS file source tests.
    /// </para>
    /// <para><b>Still unknown</b></para>
    /// <para>
    /// Why the copy is 7 bytes, and which SINTRAN routine makes it. For a string shorter than 7
    /// bytes there is no measurement, so this refuses one rather than guess: every string has at
    /// least the parentheses, a user name and the terminator, which is at least 4, and the
    /// shortest user name measured gives 9.
    /// </para>
    /// </remarks>
    public static class FaListSpecBlock
    {
        /// <summary>
        /// How many bytes from the end of the string are copied behind it.
        /// </summary>
        public const int CopyLength = 7;

        /// <summary>
        /// Builds the block for a directory and file part such as <c>(SYSTEM)</c> or
        /// <c>(SYSTEM)ABC:DATA</c>.
        /// </summary>
        /// <param name="directoryAndFile">
        /// The part as SINTRAN would have it typed, without the system prefix and without the
        /// terminator, which is added here.
        /// </param>
        /// <returns>
        /// The <see cref="FaListFilesCodec.SpecBlockLength"/> bytes.
        /// </returns>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="directoryAndFile"/> is null.
        /// </exception>
        /// <exception cref="ArgumentException">
        /// Thrown when the text holds a terminator or a character outside printable ASCII, when the
        /// string with its terminator is shorter than the 7-byte copy, or when the string and its
        /// copy do not fit in the 62 bytes.
        /// </exception>
        public static byte[] Build(string directoryAndFile)
        {
            ArgumentNullException.ThrowIfNull(directoryAndFile);

            int n = directoryAndFile.Length + 1;
            if (n < CopyLength)
            {
                throw new ArgumentException(
                    "'" + directoryAndFile + "' is shorter than the 7-byte copy that follows it; no such block has been measured.",
                    nameof(directoryAndFile));
            }

            if (n + CopyLength > FaListFilesCodec.SpecBlockLength)
            {
                throw new ArgumentException(
                    "'" + directoryAndFile + "' and its 7-byte copy do not fit in the "
                        + FaListFilesCodec.SpecBlockLength + "-byte block.",
                    nameof(directoryAndFile));
            }

            byte[] block = new byte[FaListFilesCodec.SpecBlockLength];
            for (int i = 0; i < directoryAndFile.Length; i++)
            {
                char c = directoryAndFile[i];
                if (c < 0x20 || c > 0x7E || c == (char)FaListFilesCodec.SintranNameTerminator)
                {
                    throw new ArgumentException(
                        "'" + directoryAndFile + "' holds a character SINTRAN cannot carry here.",
                        nameof(directoryAndFile));
                }

                block[i] = (byte)c;
            }

            block[n - 1] = FaListFilesCodec.SintranNameTerminator;

            // The copy of the last 7 bytes of the string, terminator included, right behind it.
            for (int i = 0; i < CopyLength; i++)
            {
                block[n + i] = block[n - CopyLength + i];
            }

            // Bytes n + 7 to 61 stay zero: see the remarks, a server never reads them.
            return block;
        }
    }
}
