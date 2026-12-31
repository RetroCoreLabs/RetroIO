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
    /// The contents of one chain of linked CBM DOS blocks: a plain file, the data of a sequential GEOS
    /// file, or one record of a VLIR file.
    /// </summary>
    /// <param name="Data">
    /// 254 bytes for each block, the last block included whole.
    /// </param>
    /// <param name="Blocks">
    /// The number of blocks; 0 for a VLIR record without data.
    /// </param>
    /// <param name="Last">
    /// The second link byte of the last block: the index of the last byte in use. For a VLIR record with
    /// no blocks, the byte the index block holds: FFh for an empty record, 0 for one that does not exist.
    /// </param>
    internal readonly record struct BlockChain(byte[] Data, int Blocks, byte Last)
    {
        internal const int DataPerBlock = 254; // two bytes of each 256-byte block are the link

        /// <summary>
        /// Cuts a file's bytes into blocks. A file without bytes still takes one block.
        /// </summary>
        internal static BlockChain FromBytes(ReadOnlySpan<byte> bytes)
        {
            int blocks = Math.Max(1, (bytes.Length + DataPerBlock - 1) / DataPerBlock);
            byte[] data = new byte[blocks * DataPerBlock];
            bytes.CopyTo(data);
            return new BlockChain(data, blocks, (byte)(bytes.Length - (blocks - 1) * DataPerBlock + 1));
        }
    }
}
