//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Buffers;
using System.IO;
using System.Runtime.CompilerServices;

namespace RetroIO.Storage.Compression
{
    /// <summary>
    /// Decodes bzip2 data (the ".bz2" format) into a buffer the caller supplies.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Written from the format description "bzip2 format" by Joe Tsai (2016, the document in the
    /// dsnet/compress repository, doc/bzip2-format.pdf), read as a specification. That document
    /// was itself worked out from the bzip2 1.0.6 program; where it leaves a limit open, the limit
    /// here is the one the bzip2 program enforces, and it is named at the place it is used.
    /// No code from any bzip2 implementation was copied.
    /// </para>
    /// <para>
    /// The format, outermost first:
    /// </para>
    ///  - 1: Stream header "BZh" plus one digit '1'..'9': the block size in units of 100 000 bytes.
    ///  - 2: Blocks, each starting with the 48-bit number 0x314159265359, then the block CRC (32 bits),
    ///    the "randomised" bit, and the 24-bit start pointer of the inverse BWT.
    ///  - 3: Inside a block: which byte values occur (a two-level 16x16 bit map), the number of
    ///    Huffman tables (2..6), which table each group of 50 symbols uses (move-to-front coded in unary),
    ///    the code lengths of each table (delta coded), then the Huffman-coded symbols.
    ///  - 4: The symbols are RUNA/RUNB (a run of the front byte, counted in bijective base 2 - the
    ///    "RLE2" stage), move-to-front indexes, and an end-of-block symbol.
    ///  - 5: Undoing move-to-front gives the BWT output; undoing the BWT gives the first-stage
    ///    run-length text ("RLE1": four equal bytes are followed by a count byte 0..255 of more copies).
    ///  - 6: The stream ends with the 48-bit number 0x177245385090, the combined CRC (32 bits),
    ///    and padding to a byte boundary.
    /// <para>
    /// Every bit field is stored most significant bit first. The CRC is the CRC-32 with polynomial
    /// 0x04C11DB7, NOT bit-reversed (unlike zlib), start value 0xFFFFFFFF, inverted at the end. The
    /// combined CRC is: combined = rotate-left(combined, 1) XOR block CRC, for each block in order.
    /// </para>
    /// <para>
    /// Several streams one after the other (what "cat a.bz2 b.bz2" makes) are decoded as one output,
    /// as the bzip2 program does. Anything after the last stream that is not another stream is an error.
    /// </para>
    /// <para>
    /// Every damage the decoder can see is an <see cref="InvalidDataException"/>: a wrong CRC, a
    /// stream that ends early, an impossible table, a run that overflows the block. Nothing is ever
    /// skipped or repaired. Blocks with the "randomised" bit set (written only by bzip2 versions
    /// before 0.9.5, 1999) are refused with a <see cref="NotSupportedException"/>.
    /// </para>
    /// <para>
    /// An instance keeps its tables between calls, so reusing one avoids allocation; an instance is
    /// not safe to use from two threads at once.
    /// </para>
    /// </remarks>
    public sealed class Bzip2Decoder
    {
        // Huffman tables for up to six groups. A 10-bit lookup answers the short codes in one step;
        // longer codes (up to 20 bits) are found by the canonical first-code walk.
        private readonly ushort[] _lookup = new ushort[MaxGroups * LookupSize];
        private readonly int[] _firstCode = new int[MaxGroups * (MaxCodeLength + 1)];
        private readonly int[] _lengthCount = new int[MaxGroups * (MaxCodeLength + 1)];
        private readonly int[] _lengthOffset = new int[MaxGroups * (MaxCodeLength + 1)];
        private readonly ushort[] _symbols = new ushort[MaxGroups * MaxAlphabet];
        private readonly int[] _maxLength = new int[MaxGroups];
        private readonly byte[] _codeLengths = new byte[MaxGroups * MaxAlphabet];
        private readonly byte[] _selectors = new byte[MaxSelectors];
        private readonly byte[] _seqToUnseq = new byte[256];
        private readonly byte[] _mtf = new byte[256];
        private readonly int[] _byteCount = new int[256];

        /// <summary>
        /// Block start number, 0x314159265359 (the digits of pi).
        /// </summary>
        private const ulong BlockMagic = 0x314159265359UL;

        /// <summary>
        /// Stream end number, 0x177245385090 (the digits of the square root of pi).
        /// </summary>
        private const ulong EndMagic = 0x177245385090UL;

        /// <summary>
        /// At most six Huffman tables per block (format description, "numTrees" 2..6).
        /// </summary>
        private const int MaxGroups = 6;

        /// <summary>
        /// Byte values in use (up to 256) plus RUNA/RUNB and end of block minus one: 258.
        /// </summary>
        private const int MaxAlphabet = 258;

        /// <summary>
        /// Longest Huffman code (format description: code lengths 1..20).
        /// </summary>
        private const int MaxCodeLength = 20;

        /// <summary>
        /// Bits answered by the one-step lookup.
        /// </summary>
        private const int LookupBits = 10;

        private const int LookupSize = 1 << LookupBits;

        /// <summary>
        /// Symbols per selector group.
        /// </summary>
        private const int GroupSize = 50;

        /// <summary>
        /// Selectors kept. The format allows up to 32767 to be written; the bzip2 program (1.0.8)
        /// keeps the first 18002 and reads past the rest, since a 900 000-byte block needs at most
        /// 900 000 / 50 + 2 = 18002. We do the same; a block that then needs more is an error.
        /// </summary>
        private const int MaxSelectors = 18002;

        /// <summary>
        /// Largest RUNA/RUNB run weight accepted. The bzip2 program rejects a run of 2 * 1024 * 1024
        /// or more; any real run is shorter than a block (at most 900 000), so a weight past this
        /// means damaged data and also keeps the sum from overflowing.
        /// </summary>
        private const int MaxRunWeight = 2 * 1024 * 1024;

        private static readonly uint[] CrcTable = BuildCrcTable();

        /// <summary>
        /// Decodes a whole bzip2 input (one stream, or several one after the other) into a buffer.
        /// </summary>
        /// <param name="input">
        /// The compressed bytes; must hold complete streams and nothing else.
        /// </param>
        /// <param name="destination">
        /// Where the decoded bytes go.
        /// </param>
        /// <returns>
        /// Number of decoded bytes written to <paramref name="destination"/>.
        /// </returns>
        /// <exception cref="InvalidDataException">
        /// The input is damaged, ends early, fails a CRC check, or decodes to more than <paramref name="destination"/> holds.
        /// </exception>
        /// <exception cref="NotSupportedException">
        /// A block uses the "randomised" mode of bzip2 before 0.9.5.
        /// </exception>
        public static int Decompress(ReadOnlySpan<byte> input, Span<byte> destination)
        {
            return new Bzip2Decoder().Decode(input, destination);
        }

        /// <summary>
        /// Decodes a whole bzip2 input using this instance's tables (no table allocation).
        /// </summary>
        /// <param name="input">
        /// The compressed bytes; must hold complete streams and nothing else.
        /// </param>
        /// <param name="destination">
        /// Where the decoded bytes go.
        /// </param>
        /// <returns>
        /// Number of decoded bytes written to <paramref name="destination"/>.
        /// </returns>
        /// <exception cref="InvalidDataException">
        /// The input is damaged, ends early, fails a CRC check, or decodes to more than <paramref name="destination"/> holds.
        /// </exception>
        /// <exception cref="NotSupportedException">
        /// A block uses the "randomised" mode of bzip2 before 0.9.5.
        /// </exception>
        public int Decode(ReadOnlySpan<byte> input, Span<byte> destination)
        {
            BitReader reader = new BitReader(input);
            int written = 0;
            int streams = 0;
            uint[]? tt = null;
            try
            {
                while (true)
                {
                    if (streams > 0 && reader.BytesLeft == 0)
                    {
                        return written;
                    }
                    if (reader.BytesLeft < 4 && streams > 0)
                    {
                        throw new InvalidDataException("bzip2: " + reader.BytesLeft + " stray bytes after stream " + streams + ".");
                    }

                    // Stream header: "BZh" and the block size digit.
                    uint signature = reader.Read(24);
                    if (signature != 0x425A68)
                    {
                        throw new InvalidDataException(streams == 0
                            ? "bzip2: input does not start with \"BZh\"."
                            : "bzip2: bytes after stream " + streams + " are not another bzip2 stream.");
                    }
                    uint level = reader.Read(8);
                    if (level < '1' || level > '9')
                    {
                        throw new InvalidDataException("bzip2: block size digit is 0x" + level.ToString("X2", System.Globalization.CultureInfo.InvariantCulture) + ", not '1'..'9'.");
                    }
                    int blockMax = (int)(level - '0') * 100000;
                    if (tt == null || tt.Length < blockMax)
                    {
                        if (tt != null)
                        {
                            ArrayPool<uint>.Shared.Return(tt);
                        }
                        tt = ArrayPool<uint>.Shared.Rent(blockMax);
                    }

                    uint combined = 0;
                    int block = 0;
                    while (true)
                    {
                        ulong magic = ((ulong)reader.Read(24) << 24) | reader.Read(24);
                        if (magic == BlockMagic)
                        {
                            uint storedCrc = reader.Read(32);
                            if (reader.Read(1) != 0)
                            {
                                throw new NotSupportedException("bzip2: block " + block + " is \"randomised\" (written by bzip2 before 0.9.5); that mode is not supported.");
                            }
                            int origPtr = (int)reader.Read(24);
                            int count = ReadBlock(ref reader, tt, blockMax, block);
                            uint crc = Untransform(tt, count, origPtr, destination, ref written, block);
                            if (crc != storedCrc)
                            {
                                throw new InvalidDataException("bzip2: block " + block + " CRC is 0x" + crc.ToString("X8", System.Globalization.CultureInfo.InvariantCulture)
                                    + ", the stream says 0x" + storedCrc.ToString("X8", System.Globalization.CultureInfo.InvariantCulture) + ".");
                            }
                            combined = ((combined << 1) | (combined >> 31)) ^ crc;
                            block++;
                        }
                        else if (magic == EndMagic)
                        {
                            uint storedCombined = reader.Read(32);
                            if (storedCombined != combined)
                            {
                                throw new InvalidDataException("bzip2: stream CRC is 0x" + combined.ToString("X8", System.Globalization.CultureInfo.InvariantCulture)
                                    + ", the stream says 0x" + storedCombined.ToString("X8", System.Globalization.CultureInfo.InvariantCulture) + ".");
                            }
                            reader.AlignToByte();
                            break;
                        }
                        else
                        {
                            throw new InvalidDataException("bzip2: expected a block or end-of-stream marker after block " + block + ", found 0x"
                                + magic.ToString("X12", System.Globalization.CultureInfo.InvariantCulture) + ".");
                        }
                    }
                    streams++;
                }
            }
            finally
            {
                if (tt != null)
                {
                    ArrayPool<uint>.Shared.Return(tt);
                }
            }
        }

        /// <summary>
        /// Reads one block's tables and symbols, undoing the Huffman, RUNA/RUNB and move-to-front
        /// stages. Leaves the BWT output bytes in the low 8 bits of <paramref name="tt"/>[0..count-1].
        /// </summary>
        private int ReadBlock(ref BitReader reader, uint[] tt, int blockMax, int block)
        {
            // Byte values used: 16 bits say which ranges of 16 are present, then 16 bits per present range.
            int inUseCount = 0;
            uint ranges = reader.Read(16);
            for (int i = 0; i < 16; i++)
            {
                if (((ranges >> (15 - i)) & 1) != 0)
                {
                    uint bits = reader.Read(16);
                    for (int j = 0; j < 16; j++)
                    {
                        if (((bits >> (15 - j)) & 1) != 0)
                        {
                            _seqToUnseq[inUseCount++] = (byte)(i * 16 + j);
                        }
                    }
                }
            }
            if (inUseCount == 0)
            {
                throw new InvalidDataException("bzip2: block " + block + " uses no byte values.");
            }
            int alphabet = inUseCount + 2;
            int endOfBlock = inUseCount + 1;

            int groups = (int)reader.Read(3);
            if (groups < 2 || groups > MaxGroups)
            {
                throw new InvalidDataException("bzip2: block " + block + " has " + groups + " Huffman tables; the format allows 2..6.");
            }
            int selectorCount = (int)reader.Read(15);
            if (selectorCount < 1)
            {
                throw new InvalidDataException("bzip2: block " + block + " has no selectors.");
            }

            // Selectors: each is a move-to-front index in unary (that many 1 bits, then a 0).
            Span<byte> order = stackalloc byte[MaxGroups];
            for (int g = 0; g < groups; g++)
            {
                order[g] = (byte)g;
            }
            int kept = selectorCount < MaxSelectors ? selectorCount : MaxSelectors;
            for (int i = 0; i < selectorCount; i++)
            {
                int index = 0;
                while (reader.Read(1) != 0)
                {
                    index++;
                    if (index >= groups)
                    {
                        throw new InvalidDataException("bzip2: block " + block + " selector " + i + " names table " + index + " of " + groups + ".");
                    }
                }
                if (i < kept)
                {
                    // Undo move-to-front on the table numbers.
                    byte table = order[index];
                    for (int k = index; k > 0; k--)
                    {
                        order[k] = order[k - 1];
                    }
                    order[0] = table;
                    _selectors[i] = table;
                }
            }

            // Code lengths: a 5-bit start, then per symbol "1x" steps (x=0 up one, x=1 down one) ended by a 0.
            for (int g = 0; g < groups; g++)
            {
                int length = (int)reader.Read(5);
                int baseIndex = g * MaxAlphabet;
                for (int s = 0; s < alphabet; s++)
                {
                    while (true)
                    {
                        if (length < 1 || length > MaxCodeLength)
                        {
                            throw new InvalidDataException("bzip2: block " + block + " table " + g + " gives symbol " + s + " a code length of " + length + "; the format allows 1..20.");
                        }
                        if (reader.Read(1) == 0)
                        {
                            break;
                        }
                        length += reader.Read(1) == 0 ? 1 : -1;
                    }
                    _codeLengths[baseIndex + s] = (byte)length;
                }
                BuildTable(g, alphabet, block);
            }

            // The symbols. Each group of 50 uses the table its selector names.
            Span<byte> mtf = _mtf;
            for (int i = 0; i < 256; i++)
            {
                mtf[i] = (byte)i;
            }
            Span<int> byteCount = _byteCount;
            byteCount.Clear();
            int count = 0;
            int selectorIndex = 0;
            int groupLeft = 0;
            int table0 = 0;
            int run = 0;
            int runWeight = 1;
            while (true)
            {
                if (groupLeft == 0)
                {
                    if (selectorIndex >= kept)
                    {
                        throw new InvalidDataException("bzip2: block " + block + " runs out of selectors (" + selectorCount + ").");
                    }
                    table0 = _selectors[selectorIndex++];
                    groupLeft = GroupSize;
                }
                groupLeft--;
                int symbol = DecodeSymbol(ref reader, table0, block);

                if (symbol <= 1)
                {
                    // RUNA (0) adds 1 x weight, RUNB (1) adds 2 x weight; the weight doubles each step.
                    if (runWeight >= MaxRunWeight)
                    {
                        throw new InvalidDataException("bzip2: block " + block + " has a run that is too long.");
                    }
                    run += (symbol + 1) * runWeight;
                    runWeight <<= 1;
                    continue;
                }

                if (run > 0)
                {
                    // A finished run repeats the byte at the front of the move-to-front list.
                    if (run > blockMax - count)
                    {
                        throw new InvalidDataException("bzip2: block " + block + " holds more than its " + blockMax + "-byte block size.");
                    }
                    byte value = _seqToUnseq[mtf[0]];
                    byteCount[value] += run;
                    tt.AsSpan(count, run).Fill(value);
                    count += run;
                    run = 0;
                    runWeight = 1;
                }

                if (symbol == endOfBlock)
                {
                    break;
                }

                // Move-to-front index symbol - 1: take that entry, move it to the front.
                int index = symbol - 1;
                byte entry = mtf[index];
                mtf.Slice(0, index).CopyTo(mtf.Slice(1));
                mtf[0] = entry;
                if (count >= blockMax)
                {
                    throw new InvalidDataException("bzip2: block " + block + " holds more than its " + blockMax + "-byte block size.");
                }
                byte b = _seqToUnseq[entry];
                byteCount[b]++;
                tt[count++] = b;
            }
            return count;
        }

        /// <summary>
        /// Undoes the BWT and the first-stage run length coding, writes the bytes to the output and
        /// returns the block CRC of what was written.
        /// </summary>
        private uint Untransform(uint[] tt, int count, int origPtr, Span<byte> destination, ref int written, int block)
        {
            if (origPtr >= count)
            {
                throw new InvalidDataException("bzip2: block " + block + " start pointer " + origPtr + " is outside its " + count + " bytes.");
            }

            // Inverse BWT: for each byte value, where its first copy goes in the sorted column; then
            // link each position to the next in the original text (upper 24 bits of tt).
            Span<int> start = stackalloc int[256];
            int sum = 0;
            for (int i = 0; i < 256; i++)
            {
                start[i] = sum;
                sum += _byteCount[i];
            }
            for (int i = 0; i < count; i++)
            {
                int b = (int)(tt[i] & 0xFF);
                tt[start[b]++] |= (uint)i << 8;
            }

            // Walk the links from the start pointer, undoing RLE1 as we go: after four equal bytes
            // the next byte is a count of extra copies.
            uint crc = 0xFFFFFFFF;
            int position = (int)(tt[origPtr] >> 8);
            int last = -1;
            int same = 0;
            int outPos = written;
            int outLength = destination.Length;
            uint[] crcTable = CrcTable;
            for (int k = 0; k < count; k++)
            {
                uint e = tt[position];
                byte b = (byte)e;
                position = (int)(e >> 8);
                if (same == 4)
                {
                    int copies = b;
                    if (copies > outLength - outPos)
                    {
                        throw TooSmall(destination.Length);
                    }
                    byte value = (byte)last;
                    destination.Slice(outPos, copies).Fill(value);
                    outPos += copies;
                    for (int c = 0; c < copies; c++)
                    {
                        crc = (crc << 8) ^ crcTable[(crc >> 24) ^ value];
                    }
                    same = 0;
                    last = -1;
                    continue;
                }
                if (b == last)
                {
                    same++;
                }
                else
                {
                    last = b;
                    same = 1;
                }
                if (outPos >= outLength)
                {
                    throw TooSmall(destination.Length);
                }
                destination[outPos++] = b;
                crc = (crc << 8) ^ crcTable[(crc >> 24) ^ b];
            }
            written = outPos;
            return ~crc;
        }

        /// <summary>
        /// Builds the canonical Huffman table for group <paramref name="g"/>: codes are given out in
        /// order of length, and within one length in order of symbol number.
        /// </summary>
        private void BuildTable(int g, int alphabet, int block)
        {
            int lengthBase = g * (MaxCodeLength + 1);
            Span<int> lengthCount = _lengthCount.AsSpan(lengthBase, MaxCodeLength + 1);
            Span<int> firstCode = _firstCode.AsSpan(lengthBase, MaxCodeLength + 1);
            Span<int> lengthOffset = _lengthOffset.AsSpan(lengthBase, MaxCodeLength + 1);
            ReadOnlySpan<byte> lengths = _codeLengths.AsSpan(g * MaxAlphabet, alphabet);
            Span<ushort> symbols = _symbols.AsSpan(g * MaxAlphabet, MaxAlphabet);
            Span<ushort> lookup = _lookup.AsSpan(g * LookupSize, LookupSize);

            lengthCount.Clear();
            int maxLength = 0;
            for (int s = 0; s < alphabet; s++)
            {
                int l = lengths[s];
                lengthCount[l]++;
                if (l > maxLength)
                {
                    maxLength = l;
                }
            }

            // A code set that needs more code space than exists cannot be decoded. (A set that
            // leaves space unused is allowed; reaching an unused code is an error when decoding.)
            int left = 1;
            for (int l = 1; l <= MaxCodeLength; l++)
            {
                left = (left << 1) - lengthCount[l];
                if (left < 0)
                {
                    throw new InvalidDataException("bzip2: block " + block + " table " + g + " has more codes than its code lengths allow.");
                }
            }

            int code = 0;
            int offset = 0;
            for (int l = 1; l <= MaxCodeLength; l++)
            {
                firstCode[l] = code;
                lengthOffset[l] = offset;
                offset += lengthCount[l];
                code = (code + lengthCount[l]) << 1;
            }

            // Symbols in canonical order, and the short codes into the one-step lookup.
            Span<int> next = stackalloc int[MaxCodeLength + 1];
            lengthOffset.CopyTo(next);
            lookup.Clear();
            for (int s = 0; s < alphabet; s++)
            {
                int l = lengths[s];
                int slot = next[l]++;
                symbols[slot] = (ushort)s;
                if (l <= LookupBits)
                {
                    int c = firstCode[l] + (slot - lengthOffset[l]);
                    int span = 1 << (LookupBits - l);
                    lookup.Slice(c << (LookupBits - l), span).Fill((ushort)((s << 5) | l));
                }
            }
            _maxLength[g] = maxLength;
        }

        /// <summary>
        /// Reads one Huffman-coded symbol with table <paramref name="g"/>.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private int DecodeSymbol(ref BitReader reader, int g, int block)
        {
            uint peek = reader.Peek20();
            ushort hit = _lookup[(g * LookupSize) + (int)(peek >> (MaxCodeLength - LookupBits))];
            if (hit != 0)
            {
                reader.Skip(hit & 31);
                return hit >> 5;
            }
            int lengthBase = g * (MaxCodeLength + 1);
            int maxLength = _maxLength[g];
            for (int l = LookupBits + 1; l <= maxLength; l++)
            {
                int code = (int)(peek >> (MaxCodeLength - l));
                uint rank = (uint)(code - _firstCode[lengthBase + l]);
                if (rank < (uint)_lengthCount[lengthBase + l])
                {
                    reader.Skip(l);
                    return _symbols[(g * MaxAlphabet) + _lengthOffset[lengthBase + l] + (int)rank];
                }
            }
            // Either the bits match no code, or the input ended inside the code.
            if (reader.BitsLeftInBuffer < maxLength)
            {
                // Fewer real bits than the longest code: the zero padding past the end was looked at.
                throw new InvalidDataException("bzip2: the stream ends early (truncated) inside block " + block + ".");
            }
            throw new InvalidDataException("bzip2: block " + block + " has a bit pattern that is not a code of table " + g + ".");
        }

        private static InvalidDataException TooSmall(int size)
        {
            return new InvalidDataException("bzip2: data decodes to more than the " + size + "-byte destination.");
        }

        private static uint[] BuildCrcTable()
        {
            // CRC-32, polynomial 0x04C11DB7, most significant bit first (format description, "CRC").
            uint[] table = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                uint c = i << 24;
                for (int k = 0; k < 8; k++)
                {
                    c = (c & 0x80000000) != 0 ? (c << 1) ^ 0x04C11DB7 : c << 1;
                }
                table[i] = c;
            }
            return table;
        }

        /// <summary>
        /// Reads bits most significant first. Bytes are loaded into a 64-bit buffer kept aligned to
        /// its top bit; peeking past the end of the input sees zero bits, but consuming a bit that
        /// is not in the input is an error (the stream was cut short).
        /// </summary>
        private ref struct BitReader
        {
            private readonly ReadOnlySpan<byte> _data;
            private int _next;
            private ulong _buffer;
            private int _bits;

            public BitReader(ReadOnlySpan<byte> data)
            {
                _data = data;
                _next = 0;
                _buffer = 0;
                _bits = 0;
            }

            /// <summary>
            /// Whole bytes not yet consumed (buffered plus unread).
            /// </summary>
            public readonly int BytesLeft => (_bits >> 3) + (_data.Length - _next);

            /// <summary>
            /// Real input bits held in the buffer.
            /// </summary>
            public readonly int BitsLeftInBuffer => _bits;

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public uint Read(int n)
            {
                if (_bits < n)
                {
                    Fill();
                    if (_bits < n)
                    {
                        throw Truncated();
                    }
                }
                uint value = (uint)(_buffer >> (64 - n));
                _buffer <<= n;
                _bits -= n;
                return value;
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public uint Peek20()
            {
                if (_bits < MaxCodeLength)
                {
                    Fill();
                }
                return (uint)(_buffer >> (64 - MaxCodeLength));
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public void Skip(int n)
            {
                if (n > _bits)
                {
                    throw Truncated();
                }
                _buffer <<= n;
                _bits -= n;
            }

            public void AlignToByte()
            {
                // The buffer is filled a whole byte at a time, so the bits of a part-used byte are _bits mod 8.
                int partial = _bits & 7;
                if (partial != 0)
                {
                    _buffer <<= partial;
                    _bits -= partial;
                }
            }

            private void Fill()
            {
                while (_bits <= 56 && _next < _data.Length)
                {
                    _buffer |= (ulong)_data[_next++] << (56 - _bits);
                    _bits += 8;
                }
            }

            private static InvalidDataException Truncated()
            {
                return new InvalidDataException("bzip2: the stream ends early (truncated).");
            }
        }
    }
}
