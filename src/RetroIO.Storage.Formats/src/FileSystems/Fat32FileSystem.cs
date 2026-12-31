//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Buffers.Binary;
using System.Text;
using RetroIO.Storage.Core;

namespace RetroIO.Storage.Formats.FileSystems
{
    /// <summary>
    /// FAT32 filesystem implementation for hard disks and large volumes.
    /// Supports volumes up to 2TB. Full read/write, including arbitrary-depth subdirectories.
    /// Unlike FAT12/16, the root directory is itself just a regular cluster chain — no
    /// fixed-size special case is needed here.
    /// </summary>
    public class Fat32FileSystem : FatFileSystem
    {
        /// <summary>
        /// Makes a FAT32 file system that is not attached to a disk yet.
        /// </summary>
        public Fat32FileSystem()
            : base(0x0FFFFFFF)
        {
        }

        /// <summary>
        /// Gets the file system type identifier: <c>FAT32</c>.
        /// </summary>
        public override string FileSystemType => "FAT32";

        /// <summary>
        /// Checks whether the device looks like a FAT32 volume.
        /// </summary>
        /// <remarks>
        /// The boot sector must end with <c>0x55 0xAA</c>. It is then accepted when the type field at offset
        /// <c>0x52</c> starts with <c>FAT32</c>, or when it has no fixed root entries, a non-zero 32-bit FAT size,
        /// and a cluster count of 65525 or more. The device is not changed. Any exception while reading gives <c>false</c>.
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

                if (bootSector[510] != 0x55 || bootSector[511] != 0xAA)
                {
                    return false;
                }

                string fsType = Encoding.ASCII.GetString(bootSector, 0x52, 8).Trim();
                if (fsType.StartsWith("FAT32"))
                {
                    return true;
                }

                ushort bytesPerSector = (ushort)(bootSector[11] | (bootSector[12] << 8));
                byte sectorsPerCluster = bootSector[13];
                ushort reservedSectors = (ushort)(bootSector[14] | (bootSector[15] << 8));
                byte numberOfFATs = bootSector[16];
                ushort rootEntryCount = (ushort)(bootSector[17] | (bootSector[18] << 8));
                uint totalSectors32 = (uint)(bootSector[32] | (bootSector[33] << 8) | (bootSector[34] << 16) | (bootSector[35] << 24));
                uint sectorsPerFAT32 = (uint)(bootSector[36] | (bootSector[37] << 8) | (bootSector[38] << 16) | (bootSector[39] << 24));

                if (rootEntryCount != 0)
                {
                    return false;
                }

                if (sectorsPerFAT32 == 0)
                {
                    return false;
                }

                uint dataSectors = totalSectors32 - (reservedSectors + (numberOfFATs * sectorsPerFAT32));
                uint clusterCount = dataSectors / sectorsPerCluster;

                return clusterCount >= 65525;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Formats a blank FAT32 filesystem onto <paramref name="device"/> — see
        /// <see cref="Fat12FileSystem.Format"/> for the shared design notes. Unlike FAT12/16,
        /// FAT32 has no fixed root directory area: root cluster 2 is preallocated and marked
        /// end-of-chain in both FAT copies, exactly like any other directory (this codebase does
        /// not write an FSInfo sector — it's an optional performance hint per the FAT32 spec, not
        /// required for a volume to be valid, and this reader never consults one).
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
        public static void Format(IBlockDevice device, uint totalSectors, byte sectorsPerCluster = 8,
            uint reservedSectors = 32, byte numberOfFats = 2, byte mediaDescriptor = 0xF8, string volumeLabel = "",
            ushort sectorsPerTrack = 0, ushort heads = 0, uint hiddenSectors = 0)
        {
            WriteEmpty(device, new FatFormat
            {
                EntryBits = 32,
                TotalSectors = totalSectors,
                SectorsPerCluster = sectorsPerCluster,
                ReservedSectors = reservedSectors,
                NumberOfFats = numberOfFats,
                RootEntries = 0,
                MediaDescriptor = mediaDescriptor,
                VolumeLabel = volumeLabel,
                SectorsPerTrack = sectorsPerTrack,
                Heads = heads,
                HiddenSectors = hiddenSectors,
            });
        }

        private protected override bool TopFolderIsChain => true;

        // Only the low 28 bits of an entry are the cluster; the other four are kept as they are.
        private protected override uint GetEntry(byte[] table, uint cluster)
        {
            long at = cluster * 4L;
            return at + 3 >= table.Length ? 0x0FFFFFFF : BinaryPrimitives.ReadUInt32LittleEndian(table.AsSpan((int)at)) & 0x0FFFFFFF;
        }

        private protected override void SetEntry(byte[] table, uint cluster, uint value)
        {
            Span<byte> entry = table.AsSpan((int)(cluster * 4L));
            uint kept = BinaryPrimitives.ReadUInt32LittleEndian(entry) & 0xF0000000;
            BinaryPrimitives.WriteUInt32LittleEndian(entry, kept | (value & 0x0FFFFFFF));
        }

        // The label is there when the byte before it, the mark of the longer boot sector, is 29h.
        private protected override string LabelInBootSector(byte[] bootSector)
        {
            return bootSector[0x42] == 0x29 ? Encoding.ASCII.GetString(bootSector, 0x47, 11).Trim() : string.Empty;
        }
    }
}
