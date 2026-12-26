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

namespace RetroIO.Storage.Local.Drivers
{
    /// <summary>
    /// A hard disk whose partitions are the folders of the first level, such as <c>/WORK/FILE</c>.
    /// </summary>
    /// <remarks>
    /// Each partition has its own file system, which is opened when it is first used, so a large disk with many
    /// partitions opens quickly. A partition that holds no files that can be read is listed, but not as a folder.
    /// </remarks>
    /// <typeparam name="TFiles">
    /// The file system in the partitions.
    /// </typeparam>
    public abstract class PartitionedDiskDriver<TFiles> : IFileSystemDriver, IExtendedAttributeSupport
        where TFiles : class, IBlockFileSystem
    {
        private Stream? _image;
        private Volume[] _volumes = Array.Empty<Volume>();

        /// <summary>
        /// Makes the driver.
        /// </summary>
        private protected PartitionedDiskDriver()
        {
        }

        /// <summary>
        /// One partition of the disk.
        /// </summary>
        private protected sealed class Volume
        {
            /// <summary>
            /// The name as it is on the disk; empty for the only volume of a disk without a partition table.
            /// </summary>
            public required string Name { get; set; }

            /// <summary>
            /// Whether the disk has no partition table and this is all of it. Its files are then on the first level.
            /// </summary>
            public bool IsWholeDisk { get; init; }

            /// <summary>
            /// The place in the partition table, from 1.
            /// </summary>
            public required int Number { get; init; }

            /// <summary>
            /// The kind of partition, for people.
            /// </summary>
            public required string TypeName { get; init; }

            /// <summary>
            /// The first 512-byte sector.
            /// </summary>
            public required long StartSector { get; init; }

            /// <summary>
            /// The size in bytes.
            /// </summary>
            public required long Size { get; init; }

            /// <summary>
            /// Opens the file system, given the path of the partition to put before the paths of its files; or null when the
            /// partition has none that can be read.
            /// </summary>
            public required Func<string, TFiles>? Open { get; init; }

            /// <summary>
            /// The file system, once it was opened.
            /// </summary>
            public TFiles? Files { get; set; }
        }

        /// <inheritdoc/>
        public abstract string FileSystemType { get; }

        /// <inheritdoc/>
        public abstract string ExtensionSeparator { get; }

        /// <summary>
        /// Gets the name of a disk without a partition table; otherwise an empty string, because each partition has its own.
        /// </summary>
        public string VolumeLabel => WholeDisk?.VolumeLabel ?? string.Empty;

        /// <inheritdoc/>
        public abstract DriverCapabilities Capabilities { get; }

        /// <summary>
        /// Gets what can be done in one folder.
        /// </summary>
        /// <param name="path">
        /// The folder.
        /// </param>
        /// <returns>
        /// The flags of its partition. Where the partitions themselves are listed no files can be changed, and in a partition
        /// that cannot be opened there are none. What can be done with the partitions is added at those two levels.
        /// </returns>
        public DriverCapabilities CapabilitiesAt(string path)
        {
            EnsureMounted();
            Volume? volume = Find(path, out string rest);
            if (volume == null)
            {
                return (Capabilities & ~DriverCapabilities.AllChanges) | PartitionChanges(null);
            }

            DriverCapabilities files = volume.Open == null ? DriverCapabilities.None : CapabilitiesIn(Open(volume));
            return rest == "/" && !volume.IsWholeDisk ? files | PartitionChanges(volume) : files;
        }

        /// <summary>
        /// Gets what can be done with the partitions themselves.
        /// </summary>
        /// <param name="volume">
        /// One partition, or null for the table.
        /// </param>
        /// <returns>
        /// <see cref="DriverCapabilities.ChangePartitions"/> and <see cref="DriverCapabilities.Format"/>, or neither.
        /// </returns>
        private protected virtual DriverCapabilities PartitionChanges(Volume? volume) => DriverCapabilities.None;

        /// <summary>
        /// Gets what can be done in one partition, when that is not the same in all of them.
        /// </summary>
        /// <param name="files">
        /// The file system in the partition.
        /// </param>
        /// <returns>
        /// The flags.
        /// </returns>
        private protected virtual DriverCapabilities CapabilitiesIn(TFiles files) => Capabilities;

        /// <inheritdoc/>
        public bool CanRead => true;

        /// <summary>
        /// Gets a value indicating whether the disk is mounted read-write.
        /// </summary>
        public bool CanWrite => _image != null && !IsReadOnly;

        /// <summary>
        /// Gets <see langword="false"/>: block numbers have a meaning only inside one partition.
        /// </summary>
        public bool HasBlockAccess => false;

        /// <summary>
        /// Gets a value indicating whether the disk was mounted read-only.
        /// </summary>
        private protected bool IsReadOnly { get; private set; }

        /// <summary>
        /// Gets the file system of a disk without a partition table, or null.
        /// </summary>
        private protected TFiles? WholeDisk => _volumes.Length == 1 && _volumes[0].IsWholeDisk ? Open(_volumes[0]) : null;

        /// <summary>
        /// Finds the partitions of a disk.
        /// </summary>
        /// <param name="image">
        /// The whole disk. It stays open as long as the driver is mounted.
        /// </param>
        /// <returns>
        /// The partitions in the order of the table.
        /// </returns>
        private protected abstract List<Volume> ReadVolumes(Stream image);

        /// <summary>
        /// Reads the partition table. The driver owns the stream from here on.
        /// </summary>
        /// <param name="imageStream">
        /// The whole disk.
        /// </param>
        /// <param name="readOnly">
        /// <see langword="true"/> to refuse every change.
        /// </param>
        /// <exception cref="InvalidDataException">
        /// Thrown when this is not a disk of this kind or its partition table is damaged.
        /// </exception>
        public void Mount(Stream imageStream, bool readOnly)
        {
            ArgumentNullException.ThrowIfNull(imageStream);
            IsReadOnly = readOnly;
            LoadVolumes(imageStream);
            _image = imageStream;
        }

        /// <summary>
        /// Gets the whole disk.
        /// </summary>
        private protected Stream Image => _image ?? throw new InvalidOperationException("Disk image not mounted");

        /// <summary>
        /// Reads the partition table again, after it was changed. The file systems that were open are opened again when needed;
        /// they hold nothing that is not on the disk, because each operation ends with a flush.
        /// </summary>
        private protected void ReloadVolumes() => LoadVolumes(Image);

        private void LoadVolumes(Stream image)
        {
            List<Volume> volumes = ReadVolumes(image);
            if (volumes.Count != 1 || !volumes[0].IsWholeDisk)
            {
                GiveEachItsOwnName(volumes);
            }

            _volumes = volumes.ToArray();
        }

        // The machine goes by the number or the place of a partition, so two can have the same name, or none.
        private static void GiveEachItsOwnName(List<Volume> volumes)
        {
            HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < volumes.Count; i++)
            {
                string name = volumes[i].Name;
                if (name.Length == 0 || !names.Add(name))
                {
                    name = (name + " (" + volumes[i].Number + ")").TrimStart();
                    names.Add(name);
                }

                volumes[i].Name = name;
            }
        }

        private TFiles Open(Volume volume)
        {
            if (volume.Files == null)
            {
                Func<string, TFiles> open = volume.Open
                    ?? throw new IOException($"The partition {volume.Name} holds no files that can be read here: it is a {volume.TypeName} partition, or it is not formatted");
                volume.Files = open(volume.IsWholeDisk ? string.Empty : "/" + volume.Name);
            }

            return volume.Files;
        }

        // The partition a path starts with; rest is the path inside it, "/" for the partition itself. Null when
        // there is no such partition.
        private Volume? Find(string? path, out string rest)
        {
            EnsureMounted();
            string name = (path ?? string.Empty).TrimStart('/');
            for (int i = 0; i < _volumes.Length; i++)
            {
                string volume = _volumes[i].Name;
                if (_volumes[i].IsWholeDisk || (name.StartsWith(volume, StringComparison.OrdinalIgnoreCase) && (name.Length == volume.Length || name[volume.Length] == '/')))
                {
                    rest = "/" + name.Substring(volume.Length).TrimStart('/');
                    return _volumes[i];
                }
            }

            rest = string.Empty;
            return null;
        }

        /// <summary>
        /// The file system a path is in, for a path that must be inside a partition.
        /// </summary>
        /// <param name="path">
        /// The path from the first level.
        /// </param>
        /// <param name="rest">
        /// Receives the path inside the partition.
        /// </param>
        /// <returns>
        /// The file system.
        /// </returns>
        private protected TFiles Enter(string path, out string rest)
        {
            Volume volume = Find(path, out rest) ?? throw new FileNotFoundException($"There is no such partition on this disk: {path}");
            if (rest == "/" && !volume.IsWholeDisk)
            {
                throw new IOException($"{volume.Name} is a partition, not a file");
            }

            return Open(volume);
        }

        private static FileMetadata Describe(Volume volume)
        {
            FileMetadata metadata = new FileMetadata
            {
                Name = volume.Name,
                Path = "/" + volume.Name,
                IsDirectory = volume.Open != null,
                Size = volume.Size,
                FileType = volume.TypeName,
                UrnIdentifier = UrnIdentifier.Encode(volume.Name),
            };
            metadata.SetProperty("PartitionNumber", volume.Number);
            metadata.SetProperty("StartSector", volume.StartSector);
            return metadata;
        }

        // ===================================================================
        // FILES
        // ===================================================================

        /// <summary>
        /// Lists the partitions, or the files of a folder in one.
        /// </summary>
        /// <param name="path">
        /// <c>/</c>, a partition, or a folder in a partition.
        /// </param>
        /// <returns>
        /// The entries in the order they have on the disk.
        /// </returns>
        /// <exception cref="DirectoryNotFoundException">
        /// Thrown when there is no such partition or folder.
        /// </exception>
        /// <exception cref="IOException">
        /// Thrown when the partition holds no files that can be read here.
        /// </exception>
        public DirectoryEntry[] ListDirectory(string path)
        {
            EnsureMounted();
            if ((string.IsNullOrEmpty(path) || path == "/") && WholeDisk == null)
            {
                DirectoryEntry[] entries = new DirectoryEntry[_volumes.Length];
                for (int i = 0; i < entries.Length; i++)
                {
                    entries[i] = new DirectoryEntry { Name = _volumes[i].Name, Metadata = Describe(_volumes[i]) };
                }

                return entries;
            }

            Volume volume = Find(path, out string rest) ?? throw new DirectoryNotFoundException($"There is no such partition on this disk: {path}");
            return Open(volume).ListDirectory(rest);
        }

        /// <inheritdoc/>
        public FileMetadata? GetMetadata(string path)
        {
            Volume? volume = Find(path, out string rest);
            if (volume == null)
            {
                return null;
            }

            return rest == "/" && !volume.IsWholeDisk ? Describe(volume) : volume.Open != null ? Open(volume).GetMetadata(rest) : null;
        }

        /// <inheritdoc/>
        public byte[] ReadFile(string path) => Enter(path, out string rest).ReadFile(rest);

        /// <summary>
        /// Writes a file in a partition.
        /// </summary>
        /// <param name="path">
        /// Path of the file, in a partition.
        /// </param>
        /// <param name="data">
        /// The file contents.
        /// </param>
        /// <exception cref="IOException">
        /// Thrown when the disk is read-only, the partition is full, or the path is a partition.
        /// </exception>
        public void WriteFile(string path, byte[] data) => Enter(path, out string rest).WriteFile(rest, data);

        /// <inheritdoc/>
        public void DeleteFile(string path) => Enter(path, out string rest).DeleteFile(rest);

        /// <summary>
        /// Renames a file or folder inside its partition.
        /// </summary>
        /// <param name="oldPath">
        /// Current path.
        /// </param>
        /// <param name="newPath">
        /// New path, in the same partition.
        /// </param>
        /// <exception cref="IOException">
        /// Thrown when the new path is in another partition or in use, or the disk is read-only.
        /// </exception>
        public void RenameFile(string oldPath, string newPath)
        {
            TFiles files = Enter(oldPath, out string oldRest);
            if (Enter(newPath, out string newRest) != files)
            {
                throw new IOException("A file cannot be renamed into another partition; copy it");
            }

            files.Rename(oldRest, newRest);
        }

        /// <summary>
        /// Makes an empty folder in a partition.
        /// </summary>
        /// <param name="path">
        /// Path of the new folder.
        /// </param>
        /// <exception cref="NotSupportedException">
        /// Thrown for a partition that cannot have folders, and for a path that would be a new partition.
        /// </exception>
        /// <exception cref="IOException">
        /// Thrown when the disk is read-only or full, or the name is in use.
        /// </exception>
        public void CreateDirectory(string path)
        {
            if (Find(path, out _) == null)
            {
                throw new NotSupportedException($"There is no such partition on this disk, and a folder of the first level is a partition: {path}");
            }

            Enter(path, out string rest).CreateDirectory(rest);
        }

        /// <summary>
        /// Deletes an empty folder in a partition.
        /// </summary>
        /// <param name="path">
        /// Path of the folder.
        /// </param>
        /// <exception cref="IOException">
        /// Thrown when the folder is not empty, the disk is read-only, or the path is a partition.
        /// </exception>
        public void DeleteDirectory(string path) => Enter(path, out string rest).DeleteDirectory(rest);

        // ===================================================================
        // EXTENDED ATTRIBUTES
        // ===================================================================

        /// <inheritdoc/>
        public abstract FileSystemCapabilities GetCapabilities();

        /// <inheritdoc/>
        public abstract IDictionary<string, object>? GetFileProperties(string path);

        /// <inheritdoc/>
        public abstract void SetFileProperties(string path, IReadOnlyDictionary<string, object> changes);

        /// <inheritdoc/>
        public abstract void WriteFileWithProperties(string path, byte[] data, IDictionary<string, object> propertyBag);

        /// <inheritdoc/>
        public byte[] ReadFileWithProperties(string path, IDictionary<string, object> propertyBag)
        {
            byte[] data = ReadFile(path);
            ExtendedAttributeValues.CopyInto(GetFileProperties(path), propertyBag);
            return data;
        }

        // ===================================================================
        // BLOCKS AND LIFECYCLE
        // ===================================================================

        /// <summary>
        /// Not supported, see <see cref="HasBlockAccess"/>.
        /// </summary>
        /// <param name="address">
        /// Not used.
        /// </param>
        /// <param name="buffer">
        /// Not used.
        /// </param>
        /// <returns>
        /// Never returns.
        /// </returns>
        /// <exception cref="NotSupportedException">
        /// Always thrown.
        /// </exception>
        public int ReadBlock(BlockAddress address, Span<byte> buffer) => throw new NotSupportedException("A disk with partitions has no block access");

        /// <summary>
        /// Not supported, see <see cref="HasBlockAccess"/>.
        /// </summary>
        /// <param name="address">
        /// Not used.
        /// </param>
        /// <param name="data">
        /// Not used.
        /// </param>
        /// <exception cref="NotSupportedException">
        /// Always thrown.
        /// </exception>
        public void WriteBlock(BlockAddress address, ReadOnlySpan<byte> data) => throw new NotSupportedException("A disk with partitions has no block access");

        /// <summary>
        /// Gets <see langword="null"/>, see <see cref="HasBlockAccess"/>.
        /// </summary>
        /// <returns>
        /// Always <see langword="null"/>.
        /// </returns>
        public BlockDeviceInfo? GetBlockDeviceInfo() => null;

        /// <summary>
        /// Closes the image. Every change is already in it, because each operation ends with a flush.
        /// </summary>
        public void Dispose()
        {
            _volumes = Array.Empty<Volume>();
            _image?.Dispose();
            _image = null;
            GC.SuppressFinalize(this);
        }

        private protected void EnsureMounted()
        {
            if (_image == null)
            {
                throw new InvalidOperationException("Disk image not mounted");
            }
        }
    }
}
