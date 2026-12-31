//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.IO;
using RetroIO.Storage.Core;
using RetroIO.Storage.Formats.FileSystems;
using RetroIO.Storage.Formats.Images;

namespace RetroIO.Storage.Formats.Drivers
{
    /// <summary>
    /// Reads the files on floppies of the Atari ST that were recorded with their copy protection (.stx, see <see cref="StxImage"/>).
    /// </summary>
    /// <remarks>
    /// Nothing is written: a changed sector would no longer fit the record of its track. A file with a sector that cannot be read gives
    /// an <see cref="IOException"/> that says which sector and why; the other files are not affected.
    /// </remarks>
    public sealed class AtariStxDriver : UnpackedImageDriver
    {
        private readonly PcFloppyDriver _disk;
        private StxImage? _image;

        /// <summary>
        /// Makes a driver without a disk in it.
        /// </summary>
        public AtariStxDriver()
            : this(new PcFloppyDriver())
        {
        }

        private AtariStxDriver(PcFloppyDriver disk)
            : base(disk) => _disk = disk;

        private protected override byte[] Unpack(Stream file, out bool writeProtected)
        {
            writeProtected = true;
            _image = StxImage.Read((offset, buffer) => ReadAt(file, offset, buffer));
            return Array.Empty<byte>(); // the sectors are read one by one, because some can be bad
        }

        private protected override void OpenInner(Stream sectors, bool readOnly) =>
            _disk.Open(new Sectors(_image!), new Fat12FileSystem { ReadsSecondTable = true });

        private protected override byte[]? Pack(byte[] sectors) => null;

        private static bool ReadAt(Stream file, long offset, byte[] buffer)
        {
            if (offset + buffer.Length > file.Length)
            {
                return false;
            }

            file.Position = offset;
            file.ReadExactly(buffer);
            return true;
        }

        /// <summary>
        /// The disk as the file system sees it.
        /// </summary>
        private sealed class Sectors : IBlockDevice
        {
            private readonly StxImage _image;

            internal Sectors(StxImage image) => _image = image;

            public int BlockSize => StxImage.SectorBytes;

            public uint TotalBlocks => _image.Sectors;

            public bool IsReadOnly => true;

            public bool IsMounted => true;

            public bool SupportsVariableGeometry => false;

            public void Mount(Stream imageStream, bool readOnly) => throw new NotSupportedException("This disk is open already");

            public int ReadBlock(BlockAddress address, Span<byte> buffer)
            {
                ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(address.LBA, TotalBlocks, nameof(address));
                _image.SectorAt(address.LBA).CopyTo(buffer);
                return BlockSize;
            }

            public void WriteBlock(BlockAddress address, ReadOnlySpan<byte> data) => throw new InvalidOperationException("Cannot write to read-only device");

            public BlockDeviceInfo GetBlockDeviceInfo()
            {
                return new BlockDeviceInfo
                {
                    AddressMode = BlockAddressMode.LBA,
                    BlockSize = BlockSize,
                    TotalBlocks = TotalBlocks,
                    TotalSize = (long)TotalBlocks * BlockSize,
                    GeometryDescription = "Atari ST floppy",
                };
            }

            public int GetBlocksPerTrack(int track) => throw new NotSupportedException("These blocks only have a number");

            public void Flush()
            {
            }

            public void Dispose()
            {
            }
        }
    }
}
