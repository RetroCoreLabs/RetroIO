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
    /// The CRC-16 with the polynomial 8005h, lowest bit first, starting at 0. The checksum of .lha archives and of .dms floppies.
    /// </summary>
    internal static class Crc16
    {
        /// <summary>
        /// Calculates the checksum.
        /// </summary>
        /// <param name="data">
        /// The bytes.
        /// </param>
        /// <returns>
        /// The checksum.
        /// </returns>
        internal static ushort Of(ReadOnlySpan<byte> data)
        {
            int sum = 0;
            for (int i = 0; i < data.Length; i++)
            {
                sum ^= data[i];
                for (int bit = 0; bit < 8; bit++)
                {
                    sum = (sum & 1) != 0 ? sum >> 1 ^ 0xA001 : sum >> 1;
                }
            }

            return (ushort)sum;
        }
    }
}
