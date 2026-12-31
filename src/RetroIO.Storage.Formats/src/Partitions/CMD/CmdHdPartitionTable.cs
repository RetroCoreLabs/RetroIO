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
using RetroIO.Storage.Core;

namespace RetroIO.Storage.Formats.Cmd.Partitions
{
    /// <summary>
    /// What a partition of a CMD hard disk holds: the type byte of its table entry.
    /// </summary>
    public enum CmdHdPartitionType : byte
    {
        /// <summary>
        /// Up to 255 tracks of 256 sectors, with folders.
        /// </summary>
        Native = 1,

        /// <summary>
        /// Laid out as a 1541 disk.
        /// </summary>
        Emulation1541 = 2,

        /// <summary>
        /// Laid out as a 1571 disk.
        /// </summary>
        Emulation1571 = 3,

        /// <summary>
        /// Laid out as a 1581 disk.
        /// </summary>
        Emulation1581 = 4,

        /// <summary>
        /// Laid out as a 1581 disk and meant for CP/M.
        /// </summary>
        Emulation1581Cpm = 5,

        /// <summary>
        /// Room for a printer buffer, which HD DOS never used.
        /// </summary>
        PrintBuffer = 6,

        /// <summary>
        /// Room for another operating system.
        /// </summary>
        Foreign = 7,

        /// <summary>
        /// Partition 0, with HD DOS and the partition table.
        /// </summary>
        System = 0xFF,
    }

    /// <summary>
    /// One partition of a CMD hard disk.
    /// </summary>
    public sealed class CmdHdPartition
    {
        /// <summary>
        /// Gets the partition number, 0 to 254: the place of its entry in the table.
        /// </summary>
        public required int Number { get; init; }

        /// <summary>
        /// Gets what the partition holds.
        /// </summary>
        public required CmdHdPartitionType Type { get; init; }

        /// <summary>
        /// Gets the 16 bytes of the name: PETSCII, filled up with A0h.
        /// </summary>
        public required byte[] Name { get; init; }

        /// <summary>
        /// Gets the first 512-byte sector, counted from the start of the disk.
        /// </summary>
        public required uint StartSector { get; init; }

        /// <summary>
        /// Gets the size in 512-byte sectors.
        /// </summary>
        public required uint SectorCount { get; init; }
    }

    /// <summary>
    /// The partition table of a CMD hard disk (.dhd file).
    /// </summary>
    /// <remarks>
    /// The disk image is the sectors of the SCSI disk, with nothing before or after.
    ///  - The system area starts at a multiple of 128 sectors. It is found by 16 bytes at 5F0h in it, as the
    ///    drive's boot ROM does (ROM $D107-$D1B9).
    ///  - Bytes 5E6h-5E7h: where the table starts in it, in units of 256 bytes, high byte first.
    ///  - The table is at most 32 linked blocks of eight 32-byte entries, linked as a directory is: byte 0 is 1 and
    ///    byte 1 the next block, or byte 0 is 0 in the last one.
    ///  - An entry: 2 the type, 5-20 the name, 21-23 the first sector, 29-31 the size, high byte first.
    ///
    /// Read in: VICE 3.9 manual, 17.12; CMD HD user's manual, the G-P command, which gives start and size as three
    /// bytes. Compared with three images made by HD-TOOLS and HD DOS 1.92.
    /// </remarks>
    public static class CmdHdPartitionTable
    {
        /// <summary>
        /// The distance between two places where the system area can start, in bytes.
        /// </summary>
        public const int SystemAreaStep = 128 * SectorSize;

        /// <summary>
        /// Where the signature is in the system area, in bytes.
        /// </summary>
        public const int SignatureOffset = 0x5F0;

        internal const int SectorSize = 512;
        internal const int BlockSize = 256;
        internal const int EntriesInBlock = 8;
        internal const int MostBlocks = 32;
        internal const int TablePlaceOffset = 0x5E6;

        // Places in an entry.
        internal const int TypeAt = 2;
        internal const int NameAt = 5;
        internal const int NameLength = 16;
        internal const int StartAt = 21;
        internal const int SizeAt = 29;

        private const int EntrySize = 32;

        // "CMD HD  " and eight bytes of 6502 code.
        internal static readonly byte[] s_signature = { 0x43, 0x4D, 0x44, 0x20, 0x48, 0x44, 0x20, 0x20, 0x8D, 0x03, 0x88, 0x8E, 0x02, 0x88, 0xEA, 0x60 };

        /// <summary>
        /// Whether these bytes are the signature of a system area.
        /// </summary>
        /// <param name="bytes">
        /// The 16 bytes at <see cref="SignatureOffset"/> in a possible system area.
        /// </param>
        /// <returns>
        /// <c>true</c> when they are.
        /// </returns>
        public static bool IsSignature(ReadOnlySpan<byte> bytes) => bytes.SequenceEqual(s_signature);

        /// <summary>
        /// Reads the partition table.
        /// </summary>
        /// <param name="image">
        /// The whole disk; its position is kept.
        /// </param>
        /// <returns>
        /// The partitions in use, the system partition too, or <c>null</c> when the disk has no system area.
        /// </returns>
        /// <exception cref="InvalidDataException">
        /// Thrown when the table is outside the disk or its blocks are linked wrongly.
        /// </exception>
        public static List<CmdHdPartition>? Read(Stream image)
        {
            ArgumentNullException.ThrowIfNull(image);
            long kept = image.Position;
            try
            {
                Blocks? blocks = ReadBlocks(image);
                return blocks == null ? null : EntriesOf(blocks);
            }
            finally
            {
                image.Position = kept;
            }
        }

        /// <summary>
        /// The table as it is on the disk.
        /// </summary>
        internal sealed class Blocks
        {
            /// <summary>
            /// Where the system area starts, in bytes.
            /// </summary>
            public required long SystemArea { get; init; }

            /// <summary>
            /// Where each block is, in bytes, in the order of the partition numbers.
            /// </summary>
            public List<long> Places { get; } = new List<long>();

            /// <summary>
            /// The blocks.
            /// </summary>
            public List<byte[]> Data { get; } = new List<byte[]>();

            /// <summary>
            /// Gives the entry of a partition.
            /// </summary>
            /// <param name="number">
            /// The partition number.
            /// </param>
            /// <returns>
            /// Its 32 bytes; the first two are the link of the block in every eighth entry.
            /// </returns>
            public Span<byte> Entry(int number) => Data[number / EntriesInBlock].AsSpan(number % EntriesInBlock * EntrySize, EntrySize);
        }

        /// <summary>
        /// Reads the blocks of the table.
        /// </summary>
        /// <param name="image">
        /// The whole disk.
        /// </param>
        /// <returns>
        /// The blocks, or null when the disk has no system area.
        /// </returns>
        /// <exception cref="InvalidDataException">
        /// Thrown when the table is outside the disk or its blocks are linked wrongly.
        /// </exception>
        internal static Blocks? ReadBlocks(Stream image)
        {
            long system = FindSystemArea(image);
            if (system < 0)
            {
                return null;
            }

            byte[] place = new byte[2];
            ReadAt(image, system + TablePlaceOffset, place);
            long table = system + BinaryPrimitives.ReadUInt16BigEndian(place) * BlockSize;
            Blocks blocks = new Blocks { SystemArea = system };
            int next = 0;
            while (blocks.Data.Count < MostBlocks)
            {
                if (next >= MostBlocks || table + (next + 1) * BlockSize > image.Length)
                {
                    throw new InvalidDataException("The partition table of this CMD hard disk leads to a block that is not in it. The disk is damaged.");
                }

                byte[] block = new byte[BlockSize];
                blocks.Places.Add(table + next * BlockSize);
                blocks.Data.Add(block);
                ReadAt(image, table + next * BlockSize, block);
                if (block[0] == 0)
                {
                    break;
                }

                next = block[1];
            }

            return blocks;
        }

        /// <summary>
        /// Reads the entries that are in use.
        /// </summary>
        /// <param name="blocks">
        /// The table.
        /// </param>
        /// <returns>
        /// The partitions by number, the system partition too.
        /// </returns>
        internal static List<CmdHdPartition> EntriesOf(Blocks blocks)
        {
            List<CmdHdPartition> partitions = new List<CmdHdPartition>();
            for (int number = 0; number < blocks.Data.Count * EntriesInBlock; number++)
            {
                Span<byte> entry = blocks.Entry(number);
                if (entry[TypeAt] != 0)
                {
                    partitions.Add(new CmdHdPartition
                    {
                        Number = number,
                        Type = (CmdHdPartitionType)entry[TypeAt],
                        Name = entry.Slice(NameAt, NameLength).ToArray(),
                        StartSector = ReadThree(entry.Slice(StartAt)),
                        SectorCount = ReadThree(entry.Slice(SizeAt)),
                    });
                }
            }

            return partitions;
        }

        private static long FindSystemArea(Stream image)
        {
            byte[] bytes = new byte[s_signature.Length];
            for (long area = 0; area + SignatureOffset + bytes.Length <= image.Length; area += SystemAreaStep)
            {
                ReadAt(image, area + SignatureOffset, bytes);
                if (IsSignature(bytes))
                {
                    return area;
                }
            }

            return -1;
        }

        internal static uint ReadThree(ReadOnlySpan<byte> bytes) => (uint)(bytes[0] << 16 | bytes[1] << 8 | bytes[2]);

        internal static void WriteThree(Span<byte> bytes, uint value)
        {
            bytes[0] = (byte)(value >> 16);
            bytes[1] = (byte)(value >> 8);
            bytes[2] = (byte)value;
        }

        internal static void ReadAt(Stream image, long offset, byte[] buffer)
        {
            image.Position = offset;
            image.ReadExactly(buffer, 0, buffer.Length);
        }
    }
}
