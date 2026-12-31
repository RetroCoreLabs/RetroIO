//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using RetroIO.Storage.Core;
using RetroIO.Storage.Formats.Atari.Partitions;
using RetroIO.Storage.Formats.BlockDevices;

namespace RetroIO.Storage.Formats.Drivers
{
    /// <summary>
    /// Finds hard disk images of the Atari ST, and makes new ones.
    /// </summary>
    public sealed class AtariHardDiskDriverProvider : FileSystemDriverProviderBase, IBlankImageProvider
    {
        private const string Prefix = "atari-hd-";
        private const string AnySize = Prefix + "custom";
        private const long Megabyte = 1024 * 1024;
        private const int DefaultMegabytes = 100;

        private static readonly string[] MachineList = { "Atari ST" };
        private static readonly string[] KnownExtensions = { ".img" };

        // The old interface of the machine (ACSI) reaches 1 GB. The smallest disk has the table and one partition of 5 MB.
        private static readonly OptionDescription Megabytes = new OptionDescription { Id = "sizeMegabytes", Label = "Size in MB", Kind = OptionKind.Number, Default = "100", Minimum = 6, Maximum = 1024 };

        private static readonly BlankImageLayout[] Layouts =
        {
            Layout(Prefix + "20m", 20, "20 MB hard disk, one partition, C", "Every TOS can read it."),
            Layout(Prefix + "100m", 100, "100 MB hard disk, one partition, C", "Every TOS can read it."),
            Layout(Prefix + "500m", 500, "500 MB hard disk, one partition, C", "It needs TOS 1.04 or later; before that a partition has at most 256 MB."),
            Layout(AnySize, DefaultMegabytes, "Hard disk of any size", "From 6 MB to 1 GB. Above 512 MB it gets two or three partitions of the same size, because a partition cannot be larger.\nA partition above 256 MB needs TOS 1.04 or later."),
        };

        private static BlankImageLayout Layout(string id, int megabytes, string name, string details)
        {
            return new BlankImageLayout
            {
                Id = id,
                Machine = "Atari ST",
                Name = name,
                Extension = ".img",
                SizeBytes = megabytes * Megabyte,
                Options = id == AnySize ? new[] { Megabytes, PcFloppyDriverProvider.VolumeLabel } : new[] { PcFloppyDriverProvider.VolumeLabel },
                Details = details + "\nIt holds no hard disk driver: EmuTOS has its own, and with the TOS of Atari the machine needs one from a floppy.",
            };
        }

        /// <inheritdoc/>
        public override string FileSystemType => "Atari-HD";

        /// <inheritdoc/>
        public override IReadOnlyList<string> FileExtensions => KnownExtensions;

        /// <inheritdoc/>
        public override string Description => "Atari ST hard disk images";

        /// <inheritdoc/>
        public override IReadOnlyList<string> Machines => MachineList;

        /// <inheritdoc/>
        public override bool SupportsWrite => true;

        /// <summary>
        /// Looks for a partition table.
        /// </summary>
        /// <param name="hints">
        /// The file size and a way to read the file.
        /// </param>
        /// <returns>
        /// 0.96 when there is a table that gives the size of this disk, or that has a partition with files of TOS. The table has no
        /// mark of its own, so an entry that only looks possible is not enough. Otherwise 0.
        /// </returns>
        public override float DetectConfidence(DetectionHints hints)
        {
            byte[] sector = new byte[AtariPartitionTable.SectorSize];
            long sectors = hints.FileSize / AtariPartitionTable.SectorSize;
            if (!hints.TryReadAt(0, sector) || !AtariPartitionTable.IsRootSector(sector, sectors))
            {
                return 0.0f;
            }

            if (AtariPartitionTable.GivesSizeOf(sector, sectors))
            {
                return 0.96f;
            }

            List<AtariPartition> partitions = AtariPartitionTable.InRootSector(sector, sectors);
            for (int i = 0; i < partitions.Count; i++)
            {
                if (partitions[i].HasFilesOfTos && hints.TryReadAt(partitions[i].Start, sector) && AtariHardDiskFormat.TryRead(sector, partitions[i].Size, out _, out _, out _))
                {
                    return 0.96f;
                }
            }

            return 0.0f;
        }

        /// <inheritdoc/>
        public override IFileSystemDriver CreateDriver() => new AtariHardDiskDriver();

        /// <inheritdoc/>
        public IReadOnlyList<BlankImageLayout> BlankLayouts => Layouts;

        /// <inheritdoc/>
        public byte[] CreateBlank(string layoutId, IReadOnlyDictionary<string, string> options)
        {
            using MemoryStream image = new MemoryStream((int)SizeOf(layoutId, options));
            CreateBlank(layoutId, options, image);
            return image.ToArray();
        }

        /// <inheritdoc/>
        public void CreateBlank(string layoutId, IReadOnlyDictionary<string, string> options, Stream output)
        {
            ArgumentNullException.ThrowIfNull(output);
            long size = SizeOf(layoutId, options);
            const long First = AtariTableEditor.Step;
            int count = (int)((size - First + AtariHardDiskFormat.LargestSize - 1) / AtariHardDiskFormat.LargestSize);
            AtariPartition[] partitions = new AtariPartition[count];
            long start = First;
            for (int i = 0; i < count; i++)
            {
                long part = (size - start) / (count - i) / AtariTableEditor.Step * AtariTableEditor.Step;
                partitions[i] = AtariTableEditor.NewPartition(i + 1, AtariPartitionTable.InUse, AtariPartition.SmallFiles, start, part);
                start += part;
            }

            long done = 0;
            output.Write(AtariTableEditor.RootFor(new byte[AtariPartitionTable.SectorSize], size / AtariPartitionTable.SectorSize, partitions));
            done += AtariPartitionTable.SectorSize;
            for (int i = 0; i < count; i++)
            {
                WriteZeros(output, partitions[i].Start - done);
                int sectorSize = AtariHardDiskFormat.SectorSizeFor(partitions[i].Size);
                using BlankBlockDevice device = new BlankBlockDevice(sectorSize, (uint)(partitions[i].Size / sectorSize));
                AtariHardDiskFormat.Format(device, options);
                device.WriteTo(output);
                done = partitions[i].Start + (long)device.TotalBlocks * sectorSize;
            }

            WriteZeros(output, size - done);
        }

        private static void WriteZeros(Stream output, long count)
        {
            byte[] zeros = new byte[AtariTableEditor.Step];
            while (count > 0)
            {
                int now = (int)Math.Min(count, zeros.Length);
                output.Write(zeros, 0, now);
                count -= now;
            }
        }

        /// <inheritdoc/>
        public IFileSystemDriver Mount(Stream stream, bool readOnly, string layoutId)
        {
            LayoutNamed(layoutId);
            IFileSystemDriver driver = CreateDriver();
            driver.Mount(stream, readOnly);
            return driver;
        }

        /// <inheritdoc/>
        public long SizeOf(string layoutId, IReadOnlyDictionary<string, string> options)
        {
            BlankImageLayout layout = LayoutNamed(layoutId);
            return layoutId == AnySize ? long.Parse(Megabytes.ValueIn(options), CultureInfo.InvariantCulture) * Megabyte : layout.SizeBytes;
        }

        private static BlankImageLayout LayoutNamed(string layoutId)
        {
            for (int i = 0; i < Layouts.Length; i++)
            {
                if (Layouts[i].Id == layoutId)
                {
                    return Layouts[i];
                }
            }

            throw new ArgumentException("not an Atari ST hard disk layout: " + layoutId, nameof(layoutId));
        }
    }
}
