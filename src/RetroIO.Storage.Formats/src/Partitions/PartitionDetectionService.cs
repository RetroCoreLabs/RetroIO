//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using RetroIO.Storage.Core;
using RetroIO.Storage.Formats.BSD.Partitions;
using RetroIO.Storage.Formats.MBR.Partitions;
using RetroIO.Storage.Formats.Sun.Partitions;

namespace RetroIO.Storage.Formats.Partitions
{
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
        public static List<PartitionMetadata> DetectPartitions(string imagePath)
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
        public static List<PartitionMetadata> DetectPartitions(System.IO.Stream image, string imageName)
        {
            ArgumentNullException.ThrowIfNull(image);

            // Try Sun disk label first (at sector 0)
            List<PartitionMetadata> sunPartitions = DetectSunPartitions(image, imageName);
            if (sunPartitions.Count > 0)
                return sunPartitions;

            // Try BSD disk label (at sector 1)
            List<PartitionMetadata> bsdPartitions = DetectBsdPartitions(image, imageName);
            if (bsdPartitions.Count > 0)
                return bsdPartitions;

            // Try MBR. GPT is not read yet.
            return DetectMbrPartitions(image, imageName);
        }

        /// <summary>
        /// Detects Sun disk label partitions.
        /// </summary>
        public static List<PartitionMetadata> DetectSunPartitions(string imagePath)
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
        public static List<PartitionMetadata> DetectSunPartitions(System.IO.Stream image, string imageName)
        {
            return SunPartitionManager.Detect(image, imageName);
        }

        /// <summary>
        /// Detects BSD disk label partitions.
        /// </summary>
        public static List<PartitionMetadata> DetectBsdPartitions(string imagePath)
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
        public static List<PartitionMetadata> DetectBsdPartitions(System.IO.Stream image, string imageName)
        {
            return BsdPartitionManager.Detect(image, imageName);
        }

        /// <summary>
        /// Detects MBR partition table.
        /// </summary>
        public static List<PartitionMetadata> DetectMbrPartitions(string imagePath)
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
        public static List<PartitionMetadata> DetectMbrPartitions(System.IO.Stream image, string imageName)
        {
            return MbrPartitionManager.Detect(image, imageName);
        }
    }
}

