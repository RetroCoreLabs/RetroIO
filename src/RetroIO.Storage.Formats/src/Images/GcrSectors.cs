//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;

namespace RetroIO.Storage.Formats.Images
{
    /// <summary>
    /// Finds the sectors in a raw track of the Commodore 1541.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Each block on the track begins behind a sync mark: 10 or more one bits, which data never has. The first zero bit after it is the
    /// first bit of the block, so a block can begin inside a byte. Four bits of data are five bits on the disk. All bytes of a block:
    /// </para>
    /// <list type="table">
    /// <listheader><term>Block</term><description>Bytes</description></listheader>
    /// <item><term>Header</term><description>08h, checksum, sector, track, the disk ID (2 bytes, the last first), two times 0Fh</description></item>
    /// <item><term>Data</term><description>07h, 256 bytes, checksum, two times 0</description></item>
    /// </list>
    /// <para>
    /// A checksum is the exclusive or of the other bytes. The data of a sector is the block at the next sync mark after its header.
    /// Source: gcr.c of the emulator VICE (convert_sector_to_GCR, gcr_find_sync, gcr_read_sector). As VICE does, the disk ID is not compared.
    /// </para>
    /// </remarks>
    internal static class GcrSectors
    {
        internal const int SectorBytes = 256;
        private const int HeaderMark = 0x08;
        private const int DataMark = 0x07;
        private const int SyncBits = 10;
        private const int ByteBits = 10; // on the disk

        // The four bits that five bits on the disk stand for; -1 for the 16 that are never written.
        private static readonly sbyte[] s_values =
        {
            -1, -1, -1, -1, -1, -1, -1, -1, -1, 0x8, 0x0, 0x1, -1, 0xC, 0x4, 0x5,
            -1, -1, 0x2, 0x3, -1, 0xF, 0x6, 0x7, -1, 0x9, 0xA, 0xB, -1, 0xD, 0xE, -1,
        };

        /// <summary>
        /// The 256 bytes of a sector, or the reason why they cannot be read.
        /// </summary>
        internal readonly record struct Sector(byte[]? Data, string Problem);

        /// <summary>
        /// Finds all sectors of a track.
        /// </summary>
        /// <param name="bits">
        /// The raw track.
        /// </param>
        /// <param name="track">
        /// Its number. A header with another number is there for a copy protection, and the drive does not find it.
        /// </param>
        /// <returns>
        /// The sectors by number.
        /// </returns>
        internal static Dictionary<int, Sector> Find(ReadOnlySpan<byte> bits, int track)
        {
            Dictionary<int, Sector> sectors = new Dictionary<int, Sector>();
            List<int> blocks = FindBlocks(bits);
            Span<int> header = stackalloc int[6];
            for (int i = 0; i < blocks.Count; i++)
            {
                for (int j = 0; j < header.Length; j++)
                {
                    header[j] = ByteAt(bits, blocks[i] + j * ByteBits);
                }

                // The sector number is only believed when the header can be read.
                if (header[0] != HeaderMark || header[2] < 0 || header[3] != track)
                {
                    continue;
                }

                bool good = header[1] == (header[2] ^ header[3] ^ header[4] ^ header[5]);
                Sector sector = good ? ReadData(bits, blocks[(i + 1) % blocks.Count]) : new Sector(null, "has a header with a wrong checksum");

                // A number can be on the track twice; the one that can be read is the one with the files.
                if (!sectors.TryGetValue(header[2], out Sector earlier) || earlier.Data == null)
                {
                    sectors[header[2]] = sector;
                }
            }

            return sectors;
        }

        // The place of the first bit behind each sync mark, in the order they pass the head.
        private static List<int> FindBlocks(ReadOnlySpan<byte> bits)
        {
            List<int> blocks = new List<int>();
            int count = bits.Length * 8;
            int first = 0;
            while (first < count && BitAt(bits, first) == 1)
            {
                first++;
            }

            // One turn from a zero bit to the same zero bit, so a sync mark over the end of the track is seen whole and once.
            int ones = 0;
            for (int i = 1; first < count && i <= count; i++)
            {
                if (BitAt(bits, first + i) == 1)
                {
                    ones++;
                    continue;
                }

                if (ones >= SyncBits)
                {
                    blocks.Add((first + i) % count);
                }

                ones = 0;
            }

            return blocks;
        }

        private static Sector ReadData(ReadOnlySpan<byte> bits, int at)
        {
            if (ByteAt(bits, at) != DataMark)
            {
                return new Sector(null, "has no data block after its header");
            }

            byte[] data = new byte[SectorBytes];
            int sum = 0;
            for (int i = 0; i <= SectorBytes; i++)
            {
                int value = ByteAt(bits, at + (i + 1) * ByteBits);
                if (value < 0)
                {
                    return new Sector(null, "has bits that are no data at byte " + i);
                }

                sum ^= value; // with the checksum, the last one, it must come to 0
                if (i < SectorBytes)
                {
                    data[i] = (byte)value;
                }
            }

            return sum == 0 ? new Sector(data, string.Empty) : new Sector(null, "has a wrong checksum");
        }

        // A byte of data from ten bits, or -1 when they stand for nothing.
        private static int ByteAt(ReadOnlySpan<byte> bits, int at)
        {
            int raw = 0;
            for (int i = 0; i < ByteBits; i++)
            {
                raw = raw << 1 | BitAt(bits, at + i);
            }

            int high = s_values[raw >> 5];
            int low = s_values[raw & 0x1F];
            return high < 0 || low < 0 ? -1 : high << 4 | low;
        }

        // The track is a ring.
        private static int BitAt(ReadOnlySpan<byte> bits, int at)
        {
            at %= bits.Length * 8;
            return bits[at >> 3] >> (7 - (at & 7)) & 1;
        }
    }
}
