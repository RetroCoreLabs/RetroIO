//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using RetroIO.Storage.Core;
using RetroIO.Storage.Local.MBR.Structures;

namespace RetroIO.Storage.Local.MBR.Partitions
{
    /// <summary>
    /// Manages MBR (Master Boot Record) partitions and provides utilities for partition enumeration.
    /// </summary>
    public class MbrPartitionManager
    {
        private readonly IBlockDevice _device;
        private MbrPartitionTable? _partitionTable;

        /// <summary>
        /// Creates a partition manager for the given block device.
        /// </summary>
        /// <param name="device">
        /// The device that holds the MBR.
        /// </param>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="device"/> is null.
        /// </exception>
        public MbrPartitionManager(IBlockDevice device)
        {
            _device = device ?? throw new ArgumentNullException(nameof(device));
        }

        /// <summary>
        /// Reads and caches the MBR partition table.
        /// </summary>
        public MbrPartitionTable? GetPartitionTable()
        {
            if (_partitionTable != null)
                return _partitionTable;

            // No catch here: a disk that cannot be read is an error for the caller, not "no partitions"
            // (BUGS.md, partition finders hide read errors, 2026-12-24).
            // Read MBR (sector 0)
            byte[] mbrBytes = new byte[512];
            _device.ReadBlock(BlockAddress.FromLBA(0), mbrBytes);

            _partitionTable = MbrPartitionTable.Parse(mbrBytes);

            if (!_partitionTable.IsValid())
            {
                _partitionTable = null;
            }

            return _partitionTable;
        }

        /// <summary>
        /// Gets a specific partition by index (0-3).
        /// </summary>
        public MbrPartitionEntry? GetPartition(int index)
        {
            var table = GetPartitionTable();

            if (table == null || index < 0 || index >= 4)
                return null;

            var partition = table.Partitions[index];

            return partition.IsUnused ? null : partition;
        }

        /// <summary>
        /// Lists all non-empty partitions.
        /// </summary>
        public List<(int Index, MbrPartitionEntry Entry)> ListPartitions()
        {
            var table = GetPartitionTable();
            var result = new List<(int, MbrPartitionEntry)>();

            if (table == null)
                return result;

            for (int i = 0; i < 4; i++)
            {
                var partition = table.Partitions[i];

                if (!partition.IsUnused)
                {
                    result.Add((i, partition));
                }
            }

            return result;
        }

        /// <summary>
        /// Finds the first bootable partition.
        /// </summary>
        public (int Index, MbrPartitionEntry Entry)? FindBootablePartition()
        {
            var partitions = ListPartitions();

            for (int i = 0; i < partitions.Count; i++)
            {
                if (partitions[i].Entry.IsBootable)
                {
                    return partitions[i];
                }
            }

            return null;
        }

        /// <summary>
        /// Finds the partitions of a PC partition table in a disk image file.
        /// </summary>
        /// <remarks>
        /// Core's partition detector calls this by name through reflection; keep the name.
        /// </remarks>
        /// <param name="imagePath">
        /// Path to disk image file
        /// </param>
        /// <returns>
        /// The partitions, or an empty list when there is no file or no valid table.
        /// </returns>
        public static List<PartitionMetadata> DetectFromFile(string imagePath)
        {
            if (!System.IO.File.Exists(imagePath))
            {
                return new List<PartitionMetadata>();
            }

            using System.IO.FileStream file = System.IO.File.OpenRead(imagePath);
            return Detect(file, imagePath);
        }

        /// <summary>
        /// Finds the partitions of a PC partition table in a disk image stream.
        /// </summary>
        /// <param name="image">
        /// The whole disk image; its position is kept.
        /// </param>
        /// <param name="imageName">
        /// The image path or name, used only in the partition URNs.
        /// </param>
        /// <returns>
        /// The primary partitions, or an empty list when sector 0 has no 55h AAh signature. A read that fails
        /// is passed on, so a disk that cannot be read does not look like one without partitions.
        /// </returns>
        public static List<PartitionMetadata> Detect(System.IO.Stream image, string imageName)
        {
            if (image.Length < 512)
            {
                return new List<PartitionMetadata>();
            }

            long kept = image.Position;
            byte[] sector = new byte[512];
            try
            {
                image.Position = 0;
                image.ReadExactly(sector, 0, sector.Length);
            }
            finally
            {
                image.Position = kept;
            }

            return ToMetadata(MbrPartitionTable.Parse(sector), $"img:///{imageName.Replace('\\', '/')}");
        }

        /// <summary>
        /// Describes the used entries of a partition table.
        /// </summary>
        /// <remarks>
        /// The text counts from 1, as PC systems do (Microsoft PARTITION_INFORMATION: "1-based"; Linux hd(4):
        /// partitions 1 to 4 are the four entries, used or not). The id, which opens the partition, is the
        /// entry's place in the table and counts from 0; it is in saved image addresses, so it stays.
        /// </remarks>
        /// <param name="table">
        /// The table; one that is not valid gives an empty list.
        /// </param>
        /// <param name="imageUrn">
        /// The image's URN without a partition, or empty when it is not known.
        /// </param>
        /// <returns>
        /// One item for each used entry.
        /// </returns>
        internal static List<PartitionMetadata> ToMetadata(MbrPartitionTable table, string imageUrn)
        {
            List<PartitionMetadata> result = new List<PartitionMetadata>();
            if (!table.IsValid())
            {
                return result;
            }

            for (int i = 0; i < table.Partitions.Length; i++)
            {
                MbrPartitionEntry entry = table.Partitions[i];
                if (entry.IsUnused)
                {
                    continue;
                }

                double sizeMB = (entry.NumSectors * 512.0) / (1024.0 * 1024.0);
                result.Add(new PartitionMetadata
                {
                    Id = i.ToString(),
                    DisplayText = $"{i + 1} - {entry.TypeName} ({sizeMB:F1} MB){(entry.IsBootable ? " [Bootable]" : "")}",
                    OffsetSectors = entry.LbaStart,
                    SizeSectors = entry.NumSectors,
                    FileSystemTypeCode = entry.PartitionType,
                    TableType = PartitionTableType.Mbr,
                    RecommendedUrn = imageUrn.Length == 0 ? string.Empty : $"{imageUrn}#{i}",
                    IsBootable = entry.IsBootable
                });
            }

            return result;
        }
    }
}
