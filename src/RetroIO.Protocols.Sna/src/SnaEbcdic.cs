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
    /// Turns the EBCDIC names in SNA fields (LU names, load module names) into text.
    /// </summary>
    /// <remarks>
    /// SNA names use only the letters, digits, the space and the national characters $, # and @
    /// (code page 037 values). Anything else is shown as a dot, so a name that is not text is still
    /// readable as such. This is not a general EBCDIC converter.
    /// </remarks>
    public static class SnaEbcdic
    {
        /// <summary>
        /// Decodes an EBCDIC name.
        /// </summary>
        /// <param name="bytes">
        /// The name bytes.
        /// </param>
        /// <returns>
        /// The text, trailing spaces removed.
        /// </returns>
        public static string Decode(ReadOnlySpan<byte> bytes)
        {
            StringBuilder text = new StringBuilder(bytes.Length);
            for (int i = 0; i < bytes.Length; i++)
            {
                text.Append(ToChar(bytes[i]));
            }

            return text.ToString().TrimEnd(' ');
        }

        /// <summary>
        /// Decodes one EBCDIC byte of a name.
        /// </summary>
        /// <param name="value">
        /// The byte.
        /// </param>
        /// <returns>
        /// The character, or '.' when it is not a name character.
        /// </returns>
        public static char ToChar(byte value)
        {
            if (value >= 0xC1 && value <= 0xC9) return (char)('A' + (value - 0xC1));
            if (value >= 0xD1 && value <= 0xD9) return (char)('J' + (value - 0xD1));
            if (value >= 0xE2 && value <= 0xE9) return (char)('S' + (value - 0xE2));
            if (value >= 0x81 && value <= 0x89) return (char)('a' + (value - 0x81));
            if (value >= 0x91 && value <= 0x99) return (char)('j' + (value - 0x91));
            if (value >= 0xA2 && value <= 0xA9) return (char)('s' + (value - 0xA2));
            if (value >= 0xF0 && value <= 0xF9) return (char)('0' + (value - 0xF0));
            return value switch
            {
                0x40 => ' ',
                0x4B => '.',
                0x5B => '$',
                0x60 => '-',
                0x7B => '#',
                0x7C => '@',
                _ => '.',
            };
        }
    }
}
