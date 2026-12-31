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
    /// Unpacks the data of an .lzx archive of the Amiga.
    /// </summary>
    /// <remarks>
    /// The format was read from the source of unlzx, as it is in libxmp 4.5.0 (src/depackers/unlzx.c) and WinUAE
    /// (archivers/lzx/unlzx.cpp). The data is made of blocks. A command is a byte, or a copy of 3 or more bytes from up to 64 KB
    /// back. The table of codes is written as the change from the table of the block before.
    /// </remarks>
    internal ref struct LzxUnpacker
    {
        private const int Bytes = 256;
        private const int Commands = 768; // the bytes, and 16 lengths with 32 distances each
        private const int LengthCodes = 20;
        private const int Lengths = CodeTable.LongestCode + 1; // the lengths a code can have, 0 for none
        private const int LowDistances = 8;
        private const int ShortestCopy = 3;

        // The kinds of block.
        private const int SameTable = 1;
        private const int WithLowDistances = 3;

        private readonly byte[] _lengths;
        private PackedBits _packed;

        private LzxUnpacker(ReadOnlySpan<byte> packed)
        {
            _packed = new PackedBits(packed);
            _lengths = new byte[Commands];
        }

        /// <summary>
        /// Unpacks data.
        /// </summary>
        /// <param name="packed">
        /// The packed data.
        /// </param>
        /// <param name="size">
        /// The length it has unpacked.
        /// </param>
        /// <returns>
        /// The data.
        /// </returns>
        /// <exception cref="InvalidDataException">
        /// Thrown when it is damaged.
        /// </exception>
        internal static byte[] Unpack(ReadOnlySpan<byte> packed, int size)
        {
            return new LzxUnpacker(InReadingOrder(packed)).Run(size);
        }

        // The data is made of words of 16 bits, high byte first, and each is read from its lowest bit up. With the bytes of a word
        // the other way round, and the bits of each byte too, it can be read from the highest bit down as other formats are.
        private static byte[] InReadingOrder(ReadOnlySpan<byte> packed)
        {
            byte[] turned = new byte[(packed.Length + 1) & ~1];
            for (int i = 0; i < packed.Length; i++)
            {
                int value = packed[i];
                value = (value & 0x0F) << 4 | value >> 4;
                value = (value & 0x33) << 2 | (value >> 2 & 0x33);
                value = (value & 0x55) << 1 | (value >> 1 & 0x55);
                turned[i ^ 1] = (byte)value;
            }

            return turned;
        }

        private byte[] Run(int size)
        {
            byte[] data = new byte[size];
            CodeTable commands = default;
            CodeTable lowDistances = default;
            bool hasTable = false;
            int distance = 1;
            int at = 0;
            while (at < size)
            {
                int kind = _packed.BitsLowFirst(3);
                if (kind == WithLowDistances)
                {
                    lowDistances = ReadLowDistances();
                }

                int left = _packed.BitsLowFirst(8) << 16;
                left |= _packed.BitsLowFirst(8) << 8;
                left |= _packed.BitsLowFirst(8);
                if (kind is < SameTable or > WithLowDistances || (kind == SameTable && !hasTable) || left == 0 || left > size - at)
                {
                    throw PackedBits.Damaged();
                }

                if (kind != SameTable)
                {
                    ReadLengths(_lengths.AsSpan(0, Bytes), 1);
                    ReadLengths(_lengths.AsSpan(Bytes), 0);
                    commands = new CodeTable(_lengths);
                    hasTable = true;
                }

                int end = at + left;
                while (at < end)
                {
                    int command = _packed.Next(commands);
                    if (command < Bytes)
                    {
                        data[at++] = (byte)command;
                        continue;
                    }

                    distance = ReadDistance(command & 31, kind == WithLowDistances, lowDistances, distance);
                    int count = ReadStepped((command - Bytes) >> 5) + ShortestCopy;
                    if (count > end - at)
                    {
                        throw PackedBits.Damaged();
                    }

                    for (; count > 0; count--, at++)
                    {
                        // What is before the start of the data counts as zeros. LZX itself makes such copies: the archive
                        // Calephar_v1.1_Files_2661.lzx has one, and its checksum is right with a zero there.
                        data[at] = distance <= at ? data[at - distance] : (byte)0;
                    }
                }
            }

            return data;
        }

        private CodeTable ReadLowDistances()
        {
            Span<byte> lengths = stackalloc byte[LowDistances];
            for (int i = 0; i < lengths.Length; i++)
            {
                lengths[i] = (byte)_packed.BitsLowFirst(3);
            }

            return new CodeTable(lengths);
        }

        // Distance 0 means the same distance as last time.
        private int ReadDistance(int step, bool hasLow, CodeTable lowDistances, int last)
        {
            int distance;
            if (hasLow && ExtraBits(step) >= 3)
            {
                distance = FirstOf(step) + (_packed.BitsLowFirst(ExtraBits(step) - 3) << 3);
                distance += _packed.Next(lowDistances);
            }
            else
            {
                distance = ReadStepped(step);
            }

            return distance == 0 ? last : distance;
        }

        // Lengths and distances are in steps: 0, 1, 2, 3, 4-5, 6-7, 8-11, 12-15, 16-23 and so on. The place in the step follows.
        private int ReadStepped(int step) => FirstOf(step) + _packed.BitsLowFirst(ExtraBits(step));

        private static int ExtraBits(int step) => step < 4 ? 0 : (step >> 1) - 1;

        private static int FirstOf(int step) => step < 4 ? step : (2 + (step & 1)) << ExtraBits(step);

        // Reads how the lengths of codes change. 0 to 16 is the change of one length, down and around. 17 and 18 are runs of codes
        // that are not used, and 19 is a run with the same new length. The runs are a little longer in the table for the bytes.
        private void ReadLengths(Span<byte> lengths, int more)
        {
            Span<byte> codeLengths = stackalloc byte[LengthCodes];
            for (int i = 0; i < codeLengths.Length; i++)
            {
                codeLengths[i] = (byte)_packed.BitsLowFirst(4);
            }

            CodeTable codes = new CodeTable(codeLengths);
            int at = 0;
            while (at < lengths.Length)
            {
                int code = _packed.Next(codes);
                int count = code switch
                {
                    17 => _packed.BitsLowFirst(4) + 3 + more,
                    18 => _packed.BitsLowFirst(6 - more) + 19 + more,
                    19 => _packed.BitsLowFirst(1) + 3 + more,
                    _ => 1,
                };
                int length = 0;
                if (code is < 17 or 19)
                {
                    int change = code == 19 ? _packed.Next(codes) : code;
                    if (change >= Lengths)
                    {
                        throw PackedBits.Damaged();
                    }

                    length = (lengths[at] + Lengths - change) % Lengths;
                }

                // A run that is too long stops at the end of the table.
                count = Math.Min(count, lengths.Length - at);
                lengths.Slice(at, count).Fill((byte)length);
                at += count;
            }
        }
    }
}
