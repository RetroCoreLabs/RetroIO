//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace RetroIO.Storage.Local.Amiga.Partitions
{
    /// <summary>
    /// One partition of an Amiga hard disk, as its PART block gives it.
    /// </summary>
    public sealed class AmigaPartition
    {
        /// <summary>
        /// Gets the place in the list, from 1.
        /// </summary>
        public required int Number { get; init; }

        /// <summary>
        /// Gets the device name without the colon, such as "DH0".
        /// </summary>
        public required string Name { get; init; }

        /// <summary>
        /// Gets the byte where the partition starts.
        /// </summary>
        public required long Start { get; init; }

        /// <summary>
        /// Gets the size in bytes.
        /// </summary>
        public required long Size { get; init; }

        /// <summary>
        /// Gets the size of a block of the file system in bytes: 512, or more when it uses several disk blocks as one.
        /// </summary>
        public required int BlockSize { get; init; }

        /// <summary>
        /// Gets the number of blocks kept for the boot blocks.
        /// </summary>
        public required int ReservedBlocks { get; init; }

        /// <summary>
        /// Gets the type of the file system, such as 444F5301h for DOS\1.
        /// </summary>
        public required uint FileSystemType { get; init; }

        /// <summary>
        /// Gets a value indicating whether the machine may start from it.
        /// </summary>
        public required bool IsBootable { get; init; }

        /// <summary>
        /// Gets the boot priority. The bootable partition with the highest is tried first.
        /// </summary>
        public required int BootPriority { get; init; }

        /// <summary>
        /// Gets the first cylinder.
        /// </summary>
        public required uint FirstCylinder { get; init; }

        /// <summary>
        /// Gets the last cylinder.
        /// </summary>
        public required uint LastCylinder { get; init; }

        /// <summary>
        /// Gets the type of the file system as people write it, such as "DOS\1".
        /// </summary>
        public string TypeName => NameOfType(FileSystemType);

        /// <summary>
        /// Writes a file system type the way people do: three characters and a number.
        /// </summary>
        /// <param name="type">
        /// The four bytes as one number.
        /// </param>
        /// <returns>
        /// Such as "DOS\1"; the number in hexadecimal when the bytes are not text.
        /// </returns>
        public static string NameOfType(uint type)
        {
            char[] text = new char[4];
            for (int i = 0; i < 4; i++)
            {
                text[i] = (char)(byte)(type >> (24 - 8 * i));
                if (i < 3 && (text[i] < ' ' || text[i] > '~'))
                {
                    return "0x" + type.ToString("X8", System.Globalization.CultureInfo.InvariantCulture);
                }
            }

            string last = text[3] >= ' ' && text[3] <= '~' ? text[3].ToString() : "\\" + (int)text[3];
            return new string(text, 0, 3) + last;
        }
    }

    /// <summary>
    /// The partition table of an Amiga hard disk: the Rigid Disk Block and the blocks that hang from it.
    /// </summary>
    /// <remarks>
    /// The layout is that of the include files <c>devices/hardblocks.h</c> and <c>dos/filehandler.h</c>, release 44, as
    /// described in <c>rigid-disk-block.md</c> of the Amiga Internals documents. A partition can only start and end at
    /// a cylinder.
    /// </remarks>
    public sealed class AmigaPartitionTable
    {
        /// <summary>
        /// The table must start in one of the first 16 blocks (RDB_LOCATION_LIMIT).
        /// </summary>
        public const int LocationLimit = 16;

        private const uint None = 0xFFFFFFFF;       // block number for "no block", because 0 is a real one
        private const uint RigidDiskId = 0x5244534B; // RDSK
        private const uint PartitionId = 0x50415254; // PART
        private const int SectorSize = 512;
        private const int MostPartitions = 1024;    // a list that runs in a circle must end somewhere

        private AmigaPartitionTable(IReadOnlyList<AmigaPartition> partitions)
        {
            Partitions = partitions;
        }

        /// <summary>
        /// Gets the partitions in the order of the table.
        /// </summary>
        public IReadOnlyList<AmigaPartition> Partitions { get; }

        /// <summary>
        /// Says whether a block is a Rigid Disk Block with a right checksum.
        /// </summary>
        /// <param name="block">
        /// The first 512 bytes of the block.
        /// </param>
        /// <returns>
        /// <see langword="true"/> when it is.
        /// </returns>
        public static bool IsRigidDiskBlock(ReadOnlySpan<byte> block) => IsBlock(block, RigidDiskId);

        /// <summary>
        /// Reads the table of a disk.
        /// </summary>
        /// <param name="image">
        /// The whole disk.
        /// </param>
        /// <returns>
        /// The table, or <see langword="null"/> when the disk has none.
        /// </returns>
        /// <exception cref="InvalidDataException">The table is damaged.</exception>
        public static AmigaPartitionTable? Read(Stream image)
        {
            ArgumentNullException.ThrowIfNull(image);
            byte[] block = new byte[SectorSize];
            for (int i = 0; i < LocationLimit; i++)
            {
                if (ReadAt(image, (long)i * SectorSize, block) && IsRigidDiskBlock(block))
                {
                    return new AmigaPartitionTable(ReadPartitions(image, block));
                }
            }

            return null;
        }

        private static List<AmigaPartition> ReadPartitions(Stream image, byte[] rigidDisk)
        {
            uint blockBytes = Long(rigidDisk, 16);
            if (blockBytes < SectorSize || blockBytes > 65536 || blockBytes % SectorSize != 0)
            {
                throw new InvalidDataException($"The partition table is damaged: it gives {blockBytes} bytes for a disk block");
            }

            List<AmigaPartition> partitions = new List<AmigaPartition>();
            uint next = Long(rigidDisk, 28);
            while (next != None)
            {
                byte[] block = new byte[SectorSize];
                if (partitions.Count == MostPartitions || !ReadAt(image, (long)next * blockBytes, block) || !IsBlock(block, PartitionId))
                {
                    throw new InvalidDataException($"The partition table is damaged: block {next} should describe partition {partitions.Count + 1}, and it does not");
                }

                partitions.Add(ReadPartition(block, partitions.Count + 1));
                next = Long(block, 16);
            }

            return partitions;
        }

        private static AmigaPartition ReadPartition(byte[] block, int number)
        {
            const int Environment = 128;            // the DOS environment vector: a count and then that many longs
            uint longs = Long(block, Environment);
            uint blockLongs = Long(block, Environment + 4);
            uint heads = Long(block, Environment + 12);
            uint perBlock = Math.Max(Long(block, Environment + 16), 1);
            uint perTrack = Long(block, Environment + 20);
            uint low = Long(block, Environment + 36);
            uint high = Long(block, Environment + 40);
            ulong perCylinder = (ulong)heads * perTrack;
            ulong blockSize = (ulong)blockLongs * 4 * perBlock;
            if (longs < 11 || blockLongs < 128 || blockSize > 65536 || perCylinder == 0 || perCylinder > uint.MaxValue || high < low)
            {
                throw new InvalidDataException($"The partition table is damaged: the place or size of partition {number} is not possible");
            }

            return new AmigaPartition
            {
                Number = number,
                Name = Encoding.Latin1.GetString(block, 37, Math.Min(block[36], (byte)31)),
                Start = checked((long)(low * perCylinder * blockLongs * 4)),
                Size = checked((long)((high - low + 1UL) * perCylinder * blockLongs * 4)),
                BlockSize = (int)blockSize,
                ReservedBlocks = (int)Math.Min(Long(block, Environment + 24), int.MaxValue),
                FileSystemType = longs >= 16 ? Long(block, Environment + 64) : 0x444F5300, // a short vector is older than the types
                IsBootable = (Long(block, 20) & 1) != 0,
                BootPriority = longs >= 15 ? (int)Long(block, Environment + 60) : 0,
                FirstCylinder = low,
                LastCylinder = high,
            };
        }

        // The same check for every block of the table: its four letters, and a sum of 0 over as many longs as it says.
        private static bool IsBlock(ReadOnlySpan<byte> block, uint id)
        {
            uint longs = block.Length >= SectorSize ? Long(block, 4) : 0;
            if (longs == 0 || longs > SectorSize / 4 || Long(block, 0) != id)
            {
                return false;
            }

            uint sum = 0;
            for (int i = 0; i < longs; i++)
            {
                sum = unchecked(sum + Long(block, 4 * i));
            }

            return sum == 0;
        }

        private static uint Long(ReadOnlySpan<byte> block, int at) => BinaryPrimitives.ReadUInt32BigEndian(block.Slice(at));

        private static bool ReadAt(Stream image, long offset, byte[] block)
        {
            if (offset + block.Length > image.Length)
            {
                return false;
            }

            image.Position = offset;
            image.ReadExactly(block, 0, block.Length);
            return true;
        }
    }
}
