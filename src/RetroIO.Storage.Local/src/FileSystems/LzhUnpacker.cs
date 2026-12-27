//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.IO;

namespace RetroIO.Storage.Local.FileSystems
{
    /// <summary>
    /// Unpacks a file of an .lha archive: the methods lh4, lh5, lh6 and lh7, which differ only in how far back a copy can reach.
    /// </summary>
    /// <remarks>
    /// The format was read from the source of lhasa (github.com/fragglet/lhasa, lib/lh_new_decoder.c). The data is made of blocks.
    /// A block starts with how many commands are in it and three code tables; a command is a byte, or a copy of 3 to 256 bytes that
    /// came before. Bits are read from the highest down.
    /// </remarks>
    internal ref struct LzhUnpacker
    {
        private const int Commands = 510;
        private const int CommandCountBits = 9;
        private const int LengthCodes = 19;
        private const int LengthCountBits = 5;
        private const int LongestCode = 16;
        private const int ShortestCopy = 3;

        private readonly ReadOnlySpan<byte> _packed;
        private int _at;

        private LzhUnpacker(ReadOnlySpan<byte> packed)
        {
            _packed = packed;
            _at = 0;
        }

        /// <summary>
        /// Unpacks a file.
        /// </summary>
        /// <param name="packed">
        /// The packed data.
        /// </param>
        /// <param name="size">
        /// The length of the file.
        /// </param>
        /// <param name="method">
        /// The digit of the method, 4 to 7.
        /// </param>
        /// <returns>
        /// The file.
        /// </returns>
        /// <exception cref="InvalidDataException">
        /// Thrown when the data is damaged.
        /// </exception>
        internal static byte[] Unpack(ReadOnlySpan<byte> packed, int size, char method)
        {
            return new LzhUnpacker(packed).Run(size, method is '4' or '5' ? 4 : 5);
        }

        private byte[] Run(int size, int distanceCountBits)
        {
            byte[] data = new byte[size];
            Code commands = default;
            Code distances = default;
            int left = 0;
            int at = 0;
            while (at < size)
            {
                if (left == 0)
                {
                    left = Bits(16);
                    commands = ReadCommandCode(ReadLengths(LengthCountBits, LengthCodes, hasGap: true));
                    distances = ReadLengths(distanceCountBits, (1 << distanceCountBits) - 1, hasGap: false);
                    if (left == 0)
                    {
                        throw Damaged();
                    }
                }

                left--;
                int command = Next(commands);
                if (command < 256)
                {
                    data[at++] = (byte)command;
                    continue;
                }

                int bits = Next(distances);
                int distance = bits < 2 ? bits : (1 << (bits - 1)) + Bits(bits - 1);
                for (int count = command - 256 + ShortestCopy; count > 0 && at < size; count--, at++)
                {
                    // What is before the start of the file counts as spaces.
                    data[at] = distance < at ? data[at - distance - 1] : (byte)' ';
                }
            }

            return data;
        }

        // The lengths of the codes of a table, 3 bits each, and one more for each 1 after a 7. In the table for the lengths of
        // the command codes, two bits after the third length say how many lengths of 0 follow.
        private Code ReadLengths(int countBits, int most, bool hasGap)
        {
            int count = Bits(countBits);
            if (count == 0)
            {
                return new Code(null, Bits(countBits));
            }

            byte[] lengths = new byte[most];
            for (int i = 0; i < count;)
            {
                int length = Bits(3);
                while (length >= 7 && Bits(1) == 1)
                {
                    length++;
                }

                if (i >= most || length > LongestCode)
                {
                    throw Damaged();
                }

                lengths[i++] = (byte)length;
                if (i == 3 && hasGap)
                {
                    i += Bits(2);
                }
            }

            return new Code(lengths, 0);
        }

        // The lengths of the command codes are packed themselves: 0, 1 and 2 are runs of zeros, the others are the length and 2.
        private Code ReadCommandCode(Code packedLengths)
        {
            int count = Bits(CommandCountBits);
            if (count == 0)
            {
                return new Code(null, Bits(CommandCountBits));
            }

            byte[] lengths = new byte[Commands];
            for (int i = 0; i < count;)
            {
                int value = Next(packedLengths);
                int zeros = value switch { 0 => 1, 1 => Bits(4) + 3, 2 => Bits(CommandCountBits) + 20, _ => 0 };
                if (i + Math.Max(1, zeros) > Commands || value - 2 > LongestCode)
                {
                    throw Damaged();
                }

                i += zeros;
                if (zeros == 0)
                {
                    lengths[i++] = (byte)(value - 2);
                }
            }

            return new Code(lengths, 0);
        }

        private int Bits(int count)
        {
            int value = 0;
            for (; count > 0; count--)
            {
                if (_at >> 3 >= _packed.Length)
                {
                    throw Damaged();
                }

                value = value << 1 | (_packed[_at >> 3] >> (7 - (_at & 7)) & 1);
                _at++;
            }

            return value;
        }

        // Codes of one length are numbers that follow each other, and the first is twice the one after the last shorter code.
        private int Next(Code code)
        {
            if (code.Symbols == null)
            {
                return code.Only;
            }

            int value = 0;
            int first = 0;
            int index = 0;
            for (int length = 1; length <= LongestCode; length++)
            {
                value |= Bits(1);
                int count = code.Counts[length];
                if (value - first < count)
                {
                    return code.Symbols[index + value - first];
                }

                index += count;
                first = (first + count) << 1;
                value <<= 1;
            }

            throw Damaged();
        }

        private static InvalidDataException Damaged() => new InvalidDataException("the packed data is damaged");

        /// <summary>
        /// A table of codes.
        /// </summary>
        private readonly struct Code
        {
            internal readonly int[] Counts;
            internal readonly ushort[]? Symbols;

            /// <summary>
            /// What a table without codes always gives. It takes no bits.
            /// </summary>
            internal readonly int Only;

            internal Code(byte[]? lengths, int only)
            {
                Counts = new int[LongestCode + 1];
                Only = only;
                Symbols = null;
                if (lengths == null)
                {
                    return;
                }

                for (int i = 0; i < lengths.Length; i++)
                {
                    Counts[lengths[i]]++;
                }

                // More codes than there is room for means the data is damaged.
                int room = 1;
                int[] next = new int[LongestCode + 2];
                for (int length = 1; length <= LongestCode; length++)
                {
                    room = (room << 1) - Counts[length];
                    next[length + 1] = next[length] + Counts[length];
                    if (room < 0)
                    {
                        throw Damaged();
                    }
                }

                Symbols = new ushort[lengths.Length];
                for (int i = 0; i < lengths.Length; i++)
                {
                    if (lengths[i] != 0)
                    {
                        Symbols[next[lengths[i]]++] = (ushort)i;
                    }
                }
            }
        }
    }
}
