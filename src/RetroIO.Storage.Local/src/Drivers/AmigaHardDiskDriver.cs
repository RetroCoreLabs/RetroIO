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
    /// An Amiga hard disk image (.hdf): a whole disk with a Rigid Disk Block, or one partition alone.
    /// </summary>
    /// <remarks>
    /// On a whole disk each partition is a folder of the first level, such as <c>/DH0/S/Startup-Sequence</c>. A partition
    /// with another file system than AmigaDOS, or one that is not formatted, is listed and cannot be opened. In an image of
    /// one partition the files are on the first level. The partitions are changed through <see cref="IPartitionEditor"/>.
    /// </remarks>
    public sealed class AmigaHardDiskDriver : PartitionedDiskDriver<AmigaDosFileSystem>, ISpaceReport, IPartitionEditor
    {
        private const int SectorSize = 512;

        /// <inheritdoc/>
        public override string FileSystemType => "Amiga-HD";

        /// <inheritdoc/>
        public override string ExtensionSeparator => ".";

        /// <inheritdoc/>
        public override DriverCapabilities Capabilities => FileCapabilities | PartitionChanges(null) | (_canFormat ? DriverCapabilities.Format : DriverCapabilities.None);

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

        // Found when the table is read, because a window asks for them each time it shows a folder.
        private bool _canChangeTable;
        private bool _canFormat;
        private readonly HashSet<int> _formattable = new HashSet<int>();
        private readonly HashSet<int> _withFiles = new HashSet<int>();

        /// <inheritdoc/>
        private protected override DriverCapabilities CapabilitiesIn(AmigaDosFileSystem files) => FileCapabilities;

        /// <inheritdoc/>
        private protected override DriverCapabilities PartitionChanges(Volume? volume)
        {
            if (volume == null)
            {
                return _canChangeTable ? DriverCapabilities.ChangePartitions : DriverCapabilities.None;
            }

            return _canFormat && _formattable.Contains(volume.Number) ? DriverCapabilities.Format : DriverCapabilities.None;
        }

        private void ReadWhatCanBeChanged(Stream image, List<Volume> volumes)
        {
            _formattable.Clear();
            _withFiles.Clear();
            for (int i = 0; i < volumes.Count; i++)
            {
                if (volumes[i].Open != null)
                {
                    _withFiles.Add(volumes[i].Number);
                }
            }

            PartitionTableDescription table = AmigaTableEditor.Read(image)!.Describe(_withFiles.Contains);
            for (int i = 0; i < table.Pieces.Count; i++)
            {
                if (table.Pieces[i].CanFormat)
                {
                    _formattable.Add(table.Pieces[i].Number);
                }
            }

            _canChangeTable = !IsReadOnly && table.WhyNotChangeable.Length == 0;
            _canFormat = !IsReadOnly && _formattable.Count > 0;
        }

        /// <inheritdoc/>
        private protected override List<Volume> ReadVolumes(Stream image)
        {
            List<Volume> volumes = new List<Volume>();
            AmigaPartitionTable? table = AmigaPartitionTable.Read(image);
            _canChangeTable = false;
            _canFormat = false;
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

            ReadWhatCanBeChanged(image, volumes);
            return volumes;
        }

        // ===================================================================
        // PARTITIONS
        // ===================================================================

        /// <inheritdoc/>
        public PartitionTableDescription? ReadPartitionTable()
        {
            EnsureMounted();
            return AmigaTableEditor.Read(Image)?.Describe(_withFiles.Contains);
        }

        /// <inheritdoc/>
        public PartitionCheck CheckPartitions(PartitionPlan plan)
        {
            return PartitionPlanChecker.Check(ReadPartitionTable() ?? throw NoTable(), plan);
        }

        /// <inheritdoc/>
        public void WritePartitions(PartitionPlan plan)
        {
            ArgumentNullException.ThrowIfNull(plan);
            EnsureWritable();
            AmigaTableEditor editor = AmigaTableEditor.Read(Image) ?? throw NoTable();
            PartitionTableDescription table = editor.Describe(_withFiles.Contains);
            PartitionCheck check = PartitionPlanChecker.Check(table, plan);
            if (check.Problems.Count > 0)
            {
                // The disk itself stands in the way in the first case, and the plan in the second.
                string message = check.Problems[0].Message;
                throw table.WhyNotChangeable.Length != 0 || plan.Version != table.Version ? new IOException(message) : new ArgumentException(message, nameof(plan));
            }

            editor.Write(plan, table, check.MustBeFormatted);
            ReloadVolumes();
        }

        /// <inheritdoc/>
        public void FormatPartition(int number, IReadOnlyDictionary<string, string> options)
        {
            EnsureWritable();
            AmigaTableEditor editor = AmigaTableEditor.Read(Image) ?? throw NoTable();
            AmigaPartition partition = editor.Find(number) ?? throw new ArgumentException($"There is no partition {number} on this disk", nameof(number));
            string problem = editor.WhyNotFormatted(partition);
            if (problem.Length != 0)
            {
                throw new IOException(problem);
            }

            string name = AmigaFloppyDriverProvider.DiskName.ValueIn(options);
            new AmigaDosFileSystem(partition.ReservedBlocks, string.Empty).Format(DeviceOf(Image, partition, readOnly: false), (byte)partition.FileSystemType, name, DateTime.Now);
            Image.Flush();
            ReloadVolumes();
        }

        private void EnsureWritable()
        {
            EnsureMounted();
            if (IsReadOnly)
            {
                throw new IOException("The disk is open read-only");
            }
        }

        private static IOException NoTable() => new IOException("This disk has no partition table");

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
            AmigaFileProperties.Apply(files, rest, propertyBag);
        }
    }
}
