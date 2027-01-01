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
    /// A table of Huffman codes, made from the length of each code. The methods of .lha and .lzx archives use the same kind.
    /// </summary>
    /// <remarks>
    /// Codes of one length are numbers that follow each other, in the order of what they stand for. The first is twice the one
    /// after the last shorter code.
    /// </remarks>
    internal readonly struct CodeTable
    {
        /// <summary>
        /// The most bits a code has in .lha, .lzx and .zip archives.
        /// </summary>
        internal const int LongestCode = 16;

        /// <summary>
        /// The most bits a code can have here. The codes of .dms floppies can be longer than those of the archives.
        /// </summary>
        internal const int MostBits = 24;

        private readonly int[]? _counts;
        private readonly ushort[]? _symbols;
        private readonly int _only;

        /// <summary>
        /// Makes a table.
        /// </summary>
        /// <param name="lengths">
        /// The length of the code of each symbol, up to <see cref="MostBits"/>; 0 when it has none.
        /// </param>
        /// <exception cref="InvalidDataException">
        /// Thrown when there are more codes than there is room for.
        /// </exception>
        internal CodeTable(ReadOnlySpan<byte> lengths)
        {
            _only = 0;
            _counts = new int[MostBits + 1];
            for (int i = 0; i < lengths.Length; i++)
            {
                _counts[lengths[i]]++;
            }

            int room = 1;
            int[] next = new int[MostBits + 2];
            for (int length = 1; length <= MostBits; length++)
            {
                room = (room << 1) - _counts[length];
                next[length + 1] = next[length] + _counts[length];
                if (room < 0)
                {
                    throw PackedBits.Damaged();
                }
            }

            _symbols = new ushort[lengths.Length];
            for (int i = 0; i < lengths.Length; i++)
            {
                if (lengths[i] != 0)
                {
                    _symbols[next[lengths[i]]++] = (ushort)i;
                }
            }
        }

        /// <summary>
        /// Makes a table that always gives the same symbol and takes no bits.
        /// </summary>
        /// <param name="only">
        /// The symbol.
        /// </param>
        internal CodeTable(int only)
        {
            _only = only;
            _counts = null;
            _symbols = null;
        }

        /// <summary>
        /// Finds the code that a row of bits starts with.
        /// </summary>
        /// <param name="ahead">
        /// <see cref="MostBits"/> bits, the first one highest.
        /// </param>
        /// <param name="length">
        /// Gets how many of them are the code.
        /// </param>
        /// <returns>
        /// What the code stands for.
        /// </returns>
        /// <exception cref="InvalidDataException">
        /// Thrown when no code is like that.
        /// </exception>
        internal int Find(int ahead, out int length)
        {
            length = 0;
            if (_counts == null || _symbols == null)
            {
                return _only;
            }

            int first = 0;
            int index = 0;
            for (length = 1; length <= MostBits; length++)
            {
                int count = _counts[length];
                int place = (ahead >> (MostBits - length)) - first;
                if (place < count)
                {
                    return _symbols[index + place];
                }

                index += count;
                first = (first + count) << 1;
            }

            throw PackedBits.Damaged();
        }
    }
}
