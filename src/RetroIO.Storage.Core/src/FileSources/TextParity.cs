//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Numerics;

namespace RetroIO.Storage.Core.FileSources
{
    /// <summary>
    /// Even parity in bit 7 of text bytes, as SINTRAN III stores text: bit 7 is set when the low
    /// seven bits hold an odd number of ones, so every byte holds an even number of ones.
    /// </summary>
    /// <remarks>
    /// Used by <see cref="FileCopy"/> for a source that declares a
    /// <see cref="FileSystemCapabilities.TextParityKey"/>. The same rule as ndmonlib's
    /// <c>ndparity</c> tool (sibling repository ndmonlib), which puts the bit on a host text file
    /// before it is copied into a SINTRAN user folder.
    /// <para>
    /// Also used by the COSMOS file server's store (FolderFileStore), whose clients are SINTRAN
    /// machines. The Econet and TNFS file servers do not use it: their clients are Acorn and 8-bit
    /// home computers, which never read SINTRAN's parity bit, so they get the host bytes as they are.
    /// </para>
    /// </remarks>
    public static class TextParity
    {
        /// <summary>
        /// Tells whether every byte has even parity over all eight bits.
        /// </summary>
        /// <param name="bytes">
        /// The file's bytes.
        /// </param>
        /// <returns>
        /// <c>true</c> when every byte holds an even number of ones (an empty file too);
        /// <c>false</c> at the first byte that holds an odd number.
        /// </returns>
        public static bool IsEvenThroughout(ReadOnlySpan<byte> bytes)
        {
            for (int i = 0; i < bytes.Length; i++)
            {
                if ((BitOperations.PopCount(bytes[i]) & 1) != 0)
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Finds the first byte that has bit 7 set.
        /// </summary>
        /// <param name="bytes">
        /// The file's bytes.
        /// </param>
        /// <returns>
        /// The offset of that byte, or -1 when every byte is 7-bit.
        /// </returns>
        public static int FirstEightBitByte(ReadOnlySpan<byte> bytes)
        {
            for (int i = 0; i < bytes.Length; i++)
            {
                if ((bytes[i] & 0x80) != 0)
                {
                    return i;
                }
            }

            return -1;
        }

        /// <summary>
        /// Takes bit 7 off every byte.
        /// </summary>
        /// <param name="bytes">
        /// The bytes, changed in place.
        /// </param>
        public static void Strip(Span<byte> bytes)
        {
            for (int i = 0; i < bytes.Length; i++)
            {
                bytes[i] = (byte)(bytes[i] & 0x7F);
            }
        }

        /// <summary>
        /// Sets bit 7 of every byte so that the byte holds an even number of ones.
        /// </summary>
        /// <param name="bytes">
        /// The bytes, changed in place. Bit 7 of each is replaced by the parity of the low seven.
        /// </param>
        public static void Add(Span<byte> bytes)
        {
            for (int i = 0; i < bytes.Length; i++)
            {
                int low = bytes[i] & 0x7F;
                bytes[i] = (byte)((BitOperations.PopCount((uint)low) & 1) != 0 ? low | 0x80 : low);
            }
        }
    }
}
