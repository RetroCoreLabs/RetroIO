//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using RetroIO.Storage.Core;
using RetroIO.Storage.Local.BlockDevices;
using RetroIO.Storage.Local.BSD.Partitions;
using RetroIO.Storage.Local.Sun.Partitions;

namespace RetroIO.Storage.Local.Partitions
{
    /// <summary>
    /// Information about a detected partition.
    /// </summary>
    public class PartitionInfo
    {
        /// <summary>
        /// Partition identifier (e.g., "a", "0", "1").
        /// </summary>
        public string Id { get; set; } = "";

        /// <summary>
        /// Display text for UI (e.g., "a - V7-1K (2.11BSD) (7.8 MB)").
        /// </summary>
        public string DisplayText { get; set; } = "";

        /// <summary>
        /// Partition offset in sectors.
        /// </summary>
        public uint OffsetSectors { get; set; }

        /// <summary>
        /// Partition size in sectors.
        /// </summary>
        public uint SizeSectors { get; set; }

        /// <summary>
        /// Filesystem type code (BSD type code or MBR type code).
        /// </summary>
        public byte FileSystemTypeCode { get; set; }

        /// <summary>
        /// Partition table type (BSD, MBR, GPT).
        /// </summary>
        public PartitionTableType TableType { get; set; }

        /// <summary>
        /// Recommended URN for mounting this partition (e.g., "bsd:///images/disk.img#a").
        /// </summary>
        public string RecommendedUrn { get; set; } = "";

        /// <summary>
        /// Indicates if this partition is marked as bootable (MBR only).
        /// </summary>
        public bool IsBootable { get; set; }
    }

    /// <summary>
    /// Type of partition table detected.
    /// </summary>
    public enum PartitionTableType
    {
        /// <summary>
        /// No known partition table was found.
        /// </summary>
        Unknown = 0,
        /// <summary>
        /// A BSD disk label.
        /// </summary>
        BsdDiskLabel = 1,
        /// <summary>
        /// A PC master boot record.
        /// </summary>
        Mbr = 2,
        /// <summary>
        /// A GUID partition table.
        /// </summary>
        Gpt = 3,
        /// <summary>
        /// A Sun disk label.
        /// </summary>
        SunLabel = 4
    }

    /// <summary>
    /// Service for detecting partitions on disk images.
    /// Supports BSD disk labels, MBR, and GPT partition tables.
    /// </summary>
    public class PartitionDetectionService
    {
        /// <summary>
        /// Detects all partitions on a disk image file.
        /// </summary>
        /// <param name="imagePath">
        /// Path to disk image file.
        /// </param>
        /// <returns>
        /// List of detected partitions.
        /// </returns>
        public static List<PartitionInfo> DetectPartitions(string imagePath)
        {
            if (string.IsNullOrEmpty(imagePath))
                throw new ArgumentNullException(nameof(imagePath));

            using System.IO.FileStream file = new System.IO.FileStream(imagePath, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.Read);
            return DetectPartitions(file, imagePath);
        }

        /// <summary>
        /// Detects all partitions on a disk image held in a stream.
        /// </summary>
        /// <param name="image">
        /// The whole disk image; read from the start, its position is kept.
        /// </param>
        /// <param name="imageName">
        /// The image path or name, used only in the partition URNs; empty for a stream with no file.
        /// </param>
        /// <returns>
        /// List of detected partitions: a Sun label first, then a BSD label, then an MBR.
        /// </returns>
        public static List<PartitionInfo> DetectPartitions(System.IO.Stream image, string imageName)
        {
            ArgumentNullException.ThrowIfNull(image);

            // Try Sun disk label first (at sector 0)
            List<PartitionInfo> sunPartitions = DetectSunPartitions(image, imageName);
            if (sunPartitions.Count > 0)
                return sunPartitions;

            // Try BSD disk label (at sector 1)
            List<PartitionInfo> bsdPartitions = DetectBsdPartitions(image, imageName);
            if (bsdPartitions.Count > 0)
                return bsdPartitions;

            // Try MBR. GPT is not read yet.
            return DetectMbrPartitions(image, imageName);
        }

        /// <summary>
        /// Detects Sun disk label partitions.
        /// </summary>
        public static List<PartitionInfo> DetectSunPartitions(string imagePath)
        {
            using System.IO.FileStream file = new System.IO.FileStream(imagePath, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.Read);
            return DetectSunPartitions(file, imagePath);
        }

        /// <summary>
        /// Detects Sun disk label partitions in a disk image stream.
        /// </summary>
        /// <param name="image">
        /// The whole disk image; its position is kept.
        /// </param>
        /// <param name="imageName">
        /// The image path or name, used only in the partition URNs.
        /// </param>
        /// <returns>
        /// The partitions, or an empty list when there is no valid Sun label.
        /// </returns>
        public static List<PartitionInfo> DetectSunPartitions(System.IO.Stream image, string imageName)
        {
            List<PartitionInfo> partitions = new List<PartitionInfo>();
            List<PartitionMetadata> metadata = SunPartitionManager.Detect(image, imageName);
            for (int i = 0; i < metadata.Count; i++)
            {
                PartitionMetadata meta = metadata[i];
                partitions.Add(new PartitionInfo
                {
                    Id = meta.Id,
                    DisplayText = meta.DisplayText,
                    OffsetSectors = meta.OffsetSectors,
                    SizeSectors = meta.SizeSectors,
                    FileSystemTypeCode = meta.FileSystemTypeCode,
                    TableType = (PartitionTableType)meta.TableType, // Cast from Core enum to local enum
                    RecommendedUrn = meta.RecommendedUrn,
                    IsBootable = meta.IsBootable
                });
            }

            return partitions;
        }

        /// <summary>
        /// Detects BSD disk label partitions.
        /// </summary>
        public static List<PartitionInfo> DetectBsdPartitions(string imagePath)
        {
            using System.IO.FileStream file = new System.IO.FileStream(imagePath, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.Read);
            return DetectBsdPartitions(file, imagePath);
        }

        /// <summary>
        /// Detects BSD disk label partitions in a disk image stream.
        /// </summary>
        /// <param name="image">
        /// The whole disk image; its position is kept.
        /// </param>
        /// <param name="imageName">
        /// The image path or name, used only in the partition URNs.
        /// </param>
        /// <returns>
        /// The partitions, or an empty list when there is no valid BSD label.
        /// </returns>
        public static List<PartitionInfo> DetectBsdPartitions(System.IO.Stream image, string imageName)
        {
            long kept = image.Position;
            var partitions = new List<PartitionInfo>();

            try
            {
                var descriptor = new BlockDeviceDescriptor
                {
                    Name = "BSD Partition Detection",
                    BlockSize = 512,
                    AddressMode = BlockAddressMode.LBA,
                    TotalBlocks = (uint)(image.Length / 512)
                };

                var device = new GenericBlockDevice(descriptor);
                device.Mount(image, readOnly: true);

                var partMgr = new BsdPartitionManager(device);
                var diskLabel = partMgr.GetDiskLabel();

                if (diskLabel != null && diskLabel.IsValid())
                {
                    var bsdPartitions = partMgr.ListPartitions();
                    for (int i = 0; i < bsdPartitions.Count; i++)
                    {
                        var (letter, part) = bsdPartitions[i];
                        double sizeMB = (part.Size * 512.0) / (1024.0 * 1024.0);
                        string normalizedPath = imageName.Replace('\\', '/');

                        partitions.Add(new PartitionInfo
                        {
                            Id = letter.ToString(),
                            DisplayText = $"{letter} - {part.FileSystemTypeName} ({sizeMB:F1} MB)",
                            OffsetSectors = part.Offset,
                            SizeSectors = part.Size,
                            FileSystemTypeCode = part.FsType,
                            TableType = PartitionTableType.BsdDiskLabel,
                            RecommendedUrn = $"bsd:///{normalizedPath}#{letter}",
                            IsBootable = false // BSD partitions don't have bootable flag
                        });
                    }
                }
            }
            catch
            {
                // Failed to detect BSD partitions
            }
            finally
            {
                image.Position = kept;
            }

            return partitions;
        }

        /// <summary>
        /// Detects MBR partition table.
        /// </summary>
        public static List<PartitionInfo> DetectMbrPartitions(string imagePath)
        {
            using System.IO.FileStream file = new System.IO.FileStream(imagePath, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.Read);
            return DetectMbrPartitions(file, imagePath);
        }

        /// <summary>
        /// Detects an MBR partition table in a disk image stream.
        /// </summary>
        /// <param name="image">
        /// The whole disk image; its position is kept.
        /// </param>
        /// <param name="imageName">
        /// The image path or name, used only in the partition URNs.
        /// </param>
        /// <returns>
        /// The primary partitions, or an empty list when sector 0 has no 55h AAh signature.
        /// </returns>
        public static List<PartitionInfo> DetectMbrPartitions(System.IO.Stream image, string imageName)
        {
            long kept = image.Position;
            var partitions = new List<PartitionInfo>();

            try
            {
                System.IO.Stream fs = image;

                // MBR is at sector 0
                if (fs.Length < 512)
                    return partitions;

                fs.Seek(0, System.IO.SeekOrigin.Begin);
                byte[] mbrBytes = new byte[512];
                fs.ReadExactly(mbrBytes, 0, 512);

                // Check for MBR signature (0x55AA at offset 510)
                if (mbrBytes[510] != 0x55 || mbrBytes[511] != 0xAA)
                    return partitions;

                // Read 4 partition entries starting at offset 446
                for (int i = 0; i < 4; i++)
                {
                    int offset = 446 + (i * 16);

                    byte status = mbrBytes[offset + 0];          // Boot indicator
                    byte partType = mbrBytes[offset + 4];        // Partition type
                    uint lbaStart = BitConverter.ToUInt32(mbrBytes, offset + 8);
                    uint numSectors = BitConverter.ToUInt32(mbrBytes, offset + 12);

                    if (partType != 0 && numSectors > 0)
                    {
                        string fsType = GetMbrPartitionTypeName(partType);
                        double sizeMB = (numSectors * 512.0) / (1024.0 * 1024.0);
                        bool bootable = (status & 0x80) != 0;
                        string normalizedPath = imageName.Replace('\\', '/');

                        partitions.Add(new PartitionInfo
                        {
                            Id = i.ToString(),
                            DisplayText = $"{i + 1} - {fsType} ({sizeMB:F1} MB){(bootable ? " [Bootable]" : "")}",
                            OffsetSectors = lbaStart,
                            SizeSectors = numSectors,
                            FileSystemTypeCode = partType,
                            TableType = PartitionTableType.Mbr,
                            RecommendedUrn = $"img:///{normalizedPath}#{i}",
                            IsBootable = bootable
                        });
                    }
                }
            }
            catch
            {
                // Failed to detect MBR partitions
            }
            finally
            {
                image.Position = kept;
            }

            return partitions;
        }

        /// <summary>
        /// Gets friendly name for MBR partition type code.
        /// </summary>
        public static string GetMbrPartitionTypeName(byte type)
        {
            return type switch
            {
                0x00 => "Empty",
                0x01 => "FAT12",
                0x04 => "FAT16 <32M",
                0x05 => "Extended",
                0x06 => "FAT16",
                0x07 => "NTFS/exFAT",
                0x0B => "FAT32",
                0x0C => "FAT32 LBA",
                0x0E => "FAT16 LBA",
                0x0F => "Extended LBA",
                0x11 => "Hidden FAT12",
                0x14 => "Hidden FAT16 <32M",
                0x16 => "Hidden FAT16",
                0x1B => "Hidden FAT32",
                0x1C => "Hidden FAT32 LBA",
                0x1E => "Hidden FAT16 LBA",
                0x82 => "Linux Swap",
                0x83 => "Linux",
                0x85 => "Linux Extended",
                0x8E => "Linux LVM",
                0xA5 => "FreeBSD",
                0xA6 => "OpenBSD",
                0xA8 => "macOS UFS",
                0xA9 => "NetBSD",
                0xAB => "macOS Boot",
                0xEE => "GPT Protective",
                0xEF => "EFI System",
                _ => $"0x{type:X2}"
            };
        }
    }
}

