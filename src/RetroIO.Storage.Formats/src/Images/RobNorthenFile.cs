//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Buffers.Binary;
using System.IO;
using RetroIO.Storage.Formats.FileSystems;

namespace RetroIO.Storage.Formats.Images
{
    /// <summary>
    /// A file packed by the Pro-Pack of Rob Northen, which many games of the Amiga use. Such a file starts with RNC.
    /// </summary>
    /// <remarks>
    /// The format was read from the source of ancient (github.com/temisu/ancient, src/RNCDecompressor.cpp). Both methods are read,
    /// also as the first versions of the program wrote them. That old form has no checksum, so there damage shows only when it
    /// makes a copy or a length that cannot be, or when packed data is left over. A program that unpacks itself is another kind
    /// of file and is not read.
    /// </remarks>
    public static class RobNorthenFile
    {
        private const int HeaderBytes = 18; // RNC, the method, both sizes, both checksums, and two bytes that are not needed
        private const int OldHeaderBytes = 12; // without the checksums and what follows them
        private const int MostBytes = 0xFFFFFF;

        // The old form: how many bits each part of the number of plain bytes has.
        private static ReadOnlySpan<byte> OldPlainSizes1 => new byte[] { 1, 1, 2, 2, 3, 10 };

        private static ReadOnlySpan<byte> OldPlainSizes2 => new byte[] { 1, 1, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16 };

        // The codes of method 2 for the high part of a distance, in the order of their values: how many bits, and the bits.
        private static ReadOnlySpan<byte> DistanceCodeBits => new byte[] { 1, 3, 4, 4, 5, 5, 5, 5, 6, 6, 6, 6, 6, 6, 6, 6 };

        private static ReadOnlySpan<byte> DistanceCodes => new byte[]
        {
            0b0, 0b110, 0b1000, 0b1001, 0b10101, 0b10111, 0b11101, 0b11111,
            0b101000, 0b101001, 0b101100, 0b101101, 0b111000, 0b111001, 0b111100, 0b111101,
        };

        /// <summary>
        /// Tells whether a file is packed by this program.
        /// </summary>
        /// <param name="file">
        /// The whole file.
        /// </param>
        /// <returns>
        /// <see langword="true"/> when its start is right and nothing is missing at its end.
        /// </returns>
        public static bool IsPacked(ReadOnlySpan<byte> file)
        {
            if (file.Length <= OldHeaderBytes || !file.StartsWith("RNC"u8) || file[3] is not (1 or 2))
            {
                return false;
            }

            long size = BinaryPrimitives.ReadUInt32BigEndian(file.Slice(4));
            long packed = BinaryPrimitives.ReadUInt32BigEndian(file.Slice(8));
            return size is > 0 and <= MostBytes && packed > 0 && file.Length >= packed + OldHeaderBytes;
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
                throw new InvalidDataException("Not a file packed by Rob Northen's program");
            }

            int packed = BinaryPrimitives.ReadInt32BigEndian(file.Slice(8));
            byte[] data = new byte[BinaryPrimitives.ReadInt32BigEndian(file.Slice(4))];

            // Both forms start alike. Only the new one has the checksum of the packed data. Some games have bytes after the data,
            // so the length does not tell. A damaged file of the new form is then no right file of the old form either.
            if (file.Length < packed + HeaderBytes
                || Crc16.Of(file.Slice(HeaderBytes, packed)) != BinaryPrimitives.ReadUInt16BigEndian(file.Slice(14)))
            {
                UnpackOld(file.Slice(OldHeaderBytes, packed), file[3] == 2, data);
                return data;
            }

            ReadOnlySpan<byte> bytes = file.Slice(HeaderBytes, packed);
            if (file[3] == 1)
            {
                UnpackMethod1(bytes, data);
            }
            else
            {
                UnpackMethod2(bytes, data);
            }

            if (Crc16.Of(data) != BinaryPrimitives.ReadUInt16BigEndian(file.Slice(12)))
            {
                throw Damaged();
            }

            return data;
        }

        private static InvalidDataException Damaged() => PackedBits.Damaged();

        // Parts that each have their own three tables of codes: how many plain bytes, how far back a copy is, and how long it is.
        private static void UnpackMethod1(ReadOnlySpan<byte> packed, Span<byte> data)
        {
            WordBits bits = new WordBits(packed);
            bits.Number(2);
            int at = 0;
            while (at < data.Length)
            {
                CodeTable plain = ReadTable(ref bits);
                CodeTable distances = ReadTable(ref bits);
                CodeTable lengths = ReadTable(ref bits);
                int copies = bits.Number(16) - 1;
                at = PlainBytes(ref bits, plain, data, at);
                for (; copies > 0; copies--)
                {
                    int distance = Coded(ref bits, distances) + 1;
                    int count = Coded(ref bits, lengths) + 2;
                    at = Copy(data, at, distance, count);
                    at = PlainBytes(ref bits, plain, data, at);
                }
            }
        }

        private static CodeTable ReadTable(ref WordBits bits)
        {
            Span<byte> lengths = stackalloc byte[31];
            int count = bits.Number(5);
            for (int i = 0; i < count; i++)
            {
                lengths[i] = (byte)bits.Number(4);
            }

            return new CodeTable(lengths.Slice(0, count));
        }

        // The code gives how many bits the number has; its highest bit is not written. 0 and 1 are themselves.
        private static int Coded(ref WordBits bits, CodeTable table)
        {
            int size = table.Find(bits.Ahead(), out int length);
            bits.Number(length);
            return size < 2 ? size : 1 << (size - 1) | bits.Number(size - 1);
        }

        private static int PlainBytes(ref WordBits bits, CodeTable table, Span<byte> data, int at)
        {
            int count = Coded(ref bits, table);
            if (count > data.Length - at)
            {
                throw Damaged();
            }

            for (; count > 0; count--)
            {
                data[at++] = bits.Byte();
            }

            return at;
        }

        private static int Copy(Span<byte> data, int at, int distance, int count)
        {
            if (distance > at || count > data.Length - at)
            {
                throw Damaged();
            }

            for (; count > 0; count--, at++)
            {
                data[at] = data[at - distance];
            }

            return at;
        }

        // Fixed codes for five things: a plain byte, a copy, a copy of two, a copy of three, and a longer copy or the end of a part.
        private static void UnpackMethod2(ReadOnlySpan<byte> packed, Span<byte> data)
        {
            ByteBits bits = new ByteBits(packed, false);
            bits.Number(2);
            int at = 0;
            while (true)
            {
                int count;
                if (bits.Number(1) == 0)
                {
                    count = 1;
                }
                else if (bits.Number(1) == 0)
                {
                    int first = bits.Number(1);
                    count = bits.Number(1) == 0 ? 4 + first : 6 + 2 * first + bits.Number(1);
                    if (count != 9)
                    {
                        at = Copy(data, at, Distance(ref bits), count);
                        continue;
                    }

                    count = 4 * (bits.Number(4) + 3);
                }
                else if (bits.Number(1) == 0)
                {
                    at = Copy(data, at, bits.Byte() + 1, 2);
                    continue;
                }
                else if (bits.Number(1) == 0)
                {
                    at = Copy(data, at, Distance(ref bits), 3);
                    continue;
                }
                else
                {
                    count = bits.Byte();
                    if (count != 0)
                    {
                        at = Copy(data, at, Distance(ref bits), count + 8);
                        continue;
                    }

                    // The end of a part. The next bit says whether there is another one.
                    bool more = bits.Number(1) != 0;
                    if (at == data.Length)
                    {
                        return;
                    }

                    if (!more)
                    {
                        throw Damaged();
                    }

                    continue;
                }

                // Plain bytes.
                if (count > data.Length - at)
                {
                    throw Damaged();
                }

                for (; count > 0; count--)
                {
                    data[at++] = bits.Byte();
                }
            }
        }

        private static int Distance(ref ByteBits bits)
        {
            int code = 0;
            for (int length = 1; length <= 6; length++)
            {
                code = code << 1 | bits.Number(1);
                for (int i = 0; i < DistanceCodes.Length; i++)
                {
                    if (DistanceCodeBits[i] == length && DistanceCodes[i] == code)
                    {
                        return (i << 8 | bits.Byte()) + 1;
                    }
                }
            }

            throw Damaged();
        }

        // Goes from the end of the packed data, and of the file, to the start. Plain bytes and a copy take turns.
        private static void UnpackOld(ReadOnlySpan<byte> packed, bool method2, Span<byte> data)
        {
            ByteBits bits = new ByteBits(packed, true);
            ReadOnlySpan<byte> plainSizes = OldPlainSizes1;
            int distanceBits = 12;
            int countBits = 10;
            if (method2)
            {
                // The sizes of the largest numbers are chosen for each file.
                int sizes = bits.Byte() + 1;
                distanceBits = sizes & 15;
                countBits = (sizes >> 4) + 1;
                plainSizes = OldPlainSizes2;
            }

            bits.StartAtMark();
            int at = data.Length;
            while (true)
            {
                int plain = OldPlainCount(ref bits, plainSizes);
                if (plain > at)
                {
                    throw Damaged();
                }

                for (; plain > 0; plain--)
                {
                    data[--at] = bits.Byte();
                }

                if (at == 0)
                {
                    if (!bits.IsAtEnd)
                    {
                        throw Damaged();
                    }

                    return;
                }

                int count = OldCopyCount(ref bits, countBits);
                int distance;
                if (count == 2)
                {
                    distance = bits.Number(1) == 0 ? bits.Number(6) : 64 + bits.Number(9);
                }
                else if (bits.Number(1) == 0)
                {
                    distance = 32 + bits.Number(8);
                }
                else
                {
                    distance = bits.Number(1) == 0 ? bits.Number(5) : 288 + bits.Number(distanceBits);
                }

                // 0 is a row of one byte; else the distance is from the end of the copy.
                distance = distance == 0 ? 1 : distance + count - 1;
                if (count > at || at - 1 + distance >= data.Length)
                {
                    throw Damaged();
                }

                for (; count > 0; count--)
                {
                    at--;
                    data[at] = data[at + distance];
                }
            }
        }

        // Numbers of growing sizes are added up, until one is not the highest of its size.
        private static int OldPlainCount(ref ByteBits bits, ReadOnlySpan<byte> sizes)
        {
            int count = 0;
            for (int i = 0; i < sizes.Length; i++)
            {
                int part = bits.Number(sizes[i]);
                count += part;
                if (part != (1 << sizes[i]) - 1)
                {
                    break;
                }
            }

            return count;
        }

        private static int OldCopyCount(ref ByteBits bits, int mostBits)
        {
            if (bits.Number(1) == 0)
            {
                return 2;
            }

            if (bits.Number(1) == 0)
            {
                return 3;
            }

            if (bits.Number(1) == 0)
            {
                return 4 + bits.Number(1);
            }

            return bits.Number(1) == 0 ? 6 + bits.Number(2) : 10 + bits.Number(mostBits);
        }

        // Method 1: the bits come in words of 16, the low byte first and the lowest bit first. Plain bytes stand between the words.
        private ref struct WordBits
        {
            private readonly ReadOnlySpan<byte> _packed;
            private int _at;
            private int _bits;
            private int _have;

            internal WordBits(ReadOnlySpan<byte> packed)
            {
                _packed = packed;
                _at = 0;
                _bits = 0;
                _have = 0;
            }

            // A number, its lowest bit first.
            internal int Number(int count)
            {
                int value = 0;
                for (int done = 0; done < count;)
                {
                    if (_have == 0)
                    {
                        // The last word can miss its second byte.
                        if (_at >= _packed.Length)
                        {
                            throw Damaged();
                        }

                        _bits = WordAt(_at);
                        _at += 2;
                        _have = 16;
                    }

                    int part = Math.Min(count - done, _have);
                    value |= (_bits & ((1 << part) - 1)) << done;
                    _bits >>= part;
                    _have -= part;
                    done += part;
                }

                return value;
            }

            internal byte Byte() => _at < _packed.Length ? _packed[_at++] : throw Damaged();

            // The next 16 bits as CodeTable wants them. No code here has more than 15. Number refuses what is after the end.
            internal readonly int Ahead()
            {
                int next = _bits | WordAt(_at) << _have;
                int turned = 0;
                for (int i = 0; i < CodeTable.LongestCode; i++)
                {
                    turned = turned << 1 | (next >> i & 1);
                }

                return turned << (CodeTable.MostBits - CodeTable.LongestCode);
            }

            private readonly int WordAt(int at)
                => (at < _packed.Length ? _packed[at] : 0) | (at + 1 < _packed.Length ? _packed[at + 1] << 8 : 0);
        }

        // The other methods: the bits come in bytes, the highest first. Plain bytes stand between them. The old form reads backwards.
        private ref struct ByteBits
        {
            private readonly ReadOnlySpan<byte> _packed;
            private readonly bool _backwards;
            private int _at;
            private int _bits;
            private int _have;

            internal ByteBits(ReadOnlySpan<byte> packed, bool backwards)
            {
                _packed = packed;
                _backwards = backwards;
                _at = 0;
                _bits = 0;
                _have = 0;
            }

            internal readonly bool IsAtEnd => _at == _packed.Length;

            // The first byte of bits of the old form is not full: its lowest bit that is set marks where the bits end.
            internal void StartAtMark()
            {
                int last = Byte();
                for (int i = 0; i < 7; i++)
                {
                    if ((last >> i & 1) != 0)
                    {
                        _bits = last >> (i + 1);
                        _have = 7 - i;
                        return;
                    }
                }
            }

            // A number, its highest bit first.
            internal int Number(int count)
            {
                int value = 0;
                for (; count > 0; count--)
                {
                    if (_have == 0)
                    {
                        _bits = Byte();
                        _have = 8;
                    }

                    _have--;
                    value = value << 1 | (_bits >> _have & 1);
                }

                return value;
            }

            internal byte Byte()
            {
                if (_at >= _packed.Length)
                {
                    throw Damaged();
                }

                int at = _backwards ? _packed.Length - 1 - _at : _at;
                _at++;
                return _packed[at];
            }
        }
    }
}
