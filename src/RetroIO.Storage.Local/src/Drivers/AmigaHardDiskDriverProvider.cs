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
using RetroIO.Storage.Local.Amiga.Partitions;
using RetroIO.Storage.Local.BlockDevices;
using RetroIO.Storage.Local.FileSystems;

namespace RetroIO.Storage.Local.Drivers
{
    /// <summary>
    /// Finds Amiga hard disk images (.hdf), and makes new ones of one partition.
    /// </summary>
    public sealed class AmigaHardDiskDriverProvider : FileSystemDriverProviderBase, IBlankImageProvider
    {
        private const int SectorSize = 512;
        private const long Megabyte = 1024 * 1024;

        private static readonly string[] MachineList = { "Commodore Amiga" };

        private static readonly string[] KnownExtensions = { ".hdf" };

        private static readonly OptionDescription[] Options = { AmigaFloppyDriverProvider.DiskName, AmigaFloppyDriverProvider.FileSystemOption("1") };

        private static readonly BlankImageLayout[] Layouts =
        {
            Layout("amiga-hd-20m", 20),
            Layout("amiga-hd-100m", 100),
            Layout("amiga-hd-500m", 500),
        };

        private static BlankImageLayout Layout(string id, int megabytes)
        {
            return new BlankImageLayout
            {
                Id = id,
                Machine = "Commodore Amiga",
                Name = megabytes + " MB hard disk, one partition",
                Extension = ".hdf",
                SizeBytes = megabytes * Megabyte,
                Options = Options,
                Details = "One partition without a partition table: 1 head, 32 blocks on a track, 2 reserved blocks.\nIt has no boot program.",
            };
        }

        /// <inheritdoc/>
        public override string FileSystemType => "Amiga-HD";

        /// <inheritdoc/>
        public override IReadOnlyList<string> FileExtensions => KnownExtensions;

        /// <inheritdoc/>
        public override string Description => "Amiga hard disk images (HDF, with or without a partition table)";

        /// <inheritdoc/>
        public override IReadOnlyList<string> Machines => MachineList;

        /// <inheritdoc/>
        public override bool SupportsWrite => true;

        /// <summary>
        /// Looks for a Rigid Disk Block, and then for the file system of one partition.
        /// </summary>
        /// <param name="hints">
        /// The file size and a way to read the file.
        /// </param>
        /// <returns>
        /// 0.95 when one of the two is there, otherwise 0. An image with the size of a floppy is left to the floppy driver.
        /// </returns>
        public override float DetectConfidence(DetectionHints hints)
        {
            byte[] block = new byte[SectorSize];
            for (int i = 0; i < AmigaPartitionTable.LocationLimit; i++)
            {
                if (hints.TryReadAt((long)i * SectorSize, block) && AmigaPartitionTable.IsRigidDiskBlock(block))
                {
                    return 0.95f;
                }
            }

            bool floppy = AmigaFloppyDriver.LayoutOf(hints.FileSize) != null;
            return !floppy && AmigaHardDiskDriver.BlocksOfPartition(hints.FileSize, (offset, buffer) => hints.TryReadAt(offset, buffer)) != 0 ? 0.95f : 0.0f;
        }

        /// <inheritdoc/>
        public override IFileSystemDriver CreateDriver() => new AmigaHardDiskDriver();

        /// <inheritdoc/>
        public IReadOnlyList<BlankImageLayout> BlankLayouts => Layouts;

        /// <inheritdoc/>
        public byte[] CreateBlank(string layoutId, IReadOnlyDictionary<string, string> options)
        {
            using MemoryStream image = new MemoryStream((int)SizeOf(layoutId));
            CreateBlank(layoutId, options, image);
            return image.ToArray();
        }

        /// <inheritdoc/>
        public void CreateBlank(string layoutId, IReadOnlyDictionary<string, string> options, Stream output)
        {
            ArgumentNullException.ThrowIfNull(output);
            using BlankBlockDevice device = new BlankBlockDevice(SectorSize, (uint)(SizeOf(layoutId) / SectorSize));
            byte variant = (byte)(Options[1].ValueIn(options)[0] - '0');
            new AmigaDosFileSystem().Format(device, variant, Options[0].ValueIn(options), DateTime.Now);
            device.WriteTo(output);
        }

        /// <inheritdoc/>
        public IFileSystemDriver Mount(Stream stream, bool readOnly, string layoutId)
        {
            SizeOf(layoutId);
            AmigaHardDiskDriver driver = new AmigaHardDiskDriver();
            driver.Mount(stream, readOnly);
            return driver;
        }

        private static long SizeOf(string layoutId)
        {
            for (int i = 0; i < Layouts.Length; i++)
            {
                if (Layouts[i].Id == layoutId)
                {
                    return Layouts[i].SizeBytes;
                }
            }

            throw new ArgumentException("not an Amiga hard disk layout: " + layoutId, nameof(layoutId));
        }
    }
}
