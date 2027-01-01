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
    /// Unpacks a file of an .lha archive that is packed with lh1, the oldest method with Huffman codes.
    /// </summary>
    /// <remarks>
    /// The format was read from the source of lhasa (github.com/fragglet/lhasa, lib/lh1_decoder.c). A command is a byte, or a copy
    /// of 3 to 60 bytes from up to 4096 bytes back. The codes of the commands are in <see cref="ChangingCodes"/>.
    /// </remarks>
    internal static class Lh1Unpacker
    {
        private const int ShortestCopy = 3;
        private const int LowDistanceBits = 6;

        /// <summary>
        /// Unpacks a file.
        /// </summary>
        /// <param name="packed">
        /// The packed data.
        /// </param>
        /// <param name="size">
        /// The length of the file.
        /// </param>
        /// <returns>
        /// The file.
        /// </returns>
        /// <exception cref="InvalidDataException">
        /// Thrown when the data is damaged.
        /// </exception>
        internal static byte[] Unpack(ReadOnlySpan<byte> packed, int size)
        {
            PackedBits bits = new PackedBits(packed);
            ChangingCodes codes = new ChangingCodes();
            byte[] data = new byte[size];
            int at = 0;
            while (at < size)
            {
                int command = codes.Next(ref bits);
                if (command < 256)
                {
                    data[at++] = (byte)command;
                    continue;
                }

                int distance = bits.Next(ChangingCodes.HighDistances) << LowDistanceBits;
                distance |= bits.Bits(LowDistanceBits);
                at = LzhUnpacker.Copy(data, at, distance, command - 256 + ShortestCopy);
            }

            return data;
        }
    }
}
