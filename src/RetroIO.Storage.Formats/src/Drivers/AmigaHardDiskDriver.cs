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
using RetroIO.Storage.Formats.Amiga.Partitions;
using RetroIO.Storage.Formats.BlockDevices;
using RetroIO.Storage.Formats.FileSystems;

namespace RetroIO.Storage.Formats.Drivers
{
    /// <summary>
    /// An Amiga hard disk image (.hdf): a whole disk with a Rigid Disk Block, or one partition alone.
    /// </summary>
    /// <remarks>
    /// On a whole disk each partition is a folder of the first level, such as <c>/DH0/S/Startup-Sequence</c>. A partition
    /// with another file system than AmigaDOS, or one that is not formatted, is listed and cannot be opened. In an image of
    /// one partition the files are on the first level. The partitions are changed through <see cref="IPartitionEditor"/>.
    /// </remarks>
    public sealed class AmigaHardDiskDriver : PartitionedDiskDriver<AmigaDosFileSystem>, ISpaceReport, IDirectoryDamageReport, IFileDamageReport
    {
        private const int SectorSize = 512;

        /// <inheritdoc/>
        public override string FileSystemType => "Amiga-HD";

        /// <inheritdoc/>
        public override string ExtensionSeparator => ".";

        /// <inheritdoc/>
        public override DriverCapabilities Capabilities => FileCapabilities | PartitionCapabilities;

        // What can be done with files, the same in every partition.
        private DriverCapabilities FileCapabilities
        {
            get
            {
                DriverCapabilities caps = DriverCapabilities.Read | DriverCapabilities.ListDirectory | DriverCapabilities.Subdirectories
                    | DriverCapabilities.Timestamps | DriverCapabilities.Permissions | DriverCapabilities.ExtendedAttributes | DriverCapabilities.VolumeLabel;
                return CanWrite
                    ? caps | DriverCapabilities.Write | DriverCapabilities.Delete | DriverCapabilities.Rename | DriverCapabilities.CreateDirectory | DriverCapabilities.DeleteDirectory | DriverCapabilities.RenameDirectory
                    : caps;
            }
        }

        /// <inheritdoc/>
        private protected override DriverCapabilities CapabilitiesIn(AmigaDosFileSystem files) => FileCapabilities;

        /// <inheritdoc/>
        private protected override List<Volume> ReadVolumes(Stream image)
        {
            List<Volume> volumes = new List<Volume>();
            AmigaPartitionTable? table = AmigaPartitionTable.Read(image);
            if (table == null)
            {
                uint blocks = BlocksOfPartition(image.Length, (offset, buffer) => ReadAt(image, offset, buffer));
                if (blocks == 0)
                {
                    throw new InvalidDataException("This is not an Amiga hard disk: there is no partition table and no AmigaDOS file system");
                }

                volumes.Add(new Volume
                {
                    IsWholeDisk = true,
                    Name = string.Empty,
                    Number = 1,
                    TypeName = "DOS",
                    StartSector = 0,
                    Size = image.Length,
                    Open = path => OpenFiles(image, 0, SectorSize, blocks, AmigaDosFileSystem.FloppyReservedBlocks, path),
                });
                return volumes;
            }

            for (int i = 0; i < table.Partitions.Count; i++)
            {
                AmigaPartition partition = table.Partitions[i];
                volumes.Add(new Volume
                {
                    Name = partition.Name.Replace('/', '_'),
                    Number = partition.Number,
                    TypeName = partition.TypeName,
                    StartSector = partition.Start / SectorSize,
                    Size = partition.Size,
                    Open = CanOpen(image, partition) ? path => OpenPartition(image, partition, path) : null,
                });
            }

            return volumes;
        }

        // ===================================================================
        // PARTITIONS
        // ===================================================================

        /// <inheritdoc/>
        private protected override PartitionTableDescription? DescribeTable(Stream image, Func<int, bool> hasFileSystem) => AmigaTableEditor.Read(image)?.Describe(hasFileSystem);

        /// <inheritdoc/>
        private protected override void WriteTable(Stream image, PartitionPlan plan, PartitionTableDescription table, PartitionCheck check, IProgress<double>? progress)
        {
            AmigaTableEditor.Read(image)!.Write(plan, table, check.MustBeFormatted);
        }

        /// <inheritdoc/>
        private protected override void FormatInTable(Stream image, int number, IReadOnlyDictionary<string, string> options)
        {
            AmigaTableEditor editor = AmigaTableEditor.Read(image)!;
            AmigaPartition partition = editor.Find(number) ?? throw new ArgumentException($"There is no partition {number} on this disk", nameof(number));
            string problem = editor.WhyNotFormatted(partition);
            if (problem.Length != 0)
            {
                throw new IOException(problem);
            }

            string name = AmigaFloppyDriverProvider.DiskName.ValueIn(options);
            new AmigaDosFileSystem(partition.ReservedBlocks, string.Empty).Format(DeviceOf(image, partition, readOnly: false), (byte)partition.FileSystemType, name, DateTime.Now);
            image.Flush();
        }

        private static bool CanOpen(Stream image, AmigaPartition partition)
        {
            if (partition.ReservedBlocks < 1 || partition.Start + partition.Size > image.Length || partition.Size / partition.BlockSize > uint.MaxValue)
            {
                return false;
            }

            using StreamBlockDevice device = DeviceOf(image, partition, readOnly: true);
            return new AmigaDosFileSystem(partition.ReservedBlocks, string.Empty).CanHandle(device);
        }

        private static StreamBlockDevice DeviceOf(Stream image, AmigaPartition partition, bool readOnly)
        {
            return new StreamBlockDevice(image, partition.Start, partition.BlockSize, (uint)(partition.Size / partition.BlockSize), readOnly);
        }

        private AmigaDosFileSystem OpenPartition(Stream image, AmigaPartition partition, string path)
        {
            AmigaDosFileSystem files = new AmigaDosFileSystem(partition.ReservedBlocks, path);
            files.Initialize(DeviceOf(image, partition, IsReadOnly));
            return files;
        }

        private AmigaDosFileSystem OpenFiles(Stream image, long offset, int blockSize, uint blocks, int reserved, string path)
        {
            AmigaDosFileSystem files = new AmigaDosFileSystem(reserved, path);
            files.Initialize(new StreamBlockDevice(image, offset, blockSize, blocks, IsReadOnly));
            return files;
        }

        /// <summary>
        /// Finds how many blocks the file system in an image of one partition has.
        /// </summary>
        /// <remarks>
        /// The file does not say with how many heads and sectors the partition was made, and blocks after the last whole
        /// cylinder are not used, which moves the root block. So the likely shapes are tried until the root block is where it
        /// must be: every block, whole cylinders of 32 blocks (what emulators use), and of 16 heads with 63 sectors.
        /// See <c>hdf.md</c> of the Amiga Internals documents.
        /// </remarks>
        /// <param name="size">
        /// The size of the image in bytes.
        /// </param>
        /// <param name="readAt">
        /// Reads bytes at an offset; gives <see langword="false"/> when they are not there.
        /// </param>
        /// <returns>
        /// The number of blocks, or 0 when there is no AmigaDOS file system.
        /// </returns>
        internal static uint BlocksOfPartition(long size, Func<long, byte[], bool> readAt)
        {
            const uint Reserved = AmigaDosFileSystem.FloppyReservedBlocks;
            byte[] boot = new byte[4];
            if (size / SectorSize > uint.MaxValue || size / SectorSize <= Reserved + 1 || !readAt(0, boot))
            {
                return 0;
            }

            uint[] cylinders = { 1, 32, 16 * 63 };
            byte[] root = new byte[SectorSize];
            for (int i = 0; i < cylinders.Length; i++)
            {
                uint blocks = (uint)(size / SectorSize) / cylinders[i] * cylinders[i];
                if (blocks > Reserved + 1 && readAt((long)AmigaDosFileSystem.RootBlockOf(blocks, Reserved) * SectorSize, root) && AmigaDosFileSystem.IsAmigaDos(boot, root))
                {
                    return blocks;
                }
            }

            return 0;
        }

        private static bool ReadAt(Stream image, long offset, byte[] buffer)
        {
            if (offset + buffer.Length > image.Length)
            {
                return false;
            }

            image.Position = offset;
            image.ReadExactly(buffer, 0, buffer.Length);
            return true;
        }

        /// <summary>
        /// Gives the free space of a disk without a partition table.
        /// </summary>
        /// <param name="freeBytes">
        /// Receives the free bytes.
        /// </param>
        /// <param name="totalBytes">
        /// Receives the size of the file system.
        /// </param>
        /// <returns>
        /// <see langword="false"/> for a disk with partitions: each has its own free space.
        /// </returns>
        public bool TryGetSpace(out long freeBytes, out long totalBytes)
        {
            EnsureMounted();
            freeBytes = 0;
            totalBytes = 0;
            return WholeDisk != null && WholeDisk.TryGetSpace(out freeBytes, out totalBytes);
        }

        /// <inheritdoc/>
        public string[] GetDirectoryDamage(string path) => FolderIn(path, out string rest)?.GetDirectoryDamage(rest) ?? Array.Empty<string>();

        /// <inheritdoc/>
        public string GetFileDamage(string path) => Enter(path, out string rest).GetFileDamage(rest);

        // ===================================================================
        // EXTENDED ATTRIBUTES - the same as on an Amiga floppy
        // ===================================================================

        /// <inheritdoc/>
        public override FileSystemCapabilities GetCapabilities() => AmigaFileProperties.Capabilities();

        /// <inheritdoc/>
        public override IDictionary<string, object>? GetFileProperties(string path) => AmigaFileProperties.Read(GetMetadata(path));

        /// <inheritdoc/>
        public override void SetFileProperties(string path, IReadOnlyDictionary<string, object> changes)
        {
            AmigaFileProperties.Change(Enter(path, out string rest), rest, changes);
        }

        /// <inheritdoc/>
        public override void WriteFileWithProperties(string path, byte[] data, IDictionary<string, object> propertyBag)
        {
            AmigaDosFileSystem files = Enter(path, out string rest);
            files.WriteFile(rest, data);
            AmigaFileProperties.Apply(files, rest, propertyBag, justWritten: true);
        }
    }
}
