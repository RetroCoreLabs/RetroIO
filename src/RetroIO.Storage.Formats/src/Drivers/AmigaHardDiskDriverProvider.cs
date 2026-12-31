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
using RetroIO.Storage.Formats.Amiga.Partitions;
using RetroIO.Storage.Formats.BlockDevices;
using RetroIO.Storage.Formats.FileSystems;

namespace RetroIO.Storage.Formats.Drivers
{
    /// <summary>
    /// Finds Amiga hard disk images (.hdf), and makes new ones.
    /// </summary>
    public sealed class AmigaHardDiskDriverProvider : FileSystemDriverProviderBase, IBlankImageProvider
    {
        private const int SectorSize = 512;
        private const long Megabyte = 1024 * 1024;

        private static readonly string[] MachineList = { "Commodore Amiga" };

        private static readonly string[] KnownExtensions = { ".hdf" };

        // A disk with a partition table: the shape of the worked example in rigid-disk-block.md, with two cylinders for the table.
        private const string WithTable = "amiga-hd-rdb-";
        private const uint Heads = 16;
        private const uint Sectors = 63;
        private const uint TableCylinders = 2;
        private const int CylinderBytes = (int)(Heads * Sectors) * SectorSize;

        // The size is typed: 2 GB at most (Ronny's choice), and 2 MB at least, which leaves room for the table and some files.
        private const string AnySizeWithTable = WithTable + "custom";
        private const string AnySize = "amiga-hd-custom";
        private const int DefaultMegabytes = 100;

        private static readonly OptionDescription Megabytes = new OptionDescription { Id = "sizeMegabytes", Label = "Size in MB", Kind = OptionKind.Number, Default = "100", Minimum = 2, Maximum = 2048 };

        private static readonly OptionDescription Bootable = AmigaFloppyDriverProvider.BootableOption("true");

        private static readonly OptionDescription[] Options = { AmigaFloppyDriverProvider.DiskName, AmigaFloppyDriverProvider.FileSystemOption("1") };

        private static readonly BlankImageLayout[] Layouts =
        {
            DiskLayout(20, 41),
            DiskLayout(100, 204),
            DiskLayout(500, 1018),
            new BlankImageLayout
            {
                Id = AnySizeWithTable,
                Machine = "Commodore Amiga",
                Name = "Hard disk of any size, bootable - partition table and one partition, DH0",
                Extension = ".hdf",
                SizeBytes = CylindersOf(DefaultMegabytes) * CylinderBytes,
                Options = new[] { Megabytes, Options[0], Options[1], Bootable },
                Details = "From 2 MB to 2 GB, in whole cylinders of 504 KB, so it can be a little smaller than asked.\nThe first 2 cylinders hold the partition table. It holds no Workbench files.",
            },
            PartitionLayout(20),
            PartitionLayout(100),
            PartitionLayout(500),
            new BlankImageLayout
            {
                Id = AnySize,
                Machine = "Commodore Amiga",
                Name = "Hard disk of any size, one partition without a table",
                Extension = ".hdf",
                SizeBytes = DefaultMegabytes * Megabyte,
                Options = new[] { Megabytes, Options[0], Options[1] },
                Details = "From 2 MB to 2 GB. " + PartitionDetails,
            },
        };

        private static BlankImageLayout DiskLayout(int megabytes, int cylinders)
        {
            return new BlankImageLayout
            {
                Id = WithTable + megabytes + "m",
                Machine = "Commodore Amiga",
                Name = megabytes + " MB hard disk, bootable - partition table and one partition, DH0",
                Extension = ".hdf",
                SizeBytes = (long)cylinders * CylinderBytes,
                Options = new[] { Options[0], Options[1], Bootable },
                Details = cylinders + " cylinders, 16 heads, 63 blocks on a track; the first 2 cylinders hold the partition table.\nIt holds no Workbench files.",
            };
        }

        // Rounded down, so that 2048 MB does not go past 2 GB.
        private static long CylindersOf(long megabytes) => megabytes * Megabyte / CylinderBytes;

        // Whether the machine starts from such an image, and in what order, is set in the emulator: there is no place for it in the file.
        private const string PartitionDetails = "1 head, 32 blocks on a track, 2 reserved blocks; an emulator has to be told so.\nThe emulator also decides whether the machine starts from it.";

        private static BlankImageLayout PartitionLayout(int megabytes)
        {
            return new BlankImageLayout
            {
                Id = "amiga-hd-" + megabytes + "m",
                Machine = "Commodore Amiga",
                Name = megabytes + " MB hard disk, one partition without a table",
                Extension = ".hdf",
                SizeBytes = megabytes * Megabyte,
                Options = Options,
                Details = PartitionDetails,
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
            long size = SizeOf(layoutId, options);
            if (size > Array.MaxLength)
            {
                throw new ArgumentException("a disk of this size does not fit in one array; write it to a stream", nameof(options));
            }

            using MemoryStream image = new MemoryStream((int)size);
            CreateBlank(layoutId, options, image);
            return image.ToArray();
        }

        /// <inheritdoc/>
        public void CreateBlank(string layoutId, IReadOnlyDictionary<string, string> options, Stream output)
        {
            ArgumentNullException.ThrowIfNull(output);
            long size = SizeOf(layoutId, options);
            byte variant = (byte)(Options[1].ValueIn(options)[0] - '0');
            string name = Options[0].ValueIn(options);
            if (layoutId.StartsWith(WithTable, StringComparison.Ordinal))
            {
                uint cylinders = (uint)(size / CylinderBytes);
                AmigaPartition partition = new AmigaPartition
                {
                    Number = 1,
                    Name = "DH0",
                    Start = (long)TableCylinders * CylinderBytes,
                    Size = size - (long)TableCylinders * CylinderBytes,
                    BlockSize = SectorSize,
                    ReservedBlocks = AmigaDosFileSystem.FloppyReservedBlocks,
                    FileSystemType = 0x444F5300u | variant,
                    IsBootable = Bootable.ValueIn(options) == "true",
                    BootPriority = 0,
                    FirstCylinder = TableCylinders,
                    LastCylinder = cylinders - 1,
                };
                using BlankBlockDevice table = new BlankBlockDevice(SectorSize, TableCylinders * Heads * Sectors);
                AmigaPartitionTable.WriteNew(table, cylinders, Heads, Sectors, new[] { partition });
                table.WriteTo(output);
                size = partition.Size;
            }

            using BlankBlockDevice device = new BlankBlockDevice(SectorSize, (uint)(size / SectorSize));
            new AmigaDosFileSystem().Format(device, variant, name, DateTime.Now);
            device.WriteTo(output);
        }

        /// <inheritdoc/>
        public IFileSystemDriver Mount(Stream stream, bool readOnly, string layoutId)
        {
            SizeOf(layoutId, NoOptions);
            AmigaHardDiskDriver driver = new AmigaHardDiskDriver();
            driver.Mount(stream, readOnly);
            return driver;
        }

        private static readonly Dictionary<string, string> NoOptions = new Dictionary<string, string>();

        /// <inheritdoc/>
        public long SizeOf(string layoutId, IReadOnlyDictionary<string, string> options)
        {
            if (layoutId == AnySizeWithTable || layoutId == AnySize)
            {
                long megabytes = long.Parse(Megabytes.ValueIn(options), CultureInfo.InvariantCulture);
                return layoutId == AnySize ? megabytes * Megabyte : CylindersOf(megabytes) * CylinderBytes;
            }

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
