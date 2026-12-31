//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.IO;
using RetroIO.Storage.Core;

namespace RetroIO.Storage.Formats.BlockDevices
{
    /// <summary>
    /// A part of a disk image as numbered blocks, read from and written to the stream directly.
    /// </summary>
    /// <remarks>
    /// The other block devices hold the image in memory, which is right for a floppy. A hard disk of some gigabytes is
    /// read block by block here. The stream is not closed by this object.
    /// </remarks>
    public sealed class StreamBlockDevice : IBlockDevice
    {
        private readonly Stream _stream;
        private readonly long _offset;

        /// <summary>
        /// Makes the block device.
        /// </summary>
        /// <param name="stream">
        /// The image.
        /// </param>
        /// <param name="offset">
        /// The byte in the image where block 0 starts.
        /// </param>
        /// <param name="blockSize">
        /// The size of a block in bytes.
        /// </param>
        /// <param name="totalBlocks">
        /// The number of blocks.
        /// </param>
        /// <param name="readOnly">
        /// <see langword="true"/> to refuse every write.
        /// </param>
        /// <exception cref="InvalidDataException">
        /// The blocks do not all lie inside the image.
        /// </exception>
        public StreamBlockDevice(Stream stream, long offset, int blockSize, uint totalBlocks, bool readOnly)
        {
            ArgumentNullException.ThrowIfNull(stream);
            ArgumentOutOfRangeException.ThrowIfNegative(offset);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(blockSize);
            if (offset + (long)totalBlocks * blockSize > stream.Length)
            {
                throw new InvalidDataException($"The image ends at byte {stream.Length}, before the end of this part of it");
            }

            _stream = stream;
            _offset = offset;
            BlockSize = blockSize;
            TotalBlocks = totalBlocks;
            IsReadOnly = readOnly;
        }

        /// <inheritdoc/>
        public int BlockSize { get; }

        /// <inheritdoc/>
        public uint TotalBlocks { get; }

        /// <inheritdoc/>
        public bool IsReadOnly { get; }

        /// <inheritdoc/>
        public bool IsMounted => true;

        /// <inheritdoc/>
        public bool SupportsVariableGeometry => false;

        /// <summary>
        /// Not supported: the stream is given when the object is made.
        /// </summary>
        /// <param name="imageStream">
        /// Not used.
        /// </param>
        /// <param name="readOnly">
        /// Not used.
        /// </param>
        /// <exception cref="NotSupportedException">
        /// Always thrown.
        /// </exception>
        public void Mount(Stream imageStream, bool readOnly) => throw new NotSupportedException("This block device has its stream already");

        /// <inheritdoc/>
        public int ReadBlock(BlockAddress address, Span<byte> buffer)
        {
            _stream.Position = PlaceOf(address);
            _stream.ReadExactly(buffer.Slice(0, BlockSize));
            return BlockSize;
        }

        /// <inheritdoc/>
        public void WriteBlock(BlockAddress address, ReadOnlySpan<byte> data)
        {
            if (IsReadOnly)
            {
                throw new InvalidOperationException("Cannot write to read-only device");
            }

            if (data.Length != BlockSize)
            {
                throw new ArgumentException($"A block has {BlockSize} bytes, not {data.Length}", nameof(data));
            }

            _stream.Position = PlaceOf(address);
            _stream.Write(data);
        }

        private long PlaceOf(BlockAddress address)
        {
            if (address.Mode != BlockAddressMode.LBA)
            {
                throw new NotSupportedException("These blocks only have a number");
            }

            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(address.LBA, TotalBlocks, nameof(address));
            return _offset + (long)address.LBA * BlockSize;
        }

        /// <inheritdoc/>
        public BlockDeviceInfo GetBlockDeviceInfo()
        {
            return new BlockDeviceInfo
            {
                AddressMode = BlockAddressMode.LBA,
                BlockSize = BlockSize,
                TotalSize = (long)TotalBlocks * BlockSize,
                TotalBlocks = TotalBlocks,
                GeometryDescription = $"{TotalBlocks} blocks of {BlockSize} bytes",
            };
        }

        /// <inheritdoc/>
        public int GetBlocksPerTrack(int track) => throw new NotSupportedException("These blocks only have a number");

        /// <inheritdoc/>
        public void Flush() => _stream.Flush();

        /// <summary>
        /// Does nothing: the stream belongs to whoever gave it.
        /// </summary>
        public void Dispose()
        {
        }
    }
}
