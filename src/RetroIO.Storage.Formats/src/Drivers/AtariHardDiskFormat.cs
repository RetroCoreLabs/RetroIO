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
using RetroIO.Storage.Formats.BlockDevices;
using RetroIO.Storage.Formats.FileSystems;

namespace RetroIO.Storage.Formats.Drivers
{
    /// <summary>
    /// The file system in a partition of an Atari ST hard disk: FAT16, with sectors that are larger in a larger partition.
    /// </summary>
    /// <remarks>
    /// GEMDOS wants 2 sectors in a cluster. TOS before 1.04 takes at most 32,765 sectors, later ones about twice that. Sources:
    /// <c>mkfs.fat</c> (its option for Atari) and the page about FAT16 in TOS that it agrees with.
    /// </remarks>
    internal static class AtariHardDiskFormat
    {
        /// <summary>
        /// A partition of this size and above is of the kind BGM (XHDI specification).
        /// </summary>
        internal const long LargeFrom = 16 * 1024 * 1024;

        /// <summary>
        /// The smallest and the largest partition that is made here, with the free sector before it. A smaller one would have so few
        /// clusters that EmuTOS takes it for FAT12. The largest has nearly 65,531 sectors of 8192 bytes: 512 MB.
        /// </summary>
        internal const long SmallestSize = 5 * 1024 * 1024;
        internal const long LargestSize = 65531L * LargestSector / 65536 * 65536;

        private const int LargestSector = 8192;
        private const int SectorsForEveryTos = 32765;
        private const int MostSectors = 65531;

        /// <summary>
        /// Gives the size of the sectors in a partition of some size.
        /// </summary>
        /// <param name="partitionBytes">
        /// The size of the partition.
        /// </param>
        /// <returns>
        /// The bytes in a sector, or 0 when the partition is too small or too large.
        /// </returns>
        internal static int SectorSizeFor(long partitionBytes)
        {
            if (partitionBytes < SmallestSize - 512)
            {
                return 0;
            }

            int size = 512;
            while (size < LargestSector && partitionBytes / size > SectorsForEveryTos)
            {
                size *= 2;
            }

            return partitionBytes / size <= MostSectors ? size : 0;
        }

        /// <summary>
        /// Writes an empty file system.
        /// </summary>
        /// <param name="device">
        /// The partition, with the sector size from <see cref="SectorSizeFor"/>.
        /// </param>
        /// <param name="options">
        /// The choices of the user.
        /// </param>
        internal static void Format(IBlockDevice device, IReadOnlyDictionary<string, string> options)
        {
            Fat16FileSystem.FormatAs(device, new FatFormat
            {
                EntryBits = 16,
                BytesPerSector = device.BlockSize,
                TotalSectors = device.TotalBlocks,
                SectorsPerCluster = 2,
                ReservedSectors = 1,
                NumberOfFats = 2,
                RootEntries = 512,
                MediaDescriptor = 0xF8,
                VolumeLabel = PcFloppyDriverProvider.VolumeLabel.ValueIn(options),
                ForAtari = true,
            });
        }

        /// <summary>
        /// Looks for the files of TOS in a partition.
        /// </summary>
        /// <param name="boot">
        /// The first 512 bytes of the partition.
        /// </param>
        /// <param name="partitionBytes">
        /// The size of the partition.
        /// </param>
        /// <param name="sectorSize">
        /// Receives the size of the sectors.
        /// </param>
        /// <param name="sectors">
        /// Receives the number of sectors.
        /// </param>
        /// <param name="clusters">
        /// Receives the number of clusters.
        /// </param>
        /// <returns>
        /// Whether the numbers in the boot sector are possible.
        /// </returns>
        internal static bool TryRead(ReadOnlySpan<byte> boot, long partitionBytes, out int sectorSize, out uint sectors, out uint clusters)
        {
            sectorSize = boot[11] | boot[12] << 8;
            int perCluster = boot[13];
            int reserved = boot[14] | boot[15] << 8;
            int tables = boot[16];
            int rootEntries = boot[17] | boot[18] << 8;
            int perTable = boot[22] | boot[23] << 8;
            sectors = (uint)(boot[19] | boot[20] << 8);
            if (sectors == 0)
            {
                sectors = (uint)(boot[32] | boot[33] << 8 | boot[34] << 16) | (uint)boot[35] << 24;
            }

            clusters = 0;
            if (sectorSize is not (512 or 1024 or 2048 or 4096 or 8192 or 16384) || perCluster == 0 || perCluster > 128 || (perCluster & (perCluster - 1)) != 0
                || reserved == 0 || tables is not (1 or 2) || rootEntries == 0 || perTable == 0 || (long)sectors * sectorSize > partitionBytes)
            {
                return false;
            }

            long dataStart = reserved + (long)tables * perTable + (rootEntries * 32 + sectorSize - 1) / sectorSize;
            if (sectors <= dataStart)
            {
                return false;
            }

            clusters = (uint)((sectors - dataStart) / perCluster);
            return clusters is > 0 and < 65525;
        }

        /// <summary>
        /// Opens the files in a partition.
        /// </summary>
        /// <param name="image">
        /// The whole disk.
        /// </param>
        /// <param name="start">
        /// The first byte of the partition.
        /// </param>
        /// <param name="partitionBytes">
        /// The size of the partition.
        /// </param>
        /// <param name="readOnly">
        /// Whether changes are refused.
        /// </param>
        /// <param name="path">
        /// What comes before the paths of the files.
        /// </param>
        /// <returns>
        /// The files, or null when there are none that can be read.
        /// </returns>
        internal static FatFileSystem? Open(Stream image, long start, long partitionBytes, bool readOnly, string path)
        {
            byte[] boot = new byte[512];
            if (start + partitionBytes > image.Length || partitionBytes < boot.Length)
            {
                return null;
            }

            image.Position = start;
            image.ReadExactly(boot);
            if (!TryRead(boot, partitionBytes, out int sectorSize, out uint sectors, out uint clusters))
            {
                return null;
            }

            StreamBlockDevice device = new StreamBlockDevice(image, start, sectorSize, sectors, readOnly);
            FatFileSystem files = HasLargeEntries(device, boot, clusters) ? new Fat16FileSystem { PathOfPartition = path } : new Fat12FileSystem { PathOfPartition = path };
            try
            {
                files.Initialize(device);
            }
            catch (InvalidDataException)
            {
                return null;
            }

            return files;
        }

        // EmuTOS goes by the number of clusters, as DOS does. GEMDOS always uses 16 bits on a hard disk (mkfs.fat says so), so a small
        // partition can have them too: then the table has room for them, and its second entry is an end mark of 16 bits.
        private static bool HasLargeEntries(StreamBlockDevice device, byte[] boot, uint clusters)
        {
            if (clusters > 4084)
            {
                return true;
            }

            long tableBytes = (long)(boot[22] | boot[23] << 8) * device.BlockSize;
            byte[] table = new byte[device.BlockSize];
            device.ReadBlock(BlockAddress.FromLBA((uint)(boot[14] | boot[15] << 8)), table);
            return tableBytes >= (clusters + 2L) * 2 && table[2] == 0xFF && table[3] == 0xFF;
        }
    }
}
