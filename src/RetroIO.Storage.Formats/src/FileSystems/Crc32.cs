//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;

namespace RetroIO.Storage.Formats.FileSystems
{
    /// <summary>
    /// The checksum CRC-32 of zip, gzip and .lzx archives (RFC 1952, 8): polynomial EDB88320h, lowest bit first.
    /// </summary>
    internal static class Crc32
    {
        private static readonly uint[] Table = MakeTable();

        /// <summary>
        /// Makes the checksum of data.
        /// </summary>
        /// <param name="data">
        /// The data.
        /// </param>
        /// <returns>
        /// The checksum.
        /// </returns>
        internal static uint Of(ReadOnlySpan<byte> data)
        {
            uint sum = uint.MaxValue;
            for (int i = 0; i < data.Length; i++)
            {
                sum = Table[(byte)(sum ^ data[i])] ^ sum >> 8;
            }

            return ~sum;
        }

        private static uint[] MakeTable()
        {
            uint[] table = new uint[256];
            for (uint i = 0; i < table.Length; i++)
            {
                uint value = i;
                for (int bit = 0; bit < 8; bit++)
                {
                    value = (value & 1) != 0 ? value >> 1 ^ 0xEDB88320 : value >> 1;
                }

                table[i] = value;
            }

            return table;
        }
    }
}
