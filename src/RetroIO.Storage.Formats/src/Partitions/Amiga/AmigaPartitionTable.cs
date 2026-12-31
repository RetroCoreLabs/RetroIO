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
using RetroIO.Storage.Core;

namespace RetroIO.Storage.Formats.Amiga.Partitions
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

        internal const uint None = 0xFFFFFFFF;       // block number for "no block", because 0 is a real one
        internal const uint RigidDiskId = 0x5244534B; // RDSK
        internal const uint PartitionId = 0x50415254; // PART
        internal const int SectorSize = 512;
        internal const int EnvironmentAt = 128;     // the DOS environment vector in a PART block: a count and then that many longs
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
        /// <exception cref="InvalidDataException">
        /// The table is damaged.
        /// </exception>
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

        /// <summary>
        /// Writes the table of a new disk: the Rigid Disk Block in block 0 and a block for each partition after it.
        /// </summary>
        /// <param name="disk">
        /// The disk, or its first cylinders, in blocks of 512 bytes that are zero.
        /// </param>
        /// <param name="cylinders">
        /// The number of cylinders of the disk.
        /// </param>
        /// <param name="heads">
        /// The number of heads.
        /// </param>
        /// <param name="sectors">
        /// The number of blocks on a track.
        /// </param>
        /// <param name="partitions">
        /// The partitions. The cylinders before the first one are kept for the table.
        /// </param>
        internal static void WriteNew(IBlockDevice disk, uint cylinders, uint heads, uint sectors, IReadOnlyList<AmigaPartition> partitions)
        {
            uint firstCylinder = cylinders;
            for (int i = 0; i < partitions.Count; i++)
            {
                firstCylinder = Math.Min(firstCylinder, partitions[i].FirstCylinder);
                uint next = i + 1 < partitions.Count ? (uint)i + 2 : None;
                disk.WriteBlock(BlockAddress.FromLBA((uint)i + 1), DescribePartition(partitions[i], heads, sectors, next));
            }

            // The values that nothing on a disk image depends on are those of the worked example in rigid-disk-block.md.
            byte[] block = NewBlock(RigidDiskId);
            SetLong(block, 16, SectorSize);
            SetLong(block, 20, 0x17);                    // the typical flags of ADF FAQ 6.1: the last disk, and the name is filled in
            block.AsSpan(24, 40).Fill(0xFF);             // no lists
            SetLong(block, 28, partitions.Count > 0 ? 1 : None);
            SetLong(block, 64, cylinders);
            SetLong(block, 68, sectors);
            SetLong(block, 72, heads);
            SetLong(block, 76, 1);                       // interleave
            SetLong(block, 80, cylinders);               // where the heads are parked
            SetLong(block, 96, cylinders);               // no write precompensation
            SetLong(block, 100, cylinders);              // no reduced write current
            SetLong(block, 104, 3);                      // step rate
            SetLong(block, 132, firstCylinder * heads * sectors - 1);
            SetLong(block, 136, firstCylinder);
            SetLong(block, 140, cylinders - 1);
            SetLong(block, 144, heads * sectors);
            SetLong(block, 152, (uint)partitions.Count); // the highest block in use
            Encoding.Latin1.GetBytes("RetroIO ").CopyTo(block, 160);
            Encoding.Latin1.GetBytes("Disk image      ").CopyTo(block, 168);
            Encoding.Latin1.GetBytes("1.0 ").CopyTo(block, 184);
            SetSum(block);
            disk.WriteBlock(BlockAddress.FromLBA(0), block);
        }

        internal static byte[] DescribePartition(AmigaPartition partition, uint heads, uint sectors, uint next)
        {
            byte[] block = NewBlock(PartitionId);
            SetLong(block, 16, next);
            SetLong(block, 20, partition.IsBootable ? 1u : 0u);
            block[36] = (byte)partition.Name.Length;
            Encoding.Latin1.GetBytes(partition.Name).CopyTo(block, 37);
            uint[] environment =
            {
                16,                                      // longs that follow, up to the file system type
                SectorSize / 4,
                0,
                heads,
                (uint)(partition.BlockSize / SectorSize),
                sectors,
                (uint)partition.ReservedBlocks,
                0,
                0,
                partition.FirstCylinder,
                partition.LastCylinder,
                30,                                      // buffers; this and the next three as rdbtool writes them
                0,                                       // any kind of memory
                0xFFFFFF,                                // most bytes in one request
                0x7FFFFFFE,                              // every even address
                unchecked((uint)partition.BootPriority),
                partition.FileSystemType,
            };
            for (int i = 0; i < environment.Length; i++)
            {
                SetLong(block, 128 + 4 * i, environment[i]);
            }

            SetSum(block);
            return block;
        }

        private static byte[] NewBlock(uint id)
        {
            byte[] block = new byte[SectorSize];
            SetLong(block, 0, id);
            SetLong(block, 4, 64);                       // the sum is over the 256 bytes that are defined
            SetLong(block, 12, 7);                       // the usual SCSI address of the controller
            return block;
        }

        internal static void SetSum(byte[] block)
        {
            uint sum = 0;
            SetLong(block, 8, 0);
            uint longs = Long(block, 4);
            for (int i = 0; i < longs; i++)
            {
                sum = unchecked(sum + Long(block, 4 * i));
            }

            SetLong(block, 8, unchecked(0u - sum));
        }

        internal static void SetLong(byte[] block, int at, uint value) => BinaryPrimitives.WriteUInt32BigEndian(block.AsSpan(at), value);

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

        internal static AmigaPartition ReadPartition(byte[] block, int number)
        {
            const int Environment = EnvironmentAt;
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
        internal static bool IsBlock(ReadOnlySpan<byte> block, uint id)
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

        internal static uint Long(ReadOnlySpan<byte> block, int at) => BinaryPrimitives.ReadUInt32BigEndian(block.Slice(at));

        internal static bool ReadAt(Stream image, long offset, byte[] block)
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
