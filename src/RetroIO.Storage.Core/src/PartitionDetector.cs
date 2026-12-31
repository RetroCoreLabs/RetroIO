//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Collections.Generic;

namespace RetroIO.Storage.Core
{
    /// <summary>
    /// Result of partition table detection.
    /// </summary>
    public class PartitionDetectionResult
    {
        /// <summary>
        /// Type of partition table detected.
        /// </summary>
        public PartitionTableType TableType { get; set; }

        /// <summary>
        /// List of detected partitions.
        /// </summary>
        public List<PartitionMetadata> Partitions { get; set; } = new List<PartitionMetadata>();

        /// <summary>
        /// True if partitions were detected.
        /// </summary>
        public bool HasPartitions => Partitions.Count > 0;

        /// <summary>
        /// Disk geometry information (if available).
        /// </summary>
        public string? GeometryInfo { get; set; }
    }

    /// <summary>
    /// Unified partition detection service.
    /// Auto-detects PARTITION TABLE formats: BSD Disk Labels, MBR, and GPT.
    ///
    /// IMPORTANT: This detects PARTITION TABLES, not filesystems.
    /// Partition tables divide a disk into partitions. Filesystems store files within partitions.
    ///
    /// Supported partition table formats:
    /// - BSD Disk Label: BSD-specific partition table (partitions a-h), stored at sector 1
    /// - MBR: PC Master Boot Record (partitions 0-3), stored at sector 0
    /// - GPT: GUID Partition Table (future support)
    ///
    /// For filesystem detection, see: IFileSystemDriverProvider implementations
    /// (V7DriverProvider for V7, FfsDriverProvider for FFS/UFS, etc.)
    /// </summary>
    public static class PartitionDetector
    {
        /// <summary>
        /// Detects partition table from a disk image file.
        /// Tries BSD first, then MBR, then GPT (future).
        /// </summary>
        /// <param name="imagePath">
        /// Path to disk image file
        /// </param>
        /// <returns>
        /// Detection result with partition metadata
        /// </returns>
        public static PartitionDetectionResult DetectFromFile(string imagePath)
        {
            // Try Sun disk label first (at sector 0, most distinctive magic)
            var sunPartitions = DetectSunPartitions(imagePath);
            if (sunPartitions.Count > 0)
            {
                return new PartitionDetectionResult
                {
                    TableType = PartitionTableType.SunLabel,
                    Partitions = sunPartitions
                };
            }

            // Try BSD disk label (at sector 1)
            var bsdPartitions = DetectBsdPartitions(imagePath);
            if (bsdPartitions.Count > 0)
            {
                return new PartitionDetectionResult
                {
                    TableType = PartitionTableType.BsdDiskLabel,
                    Partitions = bsdPartitions
                };
            }

            // Try MBR (at sector 0, but different format than Sun)
            var mbrPartitions = DetectMbrPartitions(imagePath);
            if (mbrPartitions.Count > 0)
            {
                return new PartitionDetectionResult
                {
                    TableType = PartitionTableType.Mbr,
                    Partitions = mbrPartitions
                };
            }

            // Try GPT (future support)
            // var gptPartitions = DetectGptPartitions(imagePath);
            // if (gptPartitions.Count > 0) { ... }

            // No partitions detected
            return new PartitionDetectionResult
            {
                TableType = PartitionTableType.Unknown,
                Partitions = new List<PartitionMetadata>()
            };
        }

        /// <summary>
        /// Detects BSD Disk Label partitions using reflection to avoid circular dependency.
        ///
        /// Note: BSD Disk Label is a PARTITION TABLE FORMAT (like MBR/GPT), not a filesystem.
        /// It divides a disk into partitions labeled 'a' through 'h', each potentially containing
        /// different filesystems (V7, FFS/UFS, swap, etc.)
        /// </summary>
        private static List<PartitionMetadata> DetectBsdPartitions(string imagePath)
        {
            // Calls RetroIO.Storage.Formats.BSD.Partitions.BsdPartitionManager.DetectFromFile()
            return CallFinder("RetroIO.Storage.Formats.BSD.Partitions.BsdPartitionManager", imagePath);
        }

        /// <summary>
        /// Detects Sun Disk Label partitions using reflection to avoid circular dependency.
        ///
        /// Note: Sun Disk Label is a PARTITION TABLE FORMAT used by SunOS/Solaris, not a filesystem.
        /// It is stored at sector 0 and divides a disk into partitions labeled 'a' through 'h'.
        /// </summary>
        private static List<PartitionMetadata> DetectSunPartitions(string imagePath)
        {
            // Calls RetroIO.Storage.Formats.Sun.Partitions.SunPartitionManager.DetectFromFile()
            return CallFinder("RetroIO.Storage.Formats.Sun.Partitions.SunPartitionManager", imagePath);
        }

        /// <summary>
        /// Detects MBR partitions using reflection to avoid circular dependency.
        /// </summary>
        private static List<PartitionMetadata> DetectMbrPartitions(string imagePath)
        {
            // Calls RetroIO.Storage.Formats.MBR.Partitions.MbrPartitionManager.DetectFromFile()
            return CallFinder("RetroIO.Storage.Formats.MBR.Partitions.MbrPartitionManager", imagePath);
        }

        /// <summary>
        /// Calls the static DetectFromFile of one partition finder in RetroIO.Storage.Formats.
        /// </summary>
        /// <remarks>
        /// Reflection is used because RetroIO.Storage.Formats references this assembly, so a direct
        /// reference back would be circular.
        /// Every failure comes through to the caller:
        ///  - the assembly cannot be loaded: the load error.
        ///  - the finder class or its method is missing, or returns the wrong type: an
        ///    InvalidOperationException naming it.
        ///  - the finder itself throws (for example the image cannot be opened): its own
        ///    exception, unwrapped, with its original stack.
        /// These used to be caught and turned into an empty list, so a disk that could not be
        /// read looked the same as a disk with no partition table.
        /// </remarks>
        /// <param name="typeName">
        /// Full name of the finder class.
        /// </param>
        /// <param name="imagePath">
        /// Path to the disk image file.
        /// </param>
        /// <returns>
        /// The partitions the finder found; empty when the image has no table of that kind.
        /// </returns>
        private static List<PartitionMetadata> CallFinder(string typeName, string imagePath)
        {
            System.Reflection.Assembly assembly = System.Reflection.Assembly.Load("RetroIO.Storage.Formats");
            System.Type? type = assembly.GetType(typeName);
            if (type == null)
                throw new System.InvalidOperationException($"Partition finder {typeName} not found in RetroIO.Storage.Formats.");

            System.Reflection.MethodInfo? method = type.GetMethod("DetectFromFile", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
            if (method == null)
                throw new System.InvalidOperationException($"Partition finder {typeName} has no public static DetectFromFile.");

            object? result;
            try
            {
                result = method.Invoke(null, new object[] { imagePath });
            }
            catch (System.Reflection.TargetInvocationException ex) when (ex.InnerException != null)
            {
                // Pass on the finder's own exception, not the reflection wrapper.
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }

            if (result is List<PartitionMetadata> partitions)
                return partitions;

            throw new System.InvalidOperationException($"Partition finder {typeName}.DetectFromFile returned {result?.GetType().FullName ?? "null"}, not a list of PartitionMetadata.");
        }
    }
}
