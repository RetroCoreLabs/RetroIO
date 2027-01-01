//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Buffers.Binary;
using System.IO;

namespace RetroIO.Storage.Formats.Images
{
    /// <summary>
    /// A file packed by the program PowerPacker of the Amiga. Such a file starts with PP20; a name that ends with .pp is usual.
    /// </summary>
    /// <remarks>
    /// The format was read from the source of ancient (github.com/temisu/ancient, src/PPDecompressor.cpp). The data is unpacked from
    /// the end of the file to its start. It has no checksum: damage shows only when it makes a copy or a length that cannot be. A
    /// program that PowerPacker made to unpack itself is another kind of file and is not read.
    /// </remarks>
    public static class PowerPackerFile
    {
        private const int HeaderBytes = 8; // PP20, and how many bits a distance has for each length of a copy
        private const int TrailerBytes = 4;
        private const int ShortDistanceBits = 7;

        /// <summary>
        /// Tells whether a file is packed by PowerPacker.
        /// </summary>
        /// <param name="file">
        /// The whole file.
        /// </param>
        /// <returns>
        /// <see langword="true"/> when its start and its end are right.
        /// </returns>
        public static bool IsPacked(ReadOnlySpan<byte> file)
        {
            if (file.Length < HeaderBytes + TrailerBytes || !file.StartsWith("PP20"u8))
            {
                return false;
            }

            // The five settings of the program, from Fast to Best.
            uint distances = BinaryPrimitives.ReadUInt32BigEndian(file.Slice(4));
            return distances is 0x09090909 or 0x090A0A0A or 0x090A0B0B or 0x090A0C0C or 0x090A0C0D && SizeOf(file) != 0 && file[^1] < 32;
        }

        /// <summary>
        /// Unpacks a file.
        /// </summary>
        /// <param name="file">
        /// The whole file.
        /// </param>
        /// <returns>
        /// What was packed in it.
        /// </returns>
        /// <exception cref="InvalidDataException">
        /// Thrown when it is no such file, or damaged.
        /// </exception>
        public static byte[] Unpack(ReadOnlySpan<byte> file)
        {
            if (!IsPacked(file))
            {
                throw new InvalidDataException("Not a file packed by PowerPacker");
            }

            BackwardBits bits = new BackwardBits(file.Slice(HeaderBytes, file.Length - HeaderBytes - TrailerBytes));
            bits.Next(file[^1]);
            byte[] data = new byte[SizeOf(file)];
            int at = data.Length;
            while (true)
            {
                if (bits.Next(1) == 0)
                {
                    int bytes = 1 + bits.Sum(2);
                    if (bytes > at)
                    {
                        throw Damaged();
                    }

                    for (; bytes > 0; bytes--)
                    {
                        data[--at] = (byte)bits.Next(8);
                    }
                }

                if (at == 0)
                {
                    return data;
                }

                int kind = bits.Next(2);
                int count = kind + 2;
                int distance;
                if (kind == 3)
                {
                    distance = bits.Next(bits.Next(1) == 0 ? ShortDistanceBits : file[4 + kind]);
                    count += bits.Sum(3);
                }
                else
                {
                    distance = bits.Next(file[4 + kind]);
                }

                if (count > at || at + distance >= data.Length)
                {
                    throw Damaged();
                }

                for (; count > 0; count--)
                {
                    at--;
                    data[at] = data[at + distance + 1];
                }

                if (at == 0)
                {
                    return data;
                }
            }
        }

        private static int SizeOf(ReadOnlySpan<byte> file) => (int)(BinaryPrimitives.ReadUInt32BigEndian(file.Slice(file.Length - TrailerBytes)) >> 8);

        private static InvalidDataException Damaged() => new InvalidDataException("the packed data is damaged");

        // Reads from the last byte to the first, and in each byte from the lowest bit up.
        private ref struct BackwardBits
        {
            private readonly ReadOnlySpan<byte> _packed;
            private long _left;

            internal BackwardBits(ReadOnlySpan<byte> packed)
            {
                _packed = packed;
                _left = (long)packed.Length * 8;
            }

            // A number, its highest bit first.
            internal int Next(int count)
            {
                if (count > _left)
                {
                    throw Damaged();
                }

                int value = 0;
                for (; count > 0; count--)
                {
                    _left--;
                    value = value << 1 | (_packed[(int)(_left >> 3)] >> (7 - (int)(_left & 7)) & 1);
                }

                return value;
            }

            // Numbers of some bits that are added up, until one is not the highest possible.
            internal int Sum(int bits)
            {
                int most = (1 << bits) - 1;
                int sum = 0;
                int part;
                do
                {
                    part = Next(bits);
                    sum += part;
                    if (sum > 0xFFFFFF)
                    {
                        throw Damaged();
                    }
                }
                while (part == most);
                return sum;
            }
        }
    }
}
