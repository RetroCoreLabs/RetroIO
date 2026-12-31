//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Buffers.Binary;
using RetroIO.Storage.Core;

namespace RetroIO.Storage.Formats.Images
{
    /// <summary>
    /// Makes the raw MFM track of an AmigaDOS floppy from its sectors, and finds the sectors in a raw track.
    /// </summary>
    /// <remarks>
    /// The layout is that of "The .ADF format FAQ" 1.14 by Laurent Clevy, sections 2.1 to 2.4, which takes it from the
    /// ROM Kernel Reference Manual: Libraries and Devices, appendix C. A track is a gap and 11 or 22 sectors with nothing
    /// between them. In a sector the odd bits of a field come first and then the even bits, so that a decoder only has to
    /// shift and mask.
    /// </remarks>
    public static class AmigaTrackCoder
    {
        /// <summary>
        /// The bytes in a sector.
        /// </summary>
        public const int SectorSize = 512;

        /// <summary>
        /// The sectors on a double density track.
        /// </summary>
        public const int DoubleDensitySectors = 11;

        /// <summary>
        /// The sectors on a high density track.
        /// </summary>
        public const int HighDensitySectors = 22;

        // One turn of a double density disk on a PAL machine: the colour clock divided by 7 clocks for a bit, 5 turns a
        // second and 8 bits in a byte. A high density disk turns at half the speed. As WinUAE, disk.cpp lines 79 to 84.
        private const int BytesPerTurn = 12668;

        private const ushort Sync = 0x4489;            // A1h with a clock bit left out, which data never gives
        private const uint DataBits = 0x55555555;

        // Longs of MFM in a sector, in order; every field is its odd bits and then its even bits.
        private const int SectorLongs = 272;
        private const int InfoLong = 2;                // after two zero bytes and two sync words
        private const int LabelLong = 4;
        private const int HeaderSumLong = 12;
        private const int DataSumLong = 14;
        private const int DataLong = 16;
        private const int DataLongs = SectorSize / 4;

        /// <summary>
        /// Makes one turn of a track.
        /// </summary>
        /// <param name="sectors">
        /// The 11 or 22 sectors of 512 bytes, sector 0 first.
        /// </param>
        /// <param name="track">
        /// The number written in every sector: the cylinder times 2, plus the side.
        /// </param>
        /// <returns>
        /// The track: the gap, then the sectors in order.
        /// </returns>
        /// <exception cref="ArgumentException">
        /// The data is not 11 or 22 sectors.
        /// </exception>
        public static FloppyTrack Encode(ReadOnlySpan<byte> sectors, int track)
        {
            int count = sectors.Length / SectorSize;
            if (sectors.Length % SectorSize != 0 || (count != DoubleDensitySectors && count != HighDensitySectors))
            {
                throw new ArgumentException("An Amiga track has 11 or 22 sectors of 512 bytes", nameof(sectors));
            }

            ArgumentOutOfRangeException.ThrowIfNegative(track);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(track, byte.MaxValue);
            byte[] bits = new byte[count / DoubleDensitySectors * BytesPerTurn];
            int gap = bits.Length - count * SectorLongs * 4;
            for (int sector = 0; sector < count; sector++)
            {
                EncodeSector(sectors.Slice(sector * SectorSize, SectorSize), track, sector, count - sector, bits.AsSpan(gap + sector * SectorLongs * 4, SectorLongs * 4));
            }

            AddClockBits(bits);
            return new FloppyTrack(bits, bits.Length * 8);
        }

        // Writes the data bits of a sector, without clock bits, and the sync words.
        private static void EncodeSector(ReadOnlySpan<byte> data, int track, int sector, int toGap, Span<byte> bits)
        {
            BinaryPrimitives.WriteUInt16BigEndian(bits.Slice(4), Sync);
            BinaryPrimitives.WriteUInt16BigEndian(bits.Slice(6), Sync);
            Split(bits, InfoLong, 1, 0, 0xFF000000u | (uint)(track << 16) | (uint)(sector << 8) | (uint)toGap);
            Split(bits, HeaderSumLong, 1, 0, SumOf(bits, InfoLong, HeaderSumLong)); // the label stays zero, as AmigaDOS writes it
            for (int i = 0; i < DataLongs; i++)
            {
                Split(bits, DataLong, DataLongs, i, BinaryPrimitives.ReadUInt32BigEndian(data.Slice(i * 4)));
            }

            Split(bits, DataSumLong, 1, 0, SumOf(bits, DataLong, SectorLongs));
        }

        // Puts one long of a field in its two places: odd bits in the first half of the field, even bits in the second.
        private static void Split(Span<byte> bits, int field, int longs, int index, uint value)
        {
            BinaryPrimitives.WriteUInt32BigEndian(bits.Slice((field + index) * 4), (value >> 1) & DataBits);
            BinaryPrimitives.WriteUInt32BigEndian(bits.Slice((field + longs + index) * 4), value & DataBits);
        }

        private static uint SumOf(ReadOnlySpan<byte> bits, int from, int to)
        {
            uint sum = 0;
            for (int i = from; i < to; i++)
            {
                sum ^= BinaryPrimitives.ReadUInt32BigEndian(bits.Slice(i * 4));
            }

            return sum & DataBits;
        }

        // A clock bit is 1 only between two data bits that are 0. The rule runs over the whole turn, also from its end
        // to its start; the sync words break it on purpose and stay as they are.
        private static void AddClockBits(Span<byte> bits)
        {
            uint previous = bits[^1] & 1u;
            for (int i = 0; i < bits.Length; i += 2)
            {
                uint word = BinaryPrimitives.ReadUInt16BigEndian(bits.Slice(i));
                if (word != Sync)
                {
                    word |= ~((word << 1) | (word >> 1) | (previous << 15)) & 0xAAAA;
                    BinaryPrimitives.WriteUInt16BigEndian(bits.Slice(i), (ushort)word);
                }

                previous = word & 1;
            }
        }

        /// <summary>
        /// Finds the sectors in one turn of a track.
        /// </summary>
        /// <param name="turn">
        /// The track. It can start at any bit, also in the middle of a sector.
        /// </param>
        /// <param name="track">
        /// The number the sectors must have: the cylinder times 2, plus the side.
        /// </param>
        /// <param name="sectors">
        /// Receives the data, sector 0 first; its length says how many sectors there must be.
        /// </param>
        /// <returns>
        /// <see langword="true"/> when every sector was found with right checksums. Otherwise the content of
        /// <paramref name="sectors"/> is not complete.
        /// </returns>
        public static bool TryDecode(FloppyTrack turn, int track, Span<byte> sectors)
        {
            ArgumentNullException.ThrowIfNull(turn);
            int count = sectors.Length / SectorSize;
            if (turn.BitCount < SectorLongs * 32)
            {
                return false;
            }

            uint found = 0;
            uint last = 0;
            for (int i = 0; i < turn.BitCount + 16; i++)
            {
                last = (last << 1) | BitAt(turn, i);
                if (i < 15 || (ushort)last != Sync || LongAt(turn, i + 1) >> 16 == Sync)
                {
                    continue; // no sync word, or not the last one of a row
                }

                DecodeSector(turn, i + 1, track, count, sectors, ref found);
            }

            return found == (1u << count) - 1;
        }

        // start is the bit after the sync words, where the info long begins.
        private static void DecodeSector(FloppyTrack turn, int start, int track, int count, Span<byte> sectors, ref uint found)
        {
            uint info = Join(turn, start, InfoLong, 1, 0);
            int sector = (int)(info >> 8) & 0xFF;
            if (info >> 24 != 0xFF || ((info >> 16) & 0xFF) != track || sector >= count
                || Sum(turn, start, InfoLong, HeaderSumLong) != Join(turn, start, HeaderSumLong, 1, 0)
                || Sum(turn, start, DataLong, SectorLongs) != Join(turn, start, DataSumLong, 1, 0))
            {
                return;
            }

            for (int i = 0; i < DataLongs; i++)
            {
                BinaryPrimitives.WriteUInt32BigEndian(sectors.Slice(sector * SectorSize + i * 4), Join(turn, start, DataLong, DataLongs, i));
            }

            found |= 1u << sector;
        }

        private static uint Join(FloppyTrack turn, int start, int field, int longs, int index)
        {
            uint odd = LongAt(turn, start + (field - InfoLong + index) * 32) & DataBits;
            uint even = LongAt(turn, start + (field - InfoLong + longs + index) * 32) & DataBits;
            return (odd << 1) | even;
        }

        private static uint Sum(FloppyTrack turn, int start, int from, int to)
        {
            uint sum = 0;
            for (int i = from; i < to; i++)
            {
                sum ^= LongAt(turn, start + (i - InfoLong) * 32);
            }

            return sum & DataBits;
        }

        private static uint BitAt(FloppyTrack turn, int bit)
        {
            bit %= turn.BitCount;
            return (uint)(turn.Bits[bit >> 3] >> (7 - (bit & 7))) & 1;
        }

        private static uint LongAt(FloppyTrack turn, int bit)
        {
            bit %= turn.BitCount;
            if (bit + 40 <= turn.BitCount)
            {
                ReadOnlySpan<byte> bytes = turn.Bits.AsSpan(bit >> 3, 5);
                ulong value = ((ulong)BinaryPrimitives.ReadUInt32BigEndian(bytes) << 8) | bytes[4];
                return (uint)(value >> (8 - (bit & 7)));
            }

            uint slow = 0; // over the end of the turn to its start
            for (int i = 0; i < 32; i++)
            {
                slow = (slow << 1) | BitAt(turn, bit + i);
            }

            return slow;
        }
    }
}
