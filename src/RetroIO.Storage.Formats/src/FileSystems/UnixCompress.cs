//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.IO;

namespace RetroIO.Storage.Formats.FileSystems
{
    /// <summary>
    /// Unpacks data that the Unix program <c>compress</c> packed (.Z files).
    /// </summary>
    /// <remarks>
    /// The format, from compress.c of ncompress (github.com/vapier/ncompress): 1Fh 9Dh, a byte with the longest code in bits 0 to 4
    /// and 80h when the table can be cleared, then the codes, lowest bit first, 9 bits long and longer as the table grows. The
    /// program writes eight codes at a time, so when the length changes the rest of such a group is skipped.
    /// </remarks>
    internal static class UnixCompress
    {
        private const int HeaderSize = 3;
        private const int ShortestCode = 9;
        private const int LongestCode = 16;
        private const int ClearCode = 256;

        /// <summary>
        /// Says whether data is packed this way.
        /// </summary>
        /// <param name="data">
        /// The start of the data.
        /// </param>
        /// <returns>
        /// <see langword="true"/> when it has the mark and a length that is possible.
        /// </returns>
        internal static bool IsPacked(ReadOnlySpan<byte> data)
        {
            return data.Length >= HeaderSize && data[0] == 0x1F && data[1] == 0x9D && (data[2] & 0x1F) is >= ShortestCode and <= LongestCode;
        }

        /// <summary>
        /// Unpacks data.
        /// </summary>
        /// <param name="packed">
        /// The data, or the start of it.
        /// </param>
        /// <param name="output">
        /// Gets the unpacked bytes, up to a damaged place.
        /// </param>
        /// <returns>
        /// <see langword="true"/> when no damage was found.
        /// </returns>
        internal static bool Unpack(ReadOnlySpan<byte> packed, Stream output)
        {
            int longest = packed[2] & 0x1F;
            bool canClear = (packed[2] & 0x80) != 0;
            int most = 1 << longest;
            ushort[] before = new ushort[most];
            byte[] last = new byte[most];
            byte[] text = new byte[most];
            int bits = ShortestCode;
            int free = canClear ? ClearCode + 1 : ClearCode;
            int previous = -1;
            byte first = 0;
            long at = HeaderSize * 8L;
            long groupStart = at;
            long end = packed.Length * 8L;
            while (at + bits <= end)
            {
                int place = (int)(at >> 3);
                int three = packed[place] | (place + 1 < packed.Length ? packed[place + 1] << 8 : 0) | (place + 2 < packed.Length ? packed[place + 2] << 16 : 0);
                int code = (three >> (int)(at & 7)) & ((1 << bits) - 1);
                at += bits;
                if (code == ClearCode && canClear)
                {
                    // The entry that is made after a clear is never used by the program, so the count starts one lower.
                    free = ClearCode;
                    at = NextGroup(at, groupStart, bits);
                    groupStart = at;
                    bits = ShortestCode;
                    previous = -1;
                    continue;
                }

                if (previous < 0 ? code >= ClearCode : code > free || (code == free && free == most))
                {
                    return false;
                }

                // A code that is not in the table yet is the last text with its own first byte after it.
                int count = 0;
                int walk = code;
                if (previous >= 0 && code == free)
                {
                    text[count++] = first;
                    walk = previous;
                }

                while (walk >= ClearCode)
                {
                    text[count++] = last[walk];
                    walk = before[walk];
                }

                first = (byte)walk;
                text[count++] = first;
                Array.Reverse(text, 0, count);
                output.Write(text, 0, count);
                if (free < most && (previous >= 0 || (canClear && free == ClearCode)))
                {
                    if (previous >= 0)
                    {
                        before[free] = (ushort)previous;
                        last[free] = first;
                    }

                    free++;
                }

                previous = code;
                if (free == 1 << bits && bits < longest)
                {
                    at = NextGroup(at, groupStart, bits);
                    groupStart = at;
                    bits++;
                }
            }

            return true;
        }

        private static long NextGroup(long at, long start, int bits)
        {
            long group = 8L * bits;
            return start + (at - start + group - 1) / group * group;
        }
    }
}
