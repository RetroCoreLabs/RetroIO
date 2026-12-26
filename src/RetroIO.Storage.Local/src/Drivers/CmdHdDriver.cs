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
using RetroIO.Storage.Local.BlockDevices;
using RetroIO.Storage.Local.Cmd.Partitions;
using RetroIO.Storage.Local.FileSystems;
using RetroIO.Storage.Local.Partitions;

namespace RetroIO.Storage.Local.Drivers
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
    /// The partition table is not changed: no partition is made, deleted or renamed. A partition is read
    /// into memory when it is first used, so a large disk with many partitions opens quickly.
    /// </remarks>
    public sealed class CmdHdDriver : IFileSystemDriver, IExtendedAttributeSupport
    {
        private const int BlockSize = 256;
        private const int NativeTrackSectors = 128; // disk sectors of 512 bytes in a track of 256 blocks

        private Stream? _image;
        private bool _readOnly;
        private Volume[] _volumes = Array.Empty<Volume>();

        /// <summary>
        /// Gets the file system type: <c>CMD-HD</c>.
        /// </summary>
        public string FileSystemType => "CMD-HD";

        /// <summary>
        /// Gets an empty string, because CBM DOS keeps the file type apart from the file name.
        /// </summary>
        public string ExtensionSeparator => "";

        /// <summary>
        /// Gets an empty string: the disk as a whole has no name, each partition has its own.
        /// </summary>
        public string VolumeLabel => string.Empty;

        /// <summary>
        /// Gets the capability flags. Writing and making folders are added for a disk mounted read-write.
        /// </summary>
        public DriverCapabilities Capabilities
        {
            get
            {
                DriverCapabilities caps = DriverCapabilities.Read | DriverCapabilities.ListDirectory | DriverCapabilities.Subdirectories
                    | DriverCapabilities.FileTypes | DriverCapabilities.PetsciiEncoding | DriverCapabilities.FileLocking;
                return CanWrite ? caps | DriverCapabilities.Write | DriverCapabilities.CreateDirectory : caps;
            }
        }

        /// <summary>
        /// Gets <c>true</c>.
        /// </summary>
        public bool CanRead => true;

        /// <summary>
        /// Gets whether the disk is mounted read-write.
        /// </summary>
        public bool CanWrite => _image != null && !_readOnly;

        /// <summary>
        /// Gets <c>false</c>: tracks and sectors have a meaning only inside one partition.
        /// </summary>
        public bool HasBlockAccess => false;

        /// <summary>
        /// Reads the partition table. The driver owns the stream from here on.
        /// </summary>
        /// <param name="imageStream">
        /// The whole disk.
        /// </param>
        /// <param name="readOnly">
        /// <c>true</c> to refuse every change.
        /// </param>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="imageStream"/> is <c>null</c>.
        /// </exception>
        /// <exception cref="InvalidDataException">
        /// Thrown when this is no CMD hard disk or its partition table is damaged.
        /// </exception>
        public void Mount(Stream imageStream, bool readOnly)
        {
            ArgumentNullException.ThrowIfNull(imageStream);
            List<CmdHdPartition> partitions = CmdHdPartitionTable.Read(imageStream)
                ?? throw new InvalidDataException("This is not a CMD hard disk: no system area was found on it");
            _readOnly = readOnly;
            _volumes = MakeVolumes(partitions, imageStream);
            _image = imageStream;
        }

        // ===================================================================
        // PARTITIONS
        // ===================================================================

        private sealed class Volume
        {
            public required CmdHdPartition Partition { get; init; }

            public required string Name { get; init; }

            public required bool CanOpen { get; init; }

            public CbmDosFileSystem? Files { get; set; }
        }

        private static Volume[] MakeVolumes(List<CmdHdPartition> partitions, Stream image)
        {
            HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<Volume> volumes = new List<Volume>();
            for (int i = 0; i < partitions.Count; i++)
            {
                CmdHdPartition partition = partitions[i];
                if (partition.Type == CmdHdPartitionType.System)
                {
                    continue;
                }

                // The drive goes by the number, so two partitions can have the same name, or none.
                string name = CbmDosFileSystem.PetsciiToAscii(partition.Name, 0, partition.Name.Length);
                if (name.Length == 0 || !names.Add(name))
                {
                    name = (name + " (" + partition.Number + ")").TrimStart();
                    names.Add(name);
                }

                volumes.Add(new Volume { Partition = partition, Name = name, CanOpen = IsFormatted(partition, image) });
            }

            return volumes.ToArray();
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

        // The table does not say whether a partition was ever formatted, so its header is looked at.
        private static bool IsFormatted(CmdHdPartition partition, Stream image)
        {
            int track = DirectoryTrack(partition.Type);
            BlockDeviceDescriptor? layout = LayoutOf(partition);
            if (layout == null || (partition.StartSector + (long)partition.SectorCount) * 512 > image.Length)
            {
                return false;
            }

            long block = track == 1 ? 1 : 0; // the header of a native partition is in sector 1
            for (int t = 1; t < track; t++)
            {
                block += layout.GetSectorsPerTrack(t);
            }

            byte[] header = new byte[BlockSize];
            image.Position = partition.StartSector * 512L + block * BlockSize;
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
        private static BlockDeviceDescriptor? LayoutOf(CmdHdPartition partition)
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

        private CbmDosFileSystem Open(Volume volume)
        {
            if (volume.Files == null)
            {
                BlockDeviceDescriptor? layout = LayoutOf(volume.Partition);
                if (!volume.CanOpen || layout == null)
                {
                    throw new IOException($"The partition {volume.Name} holds no files that can be read here: it is a {TypeName(volume.Partition.Type)} partition"
                        + (layout == null ? string.Empty : " that is not formatted"));
                }

                GenericBlockDevice device = new GenericBlockDevice(layout);
                device.Mount(new PartitionStream(_image!, volume.Partition.StartSector, volume.Partition.SectorCount), _readOnly);
                volume.Files = new CbmDosFileSystem(device, DirectoryTrack(volume.Partition.Type), "/" + volume.Name);
            }

            return volume.Files;
        }

        private static string TypeName(CmdHdPartitionType type)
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

        // The partition a path starts with; rest is the path inside it, "/" for the partition itself. Null when
        // there is no such partition.
        private Volume? Find(string? path, out string rest)
        {
            EnsureMounted();
            string name = (path ?? string.Empty).TrimStart('/');
            for (int i = 0; i < _volumes.Length; i++)
            {
                string volume = _volumes[i].Name;
                if (name.StartsWith(volume, StringComparison.OrdinalIgnoreCase) && (name.Length == volume.Length || name[volume.Length] == '/'))
                {
                    rest = "/" + name.Substring(volume.Length).TrimStart('/');
                    return _volumes[i];
                }
            }

            rest = string.Empty;
            return null;
        }

        // The file system and the path in it, for a path that must be inside a partition.
        private CbmDosFileSystem Enter(string path, out string rest)
        {
            Volume volume = Find(path, out rest) ?? throw new FileNotFoundException($"There is no such partition on this disk: {path}");
            if (rest == "/")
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
                IsDirectory = volume.CanOpen,
                Size = volume.Partition.SectorCount * 512L,
                FileType = TypeName(volume.Partition.Type),
                UrnIdentifier = UrnIdentifier.Encode(volume.Name),
            };
            metadata.SetProperty("PartitionNumber", volume.Partition.Number);
            metadata.SetProperty("StartSector", volume.Partition.StartSector);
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
            if (string.IsNullOrEmpty(path) || path == "/")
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

            return rest == "/" ? Describe(volume) : volume.CanOpen ? Open(volume).GetMetadata(rest) : null;
        }

        /// <inheritdoc/>
        public byte[] ReadFile(string path) => Enter(path, out string rest).ReadFile(rest);

        /// <summary>
        /// Writes a file as a PRG file, or as a GEOS file when the bytes are a .CVT file.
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
        /// Renames a file or folder in its own folder.
        /// </summary>
        /// <param name="oldPath">
        /// Current path.
        /// </param>
        /// <param name="newPath">
        /// New path, in the same folder.
        /// </param>
        /// <exception cref="IOException">
        /// Thrown when the new path is in another folder or in use, or the disk is read-only.
        /// </exception>
        public void RenameFile(string oldPath, string newPath)
        {
            CbmDosFileSystem files = Enter(oldPath, out string oldRest);
            if (Enter(newPath, out string newRest) != files)
            {
                throw new IOException("A file cannot be renamed into another partition; copy it");
            }

            files.Rename(oldRest, newRest);
        }

        /// <summary>
        /// Makes an empty folder in a native partition.
        /// </summary>
        /// <param name="path">
        /// Path of the new folder.
        /// </param>
        /// <exception cref="NotSupportedException">
        /// Thrown for a partition of another kind, which has no folders, and for a path that would be a new partition.
        /// </exception>
        /// <exception cref="IOException">
        /// Thrown when the disk is read-only or full, or the name is in use.
        /// </exception>
        public void CreateDirectory(string path)
        {
            if (Find(path, out _) == null)
            {
                throw new NotSupportedException($"There is no such partition on this disk, and making one is not supported: {path}");
            }

            Enter(path, out string rest).CreateDirectory(rest);
        }

        /// <summary>
        /// Deletes an empty folder in a native partition.
        /// </summary>
        /// <param name="path">
        /// Path of the folder.
        /// </param>
        /// <exception cref="IOException">
        /// Thrown when the folder is not empty, the disk is read-only, or the path is a partition.
        /// </exception>
        public void DeleteDirectory(string path) => Enter(path, out string rest).DeleteDirectory(rest);

        // ===================================================================
        // EXTENDED ATTRIBUTES - the same as on a Commodore floppy
        // ===================================================================

        /// <inheritdoc/>
        public FileSystemCapabilities GetCapabilities() => CommodoreFileProperties.Capabilities();

        /// <inheritdoc/>
        public IDictionary<string, object>? GetFileProperties(string path) => CommodoreFileProperties.Read(GetMetadata(path));

        /// <inheritdoc/>
        public void SetFileProperties(string path, IReadOnlyDictionary<string, object> changes)
        {
            CommodoreFileProperties.Change(Enter(path, out string rest), rest, changes);
        }

        /// <inheritdoc/>
        public void WriteFileWithProperties(string path, byte[] data, IDictionary<string, object> propertyBag)
        {
            CommodoreFileProperties.Write(Enter(path, out string rest), rest, data, propertyBag);
        }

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
        public int ReadBlock(BlockAddress address, Span<byte> buffer) => throw new NotSupportedException("A CMD hard disk has no block access");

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
        public void WriteBlock(BlockAddress address, ReadOnlySpan<byte> data) => throw new NotSupportedException("A CMD hard disk has no block access");

        /// <summary>
        /// Gets <c>null</c>, see <see cref="HasBlockAccess"/>.
        /// </summary>
        /// <returns>
        /// Always <c>null</c>.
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
        }

        private void EnsureMounted()
        {
            if (_image == null)
            {
                throw new InvalidOperationException("Disk image not mounted");
            }
        }
    }
}
