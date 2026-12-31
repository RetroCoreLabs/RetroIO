//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

namespace RetroIO.Storage.Formats.FileSystems
{
    /// <summary>
    /// What an empty FAT file system is made of, see <see cref="FatFileSystem"/>.
    /// </summary>
    internal sealed class FatFormat
    {
        /// <summary>
        /// Gets the bits of one entry in the file allocation table: 12, 16 or 32.
        /// </summary>
        public required int EntryBits { get; init; }

        /// <summary>
        /// Gets the bytes in a sector of the file system. TOS makes them larger than those of the disk to reach a larger partition.
        /// </summary>
        public int BytesPerSector { get; init; } = 512;

        /// <summary>
        /// Gets the sectors in the whole file system.
        /// </summary>
        public required uint TotalSectors { get; init; }

        /// <summary>
        /// Gets the sectors in a cluster.
        /// </summary>
        public required byte SectorsPerCluster { get; init; }

        /// <summary>
        /// Gets the sectors before the first table, the boot sector included.
        /// </summary>
        public required uint ReservedSectors { get; init; }

        /// <summary>
        /// Gets the number of copies of the table.
        /// </summary>
        public required byte NumberOfFats { get; init; }

        /// <summary>
        /// Gets the entries in the fixed top folder; 0 for FAT32, which has none.
        /// </summary>
        public required ushort RootEntries { get; init; }

        /// <summary>
        /// Gets the byte that tells the kind of disk.
        /// </summary>
        public required byte MediaDescriptor { get; init; }

        /// <summary>
        /// Gets the sectors of one table, or 0 for as many as the clusters need.
        /// </summary>
        public uint SectorsPerFat { get; init; }

        /// <summary>
        /// Gets a value indicating whether the boot sector is made as the TOS of an Atari ST does it, and not as DOS does.
        /// </summary>
        public bool ForAtari { get; init; }

        /// <summary>
        /// Gets the sectors on a track, or 0 to take it from the disk.
        /// </summary>
        public ushort SectorsPerTrack { get; init; }

        /// <summary>
        /// Gets the number of heads, or 0 to take it from the disk.
        /// </summary>
        public ushort Heads { get; init; }

        /// <summary>
        /// Gets the sectors on the disk before this file system: where its partition starts, or 0.
        /// </summary>
        public uint HiddenSectors { get; init; }

        /// <summary>
        /// Gets the volume label, or an empty string for none.
        /// </summary>
        public required string VolumeLabel { get; init; }
    }
}
