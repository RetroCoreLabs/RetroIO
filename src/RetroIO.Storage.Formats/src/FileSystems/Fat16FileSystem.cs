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
    /// FAT16 filesystem implementation for hard disks and large floppy disks.
    /// Supports volumes up to 2GB. Full read/write, including arbitrary-depth subdirectories.
    /// </summary>
    public class Fat16FileSystem : FatFileSystem
    {
        /// <summary>
        /// Makes a FAT16 file system that is not attached to a disk yet.
        /// </summary>
        public Fat16FileSystem()
            : base(0xFFFF)
        {
        }

        /// <summary>
        /// Gets the file system type identifier: <c>FAT16</c>.
        /// </summary>
        public override string FileSystemType => "FAT16";

        /// <summary>
        /// Checks whether the device looks like a FAT16 volume.
        /// </summary>
        /// <remarks>
        /// The boot sector must end with <c>0x55 0xAA</c>. It is then accepted when the type field at offset
        /// <c>0x36</c> starts with <c>FAT16</c>, or when the cluster count worked out from the boot sector is
        /// from 4085 to 65524. The device is not changed. Any exception while reading gives <c>false</c>.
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

                // Check for FAT16 signature at offset 0x36
                string fsType = Encoding.ASCII.GetString(bootSector, 0x36, 8).Trim();
                if (fsType.StartsWith("FAT16"))
                {
                    return true;
                }

                // Heuristic: Calculate cluster count to determine FAT type
                ushort bytesPerSector = (ushort)(bootSector[11] | (bootSector[12] << 8));
                byte sectorsPerCluster = bootSector[13];
                ushort reservedSectors = (ushort)(bootSector[14] | (bootSector[15] << 8));
                byte numberOfFATs = bootSector[16];
                ushort rootEntryCount = (ushort)(bootSector[17] | (bootSector[18] << 8));
                ushort totalSectors16 = (ushort)(bootSector[19] | (bootSector[20] << 8));
                ushort sectorsPerFAT = (ushort)(bootSector[22] | (bootSector[23] << 8));
                uint totalSectors32 = (uint)(bootSector[32] | (bootSector[33] << 8) | (bootSector[34] << 16) | (bootSector[35] << 24));

                uint totalSectors = totalSectors16 != 0 ? (uint)totalSectors16 : totalSectors32;
                uint rootDirSectors = ((uint)rootEntryCount * 32u + (uint)bytesPerSector - 1) / (uint)bytesPerSector;
                uint dataSectors = totalSectors - ((uint)reservedSectors + ((uint)numberOfFATs * (uint)sectorsPerFAT) + rootDirSectors);
                uint clusterCount = dataSectors / sectorsPerCluster;

                // FAT16: 4085 to 65524 clusters
                return clusterCount >= 4085 && clusterCount < 65525;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Formats a blank FAT16 filesystem onto <paramref name="device"/> — see
        /// <see cref="Fat12FileSystem.Format"/> for the shared design notes (this must not be
        /// called on an already-Initialize'd instance; construct a fresh instance afterwards).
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
        public static void Format(IBlockDevice device, uint totalSectors, byte sectorsPerCluster = 4,
            ushort reservedSectors = 1, byte numberOfFats = 2, ushort rootEntryCount = 512,
            byte mediaDescriptor = 0xF8, string volumeLabel = "",
            ushort sectorsPerTrack = 0, ushort heads = 0, uint hiddenSectors = 0)
        {
            WriteEmpty(device, new FatFormat
            {
                EntryBits = 16,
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
        /// Writes an empty FAT16 file system.
        /// </summary>
        /// <param name="device">
        /// The partition, opened for writing.
        /// </param>
        /// <param name="format">
        /// What to write.
        /// </param>
        internal static void FormatAs(IBlockDevice device, FatFormat format) => WriteEmpty(device, format);

        // TOS makes the sectors larger instead of the clusters: 8192 bytes for 512 MB. mkfs.fat also makes such disks with 16384.
        private protected override int LargestSector => 16384;

        private protected override uint GetEntry(byte[] table, uint cluster)
        {
            long at = cluster * 2L;
            return at + 1 >= table.Length ? 0xFFFF : (uint)(table[at] | (table[at + 1] << 8));
        }

        private protected override void SetEntry(byte[] table, uint cluster, uint value)
        {
            long at = cluster * 2L;
            table[at] = (byte)value;
            table[at + 1] = (byte)(value >> 8);
        }
    }
}
