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
using RetroIO.Storage.Formats.BlockDevices;
using RetroIO.Storage.Formats.Cmd.Partitions;

namespace RetroIO.Storage.Formats.Drivers
{
    /// <summary>
    /// Finds CMD hard disk images (.dhd) and makes the driver for them.
    /// </summary>
    public sealed class CmdHdDriverProvider : FileSystemDriverProviderBase, IBlankImageProvider
    {
        private const string LayoutId = "cmd-hd";
        private const long Megabyte = 1024 * 1024;
        private const int SectorSize = 512;
        private const string PartitionName = "NATIVE1";

        // The largest native partition: 255 tracks of 256 blocks.
        private const uint MostSectors = 255 * CmdHdDriver.NativeTrackSectors;

        // The table has room for a disk of 8 GB; 2 GB is the most that can be made of an Amiga disk too.
        private static readonly OptionDescription Megabytes = new OptionDescription { Id = "sizeMegabytes", Label = "Size in MB", Kind = OptionKind.Number, Default = "20", Minimum = 2, Maximum = 2048 };

        private static readonly BlankImageLayout[] Layouts =
        {
            new BlankImageLayout
            {
                Id = LayoutId,
                Machine = "CMD HD",
                Name = "Hard disk of any size, with one native partition",
                Extension = ".dhd",
                SizeBytes = 20 * Megabyte,
                Options = new[] { Megabytes, CommodoreDiskDriverProvider.DiskName, CommodoreDiskDriverProvider.DiskId },
                Details = "From 2 MB to 2 GB. The partition is as large as fits, at most 16 MB; more can be made in the rest of the disk.\nIt holds no HD DOS, so a CMD HD cannot start from it until CMD's program REWRITE DOS has written it there.",
            },
        };

        // How many places are looked at in a file without the .dhd ending. The disk may start with another
        // system's partitions, but every place is a separate read, and a file can be gigabytes long.
        private const int PlacesInOtherFiles = 16;

        private static readonly string[] MachineList = { "Commodore 64", "Commodore 128" };

        private static readonly string[] KnownExtensions = { ".dhd" };

        /// <inheritdoc/>
        public override string FileSystemType => "CMD-HD";

        /// <inheritdoc/>
        public override IReadOnlyList<string> FileExtensions => KnownExtensions;

        /// <inheritdoc/>
        public override string Description => "CMD hard disk image (DHD)";

        /// <inheritdoc/>
        public override IReadOnlyList<string> Machines => MachineList;

        /// <inheritdoc/>
        public override bool SupportsWrite => true;

        /// <summary>
        /// Looks for the signature of the system area.
        /// </summary>
        /// <param name="hints">
        /// The file size and a way to read the file.
        /// </param>
        /// <returns>
        /// 0.95 when the signature is there, otherwise 0: a .dhd file without it has no partition table to read.
        /// </returns>
        public override float DetectConfidence(DetectionHints hints)
        {
            byte[] bytes = new byte[16];
            long places = hints.FileSize / CmdHdPartitionTable.SystemAreaStep;
            if (!HasKnownFileExtension(hints))
            {
                places = Math.Min(places, PlacesInOtherFiles);
            }

            for (long i = 0; i < places; i++)
            {
                if (hints.TryReadAt(i * CmdHdPartitionTable.SystemAreaStep + CmdHdPartitionTable.SignatureOffset, bytes) && CmdHdPartitionTable.IsSignature(bytes))
                {
                    return 0.95f;
                }
            }

            return 0.0f;
        }

        /// <inheritdoc/>
        public override IFileSystemDriver CreateDriver() => new CmdHdDriver();

        /// <inheritdoc/>
        public IReadOnlyList<BlankImageLayout> BlankLayouts => Layouts;

        /// <inheritdoc/>
        public long SizeOf(string layoutId, IReadOnlyDictionary<string, string> options)
        {
            RequireLayout(layoutId);
            return long.Parse(Megabytes.ValueIn(options), CultureInfo.InvariantCulture) * Megabyte;
        }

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
            uint total = (uint)(SizeOf(layoutId, options) / SectorSize);
            uint sectors = Math.Min((total - CmdHdTableEditor.FirstFreeSector) / CmdHdDriver.NativeTrackSectors * CmdHdDriver.NativeTrackSectors, MostSectors);

            // The partition is formatted by itself, and the few sectors that are not empty go to the disk.
            using MemoryStream files = new MemoryStream(new byte[sectors * SectorSize]);
            CmdHdDriver.Format(new CmdHdPartition { Number = 1, Type = CmdHdPartitionType.Native, Name = Array.Empty<byte>(), StartSector = 0, SectorCount = sectors }, files, options);
            using BlankBlockDevice disk = new BlankBlockDevice(SectorSize, total);
            CmdHdTableEditor.WriteNew(disk, PartitionName, sectors);
            byte[] sector = new byte[SectorSize];
            files.Position = 0;
            for (uint i = 0; i < sectors; i++)
            {
                files.ReadExactly(sector, 0, SectorSize);
                if (sector.AsSpan().ContainsAnyExcept((byte)0))
                {
                    disk.WriteBlock(BlockAddress.FromLBA(CmdHdTableEditor.FirstFreeSector + i), sector);
                }
            }

            disk.WriteTo(output);
        }

        /// <inheritdoc/>
        public IFileSystemDriver Mount(Stream stream, bool readOnly, string layoutId)
        {
            RequireLayout(layoutId);
            CmdHdDriver driver = new CmdHdDriver();
            driver.Mount(stream, readOnly);
            return driver;
        }

        private static void RequireLayout(string layoutId)
        {
            if (layoutId != LayoutId)
            {
                throw new ArgumentException("not a CMD hard disk layout: " + layoutId, nameof(layoutId));
            }
        }
    }
}
