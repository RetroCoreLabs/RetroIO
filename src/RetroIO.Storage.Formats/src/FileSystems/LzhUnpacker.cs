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
        private const int ShortestCopy = 3;

        private PackedBits _packed;

        private LzhUnpacker(ReadOnlySpan<byte> packed)
        {
            _packed = new PackedBits(packed);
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
            CodeTable commands = default;
            CodeTable distances = default;
            int left = 0;
            int at = 0;
            while (at < size)
            {
                if (left == 0)
                {
                    left = _packed.Bits(16);
                    commands = ReadCommandCode(ReadLengths(LengthCountBits, LengthCodes, hasGap: true));
                    distances = ReadLengths(distanceCountBits, (1 << distanceCountBits) - 1, hasGap: false);
                    if (left == 0)
                    {
                        throw PackedBits.Damaged();
                    }
                }

                left--;
                int command = _packed.Next(commands);
                if (command < 256)
                {
                    data[at++] = (byte)command;
                    continue;
                }

                int bits = _packed.Next(distances);
                int distance = bits < 2 ? bits : (1 << (bits - 1)) + _packed.Bits(bits - 1);
                at = Copy(data, at, distance, command - 256 + ShortestCopy);
            }

            return data;
        }

        /// <summary>
        /// Copies bytes that came before.
        /// </summary>
        /// <param name="data">
        /// The file.
        /// </param>
        /// <param name="at">
        /// Where the copy goes.
        /// </param>
        /// <param name="distance">
        /// How far back it comes from; 0 is the byte just before.
        /// </param>
        /// <param name="count">
        /// How many bytes; it stops at the end of the file.
        /// </param>
        /// <returns>
        /// The place after the copy.
        /// </returns>
        internal static int Copy(byte[] data, int at, int distance, int count)
        {
            for (; count > 0 && at < data.Length; count--, at++)
            {
                // What is before the start of the file counts as spaces.
                data[at] = distance < at ? data[at - distance - 1] : (byte)' ';
            }

            return at;
        }

        // The lengths of the codes of a table, 3 bits each, and one more for each 1 after a 7. In the table for the lengths of
        // the command codes, two bits after the third length say how many lengths of 0 follow.
        private CodeTable ReadLengths(int countBits, int most, bool hasGap)
        {
            int count = _packed.Bits(countBits);
            if (count == 0)
            {
                return new CodeTable(_packed.Bits(countBits));
            }

            byte[] lengths = new byte[most];
            for (int i = 0; i < count;)
            {
                int length = _packed.Bits(3);
                while (length >= 7 && _packed.Bits(1) == 1)
                {
                    length++;
                }

                if (i >= most || length > CodeTable.LongestCode)
                {
                    throw PackedBits.Damaged();
                }

                lengths[i++] = (byte)length;
                if (i == 3 && hasGap)
                {
                    i += _packed.Bits(2);
                }
            }

            return new CodeTable(lengths);
        }

        // The lengths of the command codes are packed themselves: 0, 1 and 2 are runs of zeros, the others are the length and 2.
        private CodeTable ReadCommandCode(CodeTable packedLengths)
        {
            int count = _packed.Bits(CommandCountBits);
            if (count == 0)
            {
                return new CodeTable(_packed.Bits(CommandCountBits));
            }

            byte[] lengths = new byte[Commands];
            for (int i = 0; i < count;)
            {
                int value = _packed.Next(packedLengths);
                int zeros = value switch { 0 => 1, 1 => _packed.Bits(4) + 3, 2 => _packed.Bits(CommandCountBits) + 20, _ => 0 };
                if (i + Math.Max(1, zeros) > Commands || value - 2 > CodeTable.LongestCode)
                {
                    throw PackedBits.Damaged();
                }

                i += zeros;
                if (zeros == 0)
                {
                    lengths[i++] = (byte)(value - 2);
                }
            }

            return new CodeTable(lengths);
        }
    }
}
