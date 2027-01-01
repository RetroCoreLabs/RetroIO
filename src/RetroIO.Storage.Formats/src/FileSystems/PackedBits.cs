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
    /// Reads packed data bit by bit, from the highest bit of each byte down.
    /// </summary>
    internal ref struct PackedBits
    {
        private readonly ReadOnlySpan<byte> _packed;
        private long _at;

        internal PackedBits(ReadOnlySpan<byte> packed)
        {
            _packed = packed;
            _at = 0;
        }

        /// <summary>
        /// Makes the error for data that cannot be right.
        /// </summary>
        /// <returns>
        /// The error.
        /// </returns>
        internal static InvalidDataException Damaged() => new InvalidDataException("the packed data is damaged");

        /// <summary>
        /// Reads a number, its highest bit first.
        /// </summary>
        /// <param name="count">
        /// How many bits it has, 0 to 16.
        /// </param>
        /// <returns>
        /// The number.
        /// </returns>
        /// <exception cref="InvalidDataException">
        /// Thrown when the data ends before it.
        /// </exception>
        internal int Bits(int count)
        {
            int value = Ahead() >> (CodeTable.MostBits - count);
            Skip(count);
            return value;
        }

        /// <summary>
        /// Reads a number, its lowest bit first.
        /// </summary>
        /// <param name="count">
        /// How many bits it has, 0 to 16.
        /// </param>
        /// <returns>
        /// The number.
        /// </returns>
        /// <exception cref="InvalidDataException">
        /// Thrown when the data ends before it.
        /// </exception>
        internal int BitsLowFirst(int count)
        {
            int turned = Bits(count);
            int value = 0;
            for (int i = 0; i < count; i++)
            {
                value = value << 1 | (turned >> i & 1);
            }

            return value;
        }

        /// <summary>
        /// Reads what the next code stands for.
        /// </summary>
        /// <param name="table">
        /// The codes.
        /// </param>
        /// <returns>
        /// What it stands for.
        /// </returns>
        /// <exception cref="InvalidDataException">
        /// Thrown when there is no such code, or the data ends before it.
        /// </exception>
        internal int Next(CodeTable table)
        {
            int symbol = table.Find(Ahead(), out int length);
            Skip(length);
            return symbol;
        }

        // The next bits, as many as the longest code. After the end of the data they are zeros; Skip refuses to use those.
        private readonly int Ahead()
        {
            int first = (int)(_at >> 3);
            uint four = (uint)(ByteAt(first) << 24 | ByteAt(first + 1) << 16 | ByteAt(first + 2) << 8 | ByteAt(first + 3));
            return (int)(four << (int)(_at & 7) >> (32 - CodeTable.MostBits));
        }

        private readonly int ByteAt(int at) => at < _packed.Length ? _packed[at] : 0;

        private void Skip(int count)
        {
            _at += count;
            if (_at > (long)_packed.Length << 3)
            {
                throw Damaged();
            }
        }
    }
}
