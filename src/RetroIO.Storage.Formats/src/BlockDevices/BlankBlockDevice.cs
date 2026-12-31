//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using RetroIO.Storage.Core;

namespace RetroIO.Storage.Formats.BlockDevices
{
    /// <summary>
    /// A new disk of zero bytes that only holds the blocks that were written, for making a blank image of any size.
    /// </summary>
    internal sealed class BlankBlockDevice : IBlockDevice
    {
        private const int WriteSize = 65536;

        private readonly Dictionary<uint, byte[]> _written = new Dictionary<uint, byte[]>();

        internal BlankBlockDevice(int blockSize, uint totalBlocks)
        {
            BlockSize = blockSize;
            TotalBlocks = totalBlocks;
        }

        /// <inheritdoc/>
        public int BlockSize { get; }

        /// <inheritdoc/>
        public uint TotalBlocks { get; }

        /// <inheritdoc/>
        public bool IsReadOnly => false;

        /// <inheritdoc/>
        public bool IsMounted => true;

        /// <inheritdoc/>
        public bool SupportsVariableGeometry => false;

        /// <inheritdoc/>
        public void Mount(Stream imageStream, bool readOnly) => throw new NotSupportedException("A blank disk has no image to read");

        /// <inheritdoc/>
        public int ReadBlock(BlockAddress address, Span<byte> buffer)
        {
            if (_written.TryGetValue(address.LBA, out byte[]? data))
            {
                data.CopyTo(buffer);
            }
            else
            {
                buffer.Slice(0, BlockSize).Clear();
            }

            return BlockSize;
        }

        /// <inheritdoc/>
        public void WriteBlock(BlockAddress address, ReadOnlySpan<byte> data)
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(address.LBA, TotalBlocks, nameof(address));
            _written[address.LBA] = data.Slice(0, BlockSize).ToArray();
        }

        /// <summary>
        /// Writes the whole disk, from the first block to the last.
        /// </summary>
        /// <param name="output">
        /// The stream; it does not have to be able to seek.
        /// </param>
        internal void WriteTo(Stream output)
        {
            uint[] blocks = new uint[_written.Count];
            _written.Keys.CopyTo(blocks, 0);
            Array.Sort(blocks);
            byte[] zeros = new byte[WriteSize];
            long done = 0;
            for (int i = 0; i <= blocks.Length; i++)
            {
                long next = (i < blocks.Length ? blocks[i] : TotalBlocks) * (long)BlockSize;
                while (done < next)
                {
                    int count = (int)Math.Min(next - done, WriteSize);
                    output.Write(zeros, 0, count);
                    done += count;
                }

                if (i < blocks.Length)
                {
                    output.Write(_written[blocks[i]], 0, BlockSize);
                    done += BlockSize;
                }
            }
        }

        /// <inheritdoc/>
        public BlockDeviceInfo GetBlockDeviceInfo() => new BlockDeviceInfo { BlockSize = BlockSize, TotalBlocks = TotalBlocks, TotalSize = (long)TotalBlocks * BlockSize };

        /// <inheritdoc/>
        public int GetBlocksPerTrack(int track) => throw new NotSupportedException("These blocks only have a number");

        /// <inheritdoc/>
        public void Flush()
        {
        }

        /// <inheritdoc/>
        public void Dispose()
        {
        }
    }
}
