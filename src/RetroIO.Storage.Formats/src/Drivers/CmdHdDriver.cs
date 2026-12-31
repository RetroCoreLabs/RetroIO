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
using RetroIO.Storage.Formats.BlockDevices;
using RetroIO.Storage.Formats.Cmd.Partitions;
using RetroIO.Storage.Formats.FileSystems;
using RetroIO.Storage.Formats.Partitions;

namespace RetroIO.Storage.Formats.Drivers
{
    /// <summary>
    /// A CMD hard disk (.dhd file). Each partition is a folder of the first level, such as <c>/GAMES/FILE</c>.
    /// </summary>
    /// <remarks>
    /// Inside a partition the same <see cref="CbmDosFileSystem"/> works that reads and writes floppy images.
    ///  - A native partition can hold folders, and they can be made and deleted.
    ///  - A 1541, 1571 or 1581 partition is as that disk.
    ///  - A partition of another kind, or one that was never formatted, is listed as a file and cannot be opened.
    ///  - The system partition is not listed.
    ///
    /// Partitions are made, changed and deleted as <see cref="CmdHdTableEditor"/> says. A partition is read into memory when it
    /// is first used, so a large disk with many partitions opens quickly.
    /// </remarks>
    public sealed class CmdHdDriver : PartitionedDiskDriver<CbmDosFileSystem>
    {
        private const int BlockSize = 256;
        internal const int NativeTrackSectors = 128; // disk sectors of 512 bytes in a track of 256 blocks

        /// <summary>
        /// Gets the file system type: <c>CMD-HD</c>.
        /// </summary>
        public override string FileSystemType => "CMD-HD";

        /// <summary>
        /// Gets an empty string, because CBM DOS keeps the file type apart from the file name.
        /// </summary>
        public override string ExtensionSeparator => "";

        /// <summary>
        /// Gets the capability flags. Writing and making folders are added for a disk mounted read-write.
        /// </summary>
        public override DriverCapabilities Capabilities => FileCapabilities | PartitionCapabilities;

        // What can be done with files in some partition.
        private DriverCapabilities FileCapabilities
        {
            get
            {
                DriverCapabilities caps = DriverCapabilities.Read | DriverCapabilities.ListDirectory | DriverCapabilities.Subdirectories
                    | DriverCapabilities.FileTypes | DriverCapabilities.PetsciiEncoding | DriverCapabilities.FileLocking | DriverCapabilities.ExtendedAttributes;
                return CanWrite
                    ? caps | DriverCapabilities.Write | DriverCapabilities.Delete | DriverCapabilities.Rename | FolderChanges
                    : caps;
            }
        }

        private const DriverCapabilities FolderChanges = DriverCapabilities.CreateDirectory | DriverCapabilities.DeleteDirectory | DriverCapabilities.RenameDirectory;

        /// <inheritdoc/>
        private protected override DriverCapabilities CapabilitiesIn(CbmDosFileSystem files) => files.IsNative ? FileCapabilities : FileCapabilities & ~FolderChanges;

        /// <inheritdoc/>
        private protected override List<Volume> ReadVolumes(Stream image)
        {
            List<CmdHdPartition> partitions = CmdHdPartitionTable.Read(image)
                ?? throw new InvalidDataException("This is not a CMD hard disk: no system area was found on it");
            List<Volume> volumes = new List<Volume>();
            for (int i = 0; i < partitions.Count; i++)
            {
                CmdHdPartition partition = partitions[i];
                if (partition.Type == CmdHdPartitionType.System)
                {
                    continue;
                }

                string name = CbmDosFileSystem.PetsciiToAscii(partition.Name, 0, partition.Name.Length);
                volumes.Add(new Volume
                {
                    Name = name,
                    Number = partition.Number,
                    TypeName = TypeName(partition.Type),
                    StartSector = partition.StartSector,
                    Size = partition.SectorCount * 512L,
                    Open = IsFormatted(partition, image) ? path => OpenPartition(partition, image, path) : null,
                });
            }

            return volumes;
        }

        // The track with header, BAM and directory; 0 for a partition that holds no files.
        private static int DirectoryTrack(CmdHdPartitionType type)
        {
            return type switch
            {
                CmdHdPartitionType.Native => 1,
                CmdHdPartitionType.Emulation1541 or CmdHdPartitionType.Emulation1571 => 18,
                CmdHdPartitionType.Emulation1581 or CmdHdPartitionType.Emulation1581Cpm => 40,
                _ => 0,
            };
        }

        // Where the header block is on the disk, in bytes; -1 for a partition that holds no files.
        internal static long HeaderPlace(CmdHdPartition partition)
        {
            BlockDeviceDescriptor? layout = LayoutOf(partition);
            if (layout == null)
            {
                return -1;
            }

            int track = DirectoryTrack(partition.Type);
            long block = track == 1 ? 1 : 0; // the header of a native partition is in sector 1
            for (int t = 1; t < track; t++)
            {
                block += layout.GetSectorsPerTrack(t);
            }

            return partition.StartSector * 512L + block * BlockSize;
        }

        // The table does not say whether a partition was ever formatted, so its header is looked at.
        private static bool IsFormatted(CmdHdPartition partition, Stream image)
        {
            int track = DirectoryTrack(partition.Type);
            long place = HeaderPlace(partition);
            if (place < 0 || (partition.StartSector + (long)partition.SectorCount) * 512 > image.Length)
            {
                return false;
            }

            byte[] header = new byte[BlockSize];
            image.Position = place;
            image.ReadExactly(header, 0, header.Length);
            return track switch
            {
                1 => header[0] >= 1 && header[2] == (byte)'H',
                18 => header[0] == 18 && header[1] == 1 && header[2] == (byte)'A',
                _ => header[0] == 40 && header[1] == 3 && header[2] == (byte)'D',
            };
        }

        // The layout of the blocks, or null when the size does not fit it. A 1541 partition is one block longer than
        // the disk, because it takes whole sectors of two blocks.
        internal static BlockDeviceDescriptor? LayoutOf(CmdHdPartition partition)
        {
            BlockDeviceDescriptor layout;
            switch (DirectoryTrack(partition.Type))
            {
                case 1:
                    layout = new BlockDeviceDescriptor
                    {
                        Name = "CMD HD native partition",
                        BlockSize = BlockSize,
                        AddressMode = BlockAddressMode.TrackSector,
                        TotalTracks = (int)Math.Min(partition.SectorCount / NativeTrackSectors, 255),
                        UniformSectorsPerTrack = 256,
                        TotalBlocks = partition.SectorCount * 2,
                    };
                    break;
                case 18:
                    layout = partition.Type == CmdHdPartitionType.Emulation1541 ? BlockDeviceDescriptor.D64_35Track : BlockDeviceDescriptor.D71;
                    break;
                case 40:
                    layout = BlockDeviceDescriptor.D81;
                    break;
                default:
                    return null;
            }

            if (layout.TotalTracks == 0 || partition.SectorCount * 2L < layout.TotalBlocks)
            {
                return null;
            }

            layout.ExpectedImageSize = partition.SectorCount * 512L;
            return layout;
        }

        private CbmDosFileSystem OpenPartition(CmdHdPartition partition, Stream image, string path)
        {
            return new CbmDosFileSystem(DeviceOf(partition, image, IsReadOnly), DirectoryTrack(partition.Type), path);
        }

        private static GenericBlockDevice DeviceOf(CmdHdPartition partition, Stream image, bool readOnly)
        {
            GenericBlockDevice device = new GenericBlockDevice(LayoutOf(partition)!);
            device.Mount(new PartitionStream(image, partition.StartSector, partition.SectorCount), readOnly);
            return device;
        }

        /// <summary>
        /// Makes an empty file system in a partition.
        /// </summary>
        /// <param name="partition">
        /// The partition, of a kind that has a file system.
        /// </param>
        /// <param name="image">
        /// The disk that <see cref="CmdHdPartition.StartSector"/> counts in.
        /// </param>
        /// <param name="options">
        /// The disk name and the id.
        /// </param>
        internal static void Format(CmdHdPartition partition, Stream image, IReadOnlyDictionary<string, string> options)
        {
            string name = CommodoreDiskDriverProvider.DiskName.ValueIn(options);
            string id = CommodoreDiskDriverProvider.DiskId.ValueIn(options);
            CbmDosFileSystem.FormatDevice(DeviceOf(partition, image, readOnly: false), DirectoryTrack(partition.Type), name, id);
        }

        /// <inheritdoc/>
        private protected override PartitionTableDescription? DescribeTable(Stream image, Func<int, bool> hasFileSystem) => CmdHdTableEditor.Read(image)?.Describe(hasFileSystem);

        /// <inheritdoc/>
        private protected override void WriteTable(Stream image, PartitionPlan plan, PartitionTableDescription table, PartitionCheck check, IProgress<double>? progress)
        {
            CmdHdTableEditor.Read(image)!.Write(plan, table, check, progress);
        }

        /// <inheritdoc/>
        private protected override void FormatInTable(Stream image, int number, IReadOnlyDictionary<string, string> options)
        {
            CmdHdTableEditor editor = CmdHdTableEditor.Read(image)!;
            CmdHdPartition partition = editor.Find(number) ?? throw new ArgumentException($"There is no partition {number} on this disk", nameof(number));
            string problem = editor.WhyNotFormatted(partition);
            if (problem.Length != 0)
            {
                throw new IOException(problem);
            }

            Format(partition, image, options);
        }

        internal static string TypeName(CmdHdPartitionType type)
        {
            return type switch
            {
                CmdHdPartitionType.Native => "NATIVE",
                CmdHdPartitionType.Emulation1541 => "1541",
                CmdHdPartitionType.Emulation1571 => "1571",
                CmdHdPartitionType.Emulation1581 => "1581",
                CmdHdPartitionType.Emulation1581Cpm => "1581 CP/M",
                CmdHdPartitionType.PrintBuffer => "PRINT BUFFER",
                CmdHdPartitionType.Foreign => "FOREIGN",
                _ => "TYPE " + (byte)type,
            };
        }

        // ===================================================================
        // EXTENDED ATTRIBUTES - the same as on a Commodore floppy
        // ===================================================================

        /// <inheritdoc/>
        public override FileSystemCapabilities GetCapabilities() => CommodoreFileProperties.Capabilities();

        /// <inheritdoc/>
        public override IDictionary<string, object>? GetFileProperties(string path) => CommodoreFileProperties.Read(GetMetadata(path));

        /// <inheritdoc/>
        public override void SetFileProperties(string path, IReadOnlyDictionary<string, object> changes)
        {
            CommodoreFileProperties.Change(Enter(path, out string rest), rest, changes);
        }

        /// <inheritdoc/>
        public override void WriteFileWithProperties(string path, byte[] data, IDictionary<string, object> propertyBag)
        {
            CommodoreFileProperties.Write(Enter(path, out string rest), rest, data, propertyBag);
        }
    }
}
