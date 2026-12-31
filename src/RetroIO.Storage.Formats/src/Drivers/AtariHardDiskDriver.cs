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
using RetroIO.Storage.Formats.FileSystems;

namespace RetroIO.Storage.Formats.Drivers
{
    /// <summary>
    /// A hard disk image of an Atari ST. Its partitions have no names, so each is a folder with the letter TOS gives it when this is
    /// the first disk: <c>/C/AUTO/START.PRG</c>.
    /// </summary>
    /// <remarks>
    /// A partition of another kind than GEM or BGM, or one that is not formatted, has a letter too; it is listed and cannot be opened.
    /// The partitions are changed through <see cref="IPartitionEditor"/>.
    /// </remarks>
    public sealed class AtariHardDiskDriver : PartitionedDiskDriver<FatFileSystem>
    {
        /// <inheritdoc/>
        public override string FileSystemType => "Atari-HD";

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
                    | DriverCapabilities.Timestamps | DriverCapabilities.FileTypes | DriverCapabilities.ExtendedAttributes;
                return CanWrite
                    ? caps | DriverCapabilities.Write | DriverCapabilities.Delete | DriverCapabilities.Rename | DriverCapabilities.CreateDirectory | DriverCapabilities.DeleteDirectory | DriverCapabilities.RenameDirectory
                    : caps;
            }
        }

        /// <inheritdoc/>
        private protected override DriverCapabilities CapabilitiesIn(FatFileSystem files) => FileCapabilities;

        /// <inheritdoc/>
        private protected override List<Volume> ReadVolumes(Stream image)
        {
            AtariPartitionTable table = AtariPartitionTable.Read(image) ?? throw new InvalidDataException("This is not an Atari ST hard disk: there is no partition table");
            List<Volume> volumes = new List<Volume>();
            for (int i = 0; i < table.Partitions.Count; i++)
            {
                AtariPartition partition = table.Partitions[i];
                bool canOpen = partition.HasFilesOfTos && partition.StartSector != 0 && AtariHardDiskFormat.Open(image, partition.Start, partition.Size, readOnly: true, string.Empty) != null;
                volumes.Add(new Volume
                {
                    Name = NameOf(partition.Number),
                    Number = partition.Number,
                    TypeName = partition.Id,
                    StartSector = partition.StartSector,
                    Size = partition.Size,
                    Open = canOpen ? path => AtariHardDiskFormat.Open(image, partition.Start, partition.Size, IsReadOnly, path) ?? throw new IOException("The partition cannot be read any more") : null,
                });
            }

            return volumes;
        }

        // A and B are the floppies. After Z a damaged table can have more.
        private static string NameOf(int number) => number <= AtariPartitionTable.MostPartitions ? ((char)('B' + number)).ToString() : "P" + number.ToString(CultureInfo.InvariantCulture);

        // ===================================================================
        // PARTITIONS
        // ===================================================================

        /// <inheritdoc/>
        private protected override PartitionTableDescription? DescribeTable(Stream image, Func<int, bool> hasFileSystem) => AtariTableEditor.Read(image)?.Describe(hasFileSystem);

        /// <inheritdoc/>
        private protected override void WriteTable(Stream image, PartitionPlan plan, PartitionTableDescription table, PartitionCheck check, IProgress<double>? progress)
        {
            AtariTableEditor.Read(image)!.Write(plan, check.MustBeFormatted);
        }

        /// <inheritdoc/>
        private protected override void FormatInTable(Stream image, int number, IReadOnlyDictionary<string, string> options)
        {
            AtariTableEditor editor = AtariTableEditor.Read(image)!;
            AtariPartition partition = editor.Find(number) ?? throw new ArgumentException($"There is no partition {number} on this disk", nameof(number));
            string problem = editor.WhyNotFormatted(partition);
            if (problem.Length != 0)
            {
                throw new IOException(problem);
            }

            int sectorSize = AtariHardDiskFormat.SectorSizeFor(partition.Size);
            AtariHardDiskFormat.Format(new StreamBlockDevice(image, partition.Start, sectorSize, (uint)(partition.Size / sectorSize), readOnly: false), options);
            image.Flush();
        }

        // ===================================================================
        // EXTENDED ATTRIBUTES - the same as on a floppy
        // ===================================================================

        /// <inheritdoc/>
        public override FileSystemCapabilities GetCapabilities() => FatFileProperties.Capabilities();

        /// <inheritdoc/>
        public override IDictionary<string, object>? GetFileProperties(string path)
        {
            // A partition is no file, and has none.
            FileMetadata? found = GetMetadata(path);
            return found == null || found.Properties.ContainsKey("PartitionNumber") ? null : FatFileProperties.Read(Enter(path, out string rest), rest);
        }

        /// <inheritdoc/>
        public override void SetFileProperties(string path, IReadOnlyDictionary<string, object> changes) => FatFileProperties.Change(Enter(path, out string rest), rest, changes);

        /// <inheritdoc/>
        public override void WriteFileWithProperties(string path, byte[] data, IDictionary<string, object> propertyBag) => FatFileProperties.Write(Enter(path, out string rest), rest, data, propertyBag);
    }
}
