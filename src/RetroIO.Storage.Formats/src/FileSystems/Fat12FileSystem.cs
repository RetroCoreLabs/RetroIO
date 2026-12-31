//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Text;
using RetroIO.Storage.Core;

namespace RetroIO.Storage.Formats.FileSystems
{
    /// <summary>
    /// FAT12 filesystem implementation for PC floppy disks.
    /// Supports 360KB, 720KB, 1.2MB, 1.44MB, 2.88MB formats.
    /// Full read/write, including arbitrary-depth subdirectories.
    /// </summary>
    public class Fat12FileSystem : FatFileSystem
    {
        /// <summary>
        /// Makes a FAT12 file system that is not attached to a disk yet.
        /// </summary>
        public Fat12FileSystem()
            : base(0xFFF)
        {
        }

        /// <summary>
        /// Gets the file system type identifier: <c>FAT12</c>.
        /// </summary>
        public override string FileSystemType => "FAT12";

        /// <summary>
        /// Checks whether the device looks like a FAT12 volume.
        /// </summary>
        /// <remarks>
        /// The boot sector must end with <c>0x55 0xAA</c>. It is then accepted when the type field at offset
        /// <c>0x36</c> starts with <c>FAT12</c>, or when it has 512 bytes per sector and 1 to 8 sectors per
        /// cluster. That second test does not tell FAT12 apart from FAT16. The device is not changed. Any
        /// exception while reading gives <c>false</c>.
        /// </remarks>
        /// <param name="device">
        /// Block device to inspect.
        /// </param>
        /// <returns>
        /// <c>true</c> when the boot sector passes the checks; otherwise <c>false</c>.
        /// </returns>
        public override bool CanHandle(IBlockDevice device)
        {
            try
            {
                byte[] bootSector = new byte[512];
                device.ReadBlock(BlockAddress.FromLBA(0), bootSector);

                // Check boot signature
                if (bootSector[510] != 0x55 || bootSector[511] != 0xAA)
                {
                    return false;
                }

                // Check for FAT12 signature at offset 0x36
                string fsType = Encoding.ASCII.GetString(bootSector, 0x36, 8).Trim();
                if (fsType.StartsWith("FAT12"))
                {
                    return true;
                }

                // Alternative: Check bytes per sector and cluster size (FAT12 heuristic)
                ushort bytesPerSector = (ushort)(bootSector[11] | (bootSector[12] << 8));
                byte sectorsPerCluster = bootSector[13];

                if (bytesPerSector == 512 && sectorsPerCluster >= 1 && sectorsPerCluster <= 8)
                {
                    return true;
                }

                return false;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Formats a blank FAT12 filesystem onto <paramref name="device"/> — writes the boot
        /// sector, both zeroed FAT copies (with the reserved cluster-0/1 header entries set per
        /// spec), and a zeroed root directory. The device must already be mounted (writable) at
        /// the correct total size; this does not call <see cref="FatFileSystem.Initialize(IBlockDevice)"/> on the resulting
        /// filesystem — construct a fresh instance and call Initialize afterwards to mount it.
        /// </summary>
        /// <param name="device">
        /// The disk or partition, opened for writing.
        /// </param>
        /// <param name="totalSectors">
        /// The sectors of 512 bytes in it.
        /// </param>
        /// <param name="sectorsPerCluster">
        /// The sectors in a cluster.
        /// </param>
        /// <param name="reservedSectors">
        /// The sectors before the first table, the boot sector included.
        /// </param>
        /// <param name="numberOfFats">
        /// The copies of the table.
        /// </param>
        /// <param name="rootEntryCount">
        /// The entries in the top folder.
        /// </param>
        /// <param name="mediaDescriptor">
        /// The byte that tells the kind of disk: F8h for a hard disk, for a floppy the one of its size.
        /// </param>
        /// <param name="volumeLabel">
        /// The label, or an empty string.
        /// </param>
        /// <param name="sectorsPerTrack">
        /// The sectors on a track; 0 takes it from <paramref name="device"/>.
        /// </param>
        /// <param name="heads">
        /// The number of heads; 0 takes it from <paramref name="device"/>.
        /// </param>
        /// <param name="hiddenSectors">
        /// The sectors on the disk before this partition.
        /// </param>
        public static void Format(IBlockDevice device, uint totalSectors, byte sectorsPerCluster = 1,
            ushort reservedSectors = 1, byte numberOfFats = 2, ushort rootEntryCount = 224,
            byte mediaDescriptor = 0xF8, string volumeLabel = "",
            ushort sectorsPerTrack = 0, ushort heads = 0, uint hiddenSectors = 0)
        {
            if (totalSectors > 0xFFFF)
            {
                throw new ArgumentException(
                    $"FAT12 volumes must be 65535 sectors or fewer ({totalSectors} given) — use FAT16/32 for larger disks",
                    nameof(totalSectors));
            }

            WriteEmpty(device, new FatFormat
            {
                EntryBits = 12,
                TotalSectors = totalSectors,
                SectorsPerCluster = sectorsPerCluster,
                ReservedSectors = reservedSectors,
                NumberOfFats = numberOfFats,
                RootEntries = rootEntryCount,
                MediaDescriptor = mediaDescriptor,
                VolumeLabel = volumeLabel,
                SectorsPerTrack = sectorsPerTrack,
                Heads = heads,
                HiddenSectors = hiddenSectors,
            });
        }

        /// <summary>
        /// Writes an empty FAT12 file system.
        /// </summary>
        /// <param name="device">
        /// The disk, opened for writing.
        /// </param>
        /// <param name="format">
        /// What to write.
        /// </param>
        internal static void FormatAs(IBlockDevice device, FatFormat format) => WriteEmpty(device, format);

        private protected override int LargestSector => 512;

        // Two entries share 3 bytes: the even cluster has the low 12 bits, the odd one the high 12.
        private protected override uint GetEntry(byte[] table, uint cluster)
        {
            long at = cluster + cluster / 2;
            if (at + 1 >= table.Length)
            {
                return 0xFFF;
            }

            uint pair = (uint)(table[at] | (table[at + 1] << 8));
            return (cluster & 1) != 0 ? pair >> 4 : pair & 0xFFF;
        }

        private protected override void SetEntry(byte[] table, uint cluster, uint value)
        {
            long at = cluster + cluster / 2;
            uint pair = (uint)(table[at] | (table[at + 1] << 8));

            // The four bits of the neighbour stay.
            pair = (cluster & 1) != 0 ? (pair & 0x000F) | (value << 4) : (pair & 0xF000) | (value & 0xFFF);
            table[at] = (byte)pair;
            table[at + 1] = (byte)(pair >> 8);
        }
    }
}
