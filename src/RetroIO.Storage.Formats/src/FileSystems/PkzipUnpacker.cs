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
    /// Unpacks a file of a .zip archive that PKZIP 1 packed with Shrink (method 1) or Implode (method 6).
    /// </summary>
    /// <remarks>
    /// The methods are described in PKWARE's APPNOTE.TXT, sections 5.1 (Shrink) and 5.3 (Implode). Bits are read from the lowest up.
    /// </remarks>
    internal ref struct PkzipUnpacker
    {
        /// <summary>
        /// The number of the method Shrink.
        /// </summary>
        internal const int Shrink = 1;

        /// <summary>
        /// The number of the method Implode.
        /// </summary>
        internal const int Implode = 6;

        // Shrink: a code is a byte, a text seen before, or 256 with a command behind it.
        private const int CodeCount = 8192;
        private const int Command = 256;
        private const int ShortestWidth = 9;
        private const int LongestWidth = 13;
        private const int WiderCodes = 1;
        private const int ClearSome = 2;
        private const int Free = -1;

        // Implode: the flags of the file say how far back a copy can reach, and whether the bytes that are not copied have a code too.
        private const int LargeWindow = 2;
        private const int PackedBytes = 4;
        private const int LengthAndMore = 63;

        private const int FirstRoom = 65536;

        private readonly ReadOnlySpan<byte> _packed;
        private readonly int _size;
        private long _bit;
        private byte[] _data;
        private int _at;

        private PkzipUnpacker(ReadOnlySpan<byte> packed, int size)
        {
            _packed = packed;
            _size = size;
            _bit = 0;
            _data = new byte[Math.Min(size, FirstRoom)];
            _at = 0;
        }

        /// <summary>
        /// Says whether a method is one that is unpacked here.
        /// </summary>
        /// <param name="method">
        /// The number of the method.
        /// </param>
        /// <returns>
        /// <see langword="true"/> for Shrink and Implode.
        /// </returns>
        internal static bool Knows(int method) => method is Shrink or Implode;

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
        /// The number of the method.
        /// </param>
        /// <param name="flags">
        /// The flags of the file in the archive.
        /// </param>
        /// <returns>
        /// The file.
        /// </returns>
        /// <exception cref="InvalidDataException">
        /// Thrown when the data is damaged.
        /// </exception>
        internal static byte[] Unpack(ReadOnlySpan<byte> packed, int size, int method, int flags)
        {
            PkzipUnpacker unpacker = new PkzipUnpacker(packed, size);
            if (method == Shrink)
            {
                unpacker.Unshrink();
            }
            else
            {
                unpacker.Explode((flags & LargeWindow) != 0, (flags & PackedBytes) != 0);
            }

            return unpacker._data;
        }

        // Each code after the first makes a new one: the text before it and the first byte of its own text.
        private void Unshrink()
        {
            int[] parents = new int[CodeCount];
            Array.Fill(parents, Free);
            byte[] lasts = new byte[CodeCount];
            byte[] text = new byte[CodeCount];
            int width = ShortestWidth;
            int newest = Command;
            int before = Free;
            int beforeAt = 0;
            while (_at < _size)
            {
                int code = Bits(width);
                if (code == Command)
                {
                    int command = Bits(width);
                    if (command == WiderCodes && width < LongestWidth)
                    {
                        width++;
                    }
                    else if (command == ClearSome)
                    {
                        FreeLeaves(parents);
                        newest = Command;
                    }
                    else
                    {
                        throw Damaged();
                    }

                    continue;
                }

                int next = newest + 1;
                while (next < CodeCount && parents[next] != Free)
                {
                    next++;
                }

                int start = _at;
                if (code > Command && parents[code] == Free)
                {
                    // The code that is made now: the text before, and its own first byte behind it.
                    if (code != next || before == Free)
                    {
                        throw Damaged();
                    }

                    for (int i = beforeAt; i < start; i++)
                    {
                        Add(_data[i]);
                    }

                    Add(_data[beforeAt]);
                }
                else
                {
                    int first = CodeCount;
                    int part = code;
                    for (; part > Command; part = parents[part])
                    {
                        if (first == 0 || parents[part] == Free)
                        {
                            throw Damaged();
                        }

                        text[--first] = lasts[part];
                    }

                    Add((byte)part);
                    for (int i = first; i < CodeCount; i++)
                    {
                        Add(text[i]);
                    }
                }

                if (before != Free && next < CodeCount)
                {
                    parents[next] = before;
                    lasts[next] = _data[start];
                    newest = next;
                }

                before = code;
                beforeAt = start;
            }
        }

        // Only codes that no other code is built on are freed.
        private static void FreeLeaves(int[] parents)
        {
            bool[] used = new bool[CodeCount];
            for (int i = Command + 1; i < CodeCount; i++)
            {
                if (parents[i] != Free)
                {
                    used[parents[i]] = true;
                }
            }

            for (int i = Command + 1; i < CodeCount; i++)
            {
                if (!used[i])
                {
                    parents[i] = Free;
                }
            }
        }

        // A 1 and a byte, or a 0 and a copy of bytes that came before.
        private void Explode(bool largeWindow, bool packedBytes)
        {
            CodeTable bytes = packedBytes ? ReadCode(256) : default;
            CodeTable lengths = ReadCode(64);
            CodeTable distances = ReadCode(64);
            int lowBits = largeWindow ? 7 : 6;
            int shortest = packedBytes ? 3 : 2;
            while (_at < _size)
            {
                if (Bits(1) == 1)
                {
                    Add((byte)(packedBytes ? Next(bytes) : Bits(8)));
                    continue;
                }

                int distance = Bits(lowBits);
                distance |= Next(distances) << lowBits;
                int count = Next(lengths);
                if (count == LengthAndMore)
                {
                    count += Bits(8);
                }

                for (count += shortest; count > 0 && _at < _size; count--)
                {
                    // What is before the start of the file counts as zeros.
                    Add(distance < _at ? _data[_at - distance - 1] : (byte)0);
                }
            }
        }

        // One byte for up to 16 symbols that follow each other: the length of their codes and how many they are, both less one.
        private CodeTable ReadCode(int symbols)
        {
            int room = 1 << CodeTable.LongestCode;
            byte[] lengths = new byte[symbols];
            int at = 0;
            for (int runs = Bits(8) + 1; runs > 0; runs--)
            {
                int run = Bits(8);
                int end = at + (run >> 4) + 1;
                if (end > symbols)
                {
                    throw Damaged();
                }

                int length = (run & 15) + 1;
                lengths.AsSpan(at, end - at).Fill((byte)length);
                room -= (end - at) << (CodeTable.LongestCode - length);
                at = end;
            }

            return at == symbols && room == 0 ? new CodeTable(lengths) : throw Damaged();
        }

        // The format hands out the codes from the longest and last symbol up, beginning with 0. With every bit turned round that is the
        // usual order: from the shortest and first symbol up. It holds because a table uses all codes, which is checked.
        private int Next(CodeTable table)
        {
            int ahead = 0;
            for (int i = 0; i < CodeTable.LongestCode; i++)
            {
                ahead = ahead << 1 | BitAt(_bit + i) ^ 1;
            }

            int symbol = table.Find(ahead << (CodeTable.MostBits - CodeTable.LongestCode), out int length);
            Skip(length);
            return symbol;
        }

        private int Bits(int count)
        {
            int value = 0;
            for (int i = 0; i < count; i++)
            {
                value |= BitAt(_bit + i) << i;
            }

            Skip(count);
            return value;
        }

        // After the end of the data the bits are zeros; Skip refuses to use those.
        private readonly int BitAt(long bit) => bit >> 3 < _packed.Length ? _packed[(int)(bit >> 3)] >> (int)(bit & 7) & 1 : 0;

        private void Skip(int count)
        {
            _bit += count;
            if (_bit > (long)_packed.Length << 3)
            {
                throw Damaged();
            }
        }

        // The size in the archive is a claim, so memory is taken as the bytes come. Bytes behind the end of the file are left out.
        private void Add(byte value)
        {
            if (_at == _data.Length)
            {
                if (_at == _size)
                {
                    return;
                }

                Array.Resize(ref _data, (int)Math.Min(_size, _data.Length * 2L));
            }

            _data[_at++] = value;
        }

        private static InvalidDataException Damaged() => PackedBits.Damaged();
    }
}
