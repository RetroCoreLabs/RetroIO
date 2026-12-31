//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

namespace RetroIO.Storage.Formats.Atari.Partitions
{
    /// <summary>
    /// One partition of an Atari ST hard disk.
    /// </summary>
    internal sealed class AtariPartition
    {
        /// <summary>
        /// The kind of a partition with files of TOS, below 16 MB.
        /// </summary>
        internal const string SmallFiles = "GEM";

        /// <summary>
        /// The kind of a partition with files of TOS, from 16 MB.
        /// </summary>
        internal const string LargeFiles = "BGM";

        /// <summary>
        /// Gets the place in the table, from 1. TOS gives the letters from C in this order.
        /// </summary>
        public required int Number { get; init; }

        /// <summary>
        /// Gets the flags: bit 0 when the entry is in use, bit 7 when the machine can start from the partition.
        /// </summary>
        public required byte Flags { get; init; }

        /// <summary>
        /// Gets the three letters that tell the kind.
        /// </summary>
        public required string Id { get; init; }

        /// <summary>
        /// Gets the first sector of 512 bytes.
        /// </summary>
        public required long StartSector { get; init; }

        /// <summary>
        /// Gets the number of sectors of 512 bytes.
        /// </summary>
        public required long Sectors { get; init; }

        /// <summary>
        /// Gets the first byte.
        /// </summary>
        public long Start => StartSector * AtariPartitionTable.SectorSize;

        /// <summary>
        /// Gets the size in bytes.
        /// </summary>
        public long Size => Sectors * AtariPartitionTable.SectorSize;

        /// <summary>
        /// Gets a value indicating whether TOS keeps files in it.
        /// </summary>
        public bool HasFilesOfTos => Id == SmallFiles || Id == LargeFiles;
    }
}
