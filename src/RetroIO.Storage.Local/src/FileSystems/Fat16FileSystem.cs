//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using RetroIO.Storage.Core;

namespace RetroIO.Storage.Local.FileSystems
{
    /// <summary>
    /// FAT16 filesystem implementation for hard disks and large floppy disks.
    /// Supports volumes up to 2GB. Full read/write, including arbitrary-depth subdirectories.
    /// </summary>
    public class Fat16FileSystem : IBlockFileSystem, ISpaceReport
    {
        private const int DirEntrySize = 32;
        private const int EndOfDirectoryMarker = 0x00;
        private const int DeletedEntryMarker = 0xE5;
        private const int VolumeLabelAttribute = 0x08;
        private const int DirectoryAttribute = 0x10;
        private const int ArchiveAttribute = 0x20;
        private const int LfnAttributeMask = 0x0F;
        private const uint Fat16EndOfChain = 0xFFFF;
        private const uint Fat16FirstDataCluster = 2;
        private const uint Fat16ReservedThreshold = 0xFFF8; // clusters >= this are EOC/reserved/bad

        private IBlockDevice? _device;
        private string _volumeLabel = string.Empty;
        private FatBootSector? _bootSector;
        private byte[]? _fatTable;
        private uint _rootDirStart;
        private uint _rootDirSectors;
        private uint _dataStart;

        /// <summary>
        /// Gets the file system type identifier: <c>FAT16</c>.
        /// </summary>
        public string FileSystemType => "FAT16";
        /// <summary>
        /// Gets the volume label read from the root directory, or an empty string when there is none.
        /// </summary>
        public string VolumeLabel => _volumeLabel;
        /// <summary>
        /// Gets <c>.</c>, the separator between file name and extension in FAT.
        /// </summary>
        public string ExtensionSeparator => ".";  // FAT uses name.ext format

        /// <summary>
        /// Attaches the file system to a block device: reads the boot sector and the FAT, works out where the
        /// root directory and data area start, and reads the volume label.
        /// </summary>
        /// <param name="device">
        /// Block device holding the volume, addressed by LBA.
        /// </param>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="device"/> is <c>null</c>.
        /// </exception>
        /// <exception cref="InvalidDataException">
        /// Thrown when the boot sector has bytes per sector other than 512, 1024, 2048 or 4096, sectors per
        /// cluster of 0 or over 128, a FAT count other than 1 or 2, or zero sectors per FAT.
        /// </exception>
        public void Initialize(IBlockDevice device)
        {
            _device = device ?? throw new ArgumentNullException(nameof(device));

            // Read boot sector
            byte[] bootSectorData = new byte[512];
            device.ReadBlock(BlockAddress.FromLBA(0), bootSectorData);

            _bootSector = ParseBootSector(bootSectorData);

            // Read FAT table
            ReadFatTable();

            // Calculate directory and data area locations
            _rootDirStart = (uint)(_bootSector.ReservedSectors + (_bootSector.NumberOfFATs * _bootSector.SectorsPerFAT));
            _rootDirSectors = ((uint)_bootSector.RootEntryCount * DirEntrySize + _bootSector.BytesPerSector - 1) / (uint)_bootSector.BytesPerSector;
            _dataStart = _rootDirStart + _rootDirSectors;

            ReadVolumeLabel();
        }

        /// <summary>
        /// Checks whether the device looks like a FAT16 volume.
        /// </summary>
        /// <remarks>
        /// The boot sector must end with <c>0x55 0xAA</c>. It is then accepted when the type field at offset
        /// <c>0x36</c> starts with <c>FAT16</c>, or when the cluster count worked out from the boot sector is
        /// from 4085 to 65524. The device is not changed. Any exception while reading gives <c>false</c>.
        /// </remarks>
        /// <param name="device">
        /// Block device to inspect.
        /// </param>
        /// <returns>
        /// <c>true</c> when the boot sector passes the checks; otherwise <c>false</c>.
        /// </returns>
        public bool CanHandle(IBlockDevice device)
        {
            try
            {
                byte[] bootSector = new byte[512];
                device.ReadBlock(BlockAddress.FromLBA(0), bootSector);

                // Check boot signature
                if (bootSector[510] != 0x55 || bootSector[511] != 0xAA)
                {
                    return false;
                }

                // Check for FAT16 signature at offset 0x36
                string fsType = Encoding.ASCII.GetString(bootSector, 0x36, 8).Trim();
                if (fsType.StartsWith("FAT16"))
                {
                    return true;
                }

                // Heuristic: Calculate cluster count to determine FAT type
                ushort bytesPerSector = (ushort)(bootSector[11] | (bootSector[12] << 8));
                byte sectorsPerCluster = bootSector[13];
                ushort reservedSectors = (ushort)(bootSector[14] | (bootSector[15] << 8));
                byte numberOfFATs = bootSector[16];
                ushort rootEntryCount = (ushort)(bootSector[17] | (bootSector[18] << 8));
                ushort totalSectors16 = (ushort)(bootSector[19] | (bootSector[20] << 8));
                ushort sectorsPerFAT = (ushort)(bootSector[22] | (bootSector[23] << 8));
                uint totalSectors32 = (uint)(bootSector[32] | (bootSector[33] << 8) | (bootSector[34] << 16) | (bootSector[35] << 24));

                uint totalSectors = totalSectors16 != 0 ? (uint)totalSectors16 : totalSectors32;
                uint rootDirSectors = ((uint)rootEntryCount * 32u + (uint)bytesPerSector - 1) / (uint)bytesPerSector;
                uint dataSectors = totalSectors - ((uint)reservedSectors + ((uint)numberOfFATs * (uint)sectorsPerFAT) + rootDirSectors);
                uint clusterCount = dataSectors / sectorsPerCluster;

                // FAT16: 4085 to 65524 clusters
                return clusterCount >= 4085 && clusterCount < 65525;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Formats a blank FAT16 filesystem onto <paramref name="device"/> — see
        /// <see cref="Fat12FileSystem.Format"/> for the shared design notes (this must not be
        /// called on an already-Initialize'd instance; construct a fresh instance afterwards).
        /// </summary>
        public static void Format(IBlockDevice device, uint totalSectors, byte sectorsPerCluster = 4,
            ushort reservedSectors = 1, byte numberOfFats = 2, ushort rootEntryCount = 512,
            byte mediaDescriptor = 0xF8, string volumeLabel = "")
        {
            if (device == null)
            {
                throw new ArgumentNullException(nameof(device));
            }

            const int bytesPerSector = 512;
            uint rootDirSectors = ((uint)rootEntryCount * DirEntrySize + bytesPerSector - 1) / (uint)bytesPerSector;
            ushort sectorsPerFat = ComputeSectorsPerFat(totalSectors, sectorsPerCluster, reservedSectors,
                numberOfFats, rootDirSectors, bytesPerSector, bytesPerFatEntry: 2.0);

            bool needs32BitTotalSectors = totalSectors > 0xFFFF;

            byte[] boot = new byte[bytesPerSector];
            boot[0] = 0xEB; boot[1] = 0x3C; boot[2] = 0x90;
            WriteAsciiField(boot, 3, "RETROFS ", 8);
            boot[11] = (byte)(bytesPerSector & 0xFF);
            boot[12] = (byte)((bytesPerSector >> 8) & 0xFF);
            boot[13] = sectorsPerCluster;
            boot[14] = (byte)(reservedSectors & 0xFF);
            boot[15] = (byte)((reservedSectors >> 8) & 0xFF);
            boot[16] = numberOfFats;
            boot[17] = (byte)(rootEntryCount & 0xFF);
            boot[18] = (byte)((rootEntryCount >> 8) & 0xFF);
            if (!needs32BitTotalSectors)
            {
                boot[19] = (byte)(totalSectors & 0xFF);
                boot[20] = (byte)((totalSectors >> 8) & 0xFF);
            }
            boot[21] = mediaDescriptor;
            boot[22] = (byte)(sectorsPerFat & 0xFF);
            boot[23] = (byte)((sectorsPerFat >> 8) & 0xFF);
            if (needs32BitTotalSectors)
            {
                boot[32] = (byte)(totalSectors & 0xFF);
                boot[33] = (byte)((totalSectors >> 8) & 0xFF);
                boot[34] = (byte)((totalSectors >> 16) & 0xFF);
                boot[35] = (byte)((totalSectors >> 24) & 0xFF);
            }
            WriteAsciiField(boot, 0x36, "FAT16   ", 8);
            boot[510] = 0x55;
            boot[511] = 0xAA;

            device.WriteBlock(BlockAddress.FromLBA(0), boot);

            byte[] zero = new byte[bytesPerSector];
            uint fatStart = reservedSectors;
            for (int copy = 0; copy < numberOfFats; copy++)
            {
                uint copyStart = fatStart + (uint)copy * sectorsPerFat;
                for (uint i = 0; i < sectorsPerFat; i++)
                {
                    device.WriteBlock(BlockAddress.FromLBA(copyStart + i), zero);
                }

                // FAT16 clusters 0/1 are reserved: entry 0 = 0xFF00 | media descriptor, entry 1 = end-of-chain marker.
                byte[] fatHeader = new byte[bytesPerSector];
                fatHeader[0] = mediaDescriptor;
                fatHeader[1] = 0xFF;
                fatHeader[2] = 0xFF;
                fatHeader[3] = 0xFF;
                device.WriteBlock(BlockAddress.FromLBA(copyStart), fatHeader);
            }

            uint rootDirStart = fatStart + (uint)numberOfFats * sectorsPerFat;
            for (uint i = 0; i < rootDirSectors; i++)
            {
                device.WriteBlock(BlockAddress.FromLBA(rootDirStart + i), zero);
            }

            if (!string.IsNullOrEmpty(volumeLabel))
            {
                byte[] rootFirstSector = new byte[bytesPerSector];
                WriteAsciiField(rootFirstSector, 0, volumeLabel.ToUpperInvariant(), 11);
                rootFirstSector[11] = VolumeLabelAttribute;
                device.WriteBlock(BlockAddress.FromLBA(rootDirStart), rootFirstSector);
            }
        }

        private static ushort ComputeSectorsPerFat(uint totalSectors, byte sectorsPerCluster,
            ushort reservedSectors, byte numberOfFats, uint rootDirSectors, int bytesPerSector, double bytesPerFatEntry)
        {
            ushort sectorsPerFat = 1;
            for (int iteration = 0; iteration < 10; iteration++)
            {
                uint dataStart = reservedSectors + (uint)numberOfFats * sectorsPerFat + rootDirSectors;
                uint dataSectors = totalSectors > dataStart ? totalSectors - dataStart : 0;
                uint clusterCount = dataSectors / sectorsPerCluster;
                double fatBytesNeeded = (clusterCount + 2) * bytesPerFatEntry + 8;
                ushort needed = (ushort)Math.Max(1, (int)Math.Ceiling(fatBytesNeeded / bytesPerSector));

                if (needed == sectorsPerFat)
                {
                    break;
                }

                sectorsPerFat = needed;
            }

            return sectorsPerFat;
        }

        private static void WriteAsciiField(byte[] buffer, int offset, string text, int fieldLength)
        {
            for (int i = 0; i < fieldLength; i++)
            {
                buffer[offset + i] = i < text.Length ? (byte)text[i] : (byte)' ';
            }
        }

        /// <summary>
        /// Lists the entries of a directory.
        /// </summary>
        /// <param name="path">
        /// Directory path; the root when it has no path parts.
        /// </param>
        /// <returns>
        /// The directory entries.
        /// </returns>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the file system is not initialized.
        /// </exception>
        /// <exception cref="DirectoryNotFoundException">
        /// Thrown when a part of <paramref name="path"/> does not exist or is not a directory.
        /// </exception>
        public DirectoryEntry[] ListDirectory(string path)
        {
            EnsureInitialized();
            DirCursor dir = ResolveDirectory(path);
            return WithPaths(path, ListDirectoryEntries(dir));
        }

        /// <summary>
        /// Reads a whole file by following its cluster chain.
        /// </summary>
        /// <param name="path">
        /// Path of the file.
        /// </param>
        /// <returns>
        /// The file contents.
        /// </returns>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the file system is not initialized.
        /// </exception>
        /// <exception cref="FileNotFoundException">
        /// Thrown when the file does not exist or <paramref name="path"/> names a directory.
        /// </exception>
        public byte[] ReadFile(string path)
        {
            EnsureInitialized();
            RawEntry raw = FindEntryByPath(path) ?? throw new FileNotFoundException($"File not found: {path}");
            if (raw.Entry.IsDirectory)
            {
                throw new FileNotFoundException($"Path is a directory, not a file: {path}");
            }

            return ReadFileData(raw.Entry.StartCluster, raw.Entry.FileSize);
        }

        /// <summary>
        /// The FAT attribute bits a file may carry: read only (01h), hidden (02h), system (04h) and
        /// archive (20h).
        /// </summary>
        public const byte FileAttributeMask = 0x27;

        /// <summary>
        /// Gets the attribute byte of a file's directory entry.
        /// </summary>
        /// <param name="path">
        /// The file's path.
        /// </param>
        /// <returns>
        /// The attribute byte (offset 11 of the entry).
        /// </returns>
        /// <exception cref="FileNotFoundException">
        /// Thrown when there is no such file.
        /// </exception>
        public byte GetFileAttributes(string path)
        {
            EnsureInitialized();
            RawEntry? entry = FindEntryByPath(path);
            if (!entry.HasValue || entry.Value.Entry.IsDirectory)
            {
                throw new FileNotFoundException("File not found: " + path);
            }

            return (byte)entry.Value.Entry.Attributes;
        }

        /// <summary>
        /// Sets the read-only, hidden, system and archive bits of a file; the other bits stay.
        /// </summary>
        /// <param name="path">
        /// The file's path.
        /// </param>
        /// <param name="attributes">
        /// The bits; only those in <see cref="FileAttributeMask"/> are used.
        /// </param>
        /// <exception cref="FileNotFoundException">
        /// Thrown when there is no such file.
        /// </exception>
        public void SetFileAttributes(string path, byte attributes)
        {
            EnsureInitialized();
            RawEntry? entry = FindEntryByPath(path);
            if (!entry.HasValue || entry.Value.Entry.IsDirectory)
            {
                throw new FileNotFoundException("File not found: " + path);
            }

            byte[] sector = new byte[_device!.BlockSize];
            _device.ReadBlock(BlockAddress.FromLBA(entry.Value.Lba), sector);
            int at = entry.Value.Offset + 11;
            sector[at] = (byte)((sector[at] & ~FileAttributeMask) | (attributes & FileAttributeMask));
            _device.WriteBlock(BlockAddress.FromLBA(entry.Value.Lba), sector);
            _device.Flush();
        }

        /// <summary>
        /// Writes a file, creating it or replacing the contents of an existing file with the archive attribute set.
        /// </summary>
        /// <remarks>
        /// An existing file keeps its directory slot; its old cluster chain is freed first. An empty file gets
        /// no cluster. Only 8.3 short names can be written.
        /// </remarks>
        /// <param name="path">
        /// Path of the file.
        /// </param>
        /// <param name="data">
        /// The file contents.
        /// </param>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the file system is not initialized.
        /// </exception>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="data"/> is <c>null</c>.
        /// </exception>
        /// <exception cref="ArgumentException">
        /// Thrown when <paramref name="path"/> is the root or its name is not a valid 8.3 short name.
        /// </exception>
        /// <exception cref="DirectoryNotFoundException">
        /// Thrown when the parent directory does not exist.
        /// </exception>
        /// <exception cref="IOException">
        /// Thrown when <paramref name="path"/> names a directory, the disk is full, or the directory is full.
        /// </exception>
        public void WriteFile(string path, byte[] data)
        {
            EnsureInitialized();
            if (data == null)
            {
                throw new ArgumentNullException(nameof(data));
            }

            (DirCursor parent, string name) = ResolveParentAndName(path);
            ValidateShortName(name);

            RawEntry? existing = FindEntryInDirectory(parent, name);
            if (existing.HasValue && existing.Value.Entry.IsDirectory)
            {
                throw new IOException($"Cannot overwrite directory '{name}' with a file");
            }

            // Every check on room is made before the first byte changes, so a write that does not fit
            // leaves the disk as it was (the old file of the same name included).
            EnsureRoomForWrite(path, parent, data.Length, existing);

            if (existing.HasValue)
            {
                if (existing.Value.Entry.StartCluster >= Fat16FirstDataCluster)
                {
                    FreeChain(existing.Value.Entry.StartCluster);
                }

                uint newStartCluster = data.Length > 0 ? AllocateAndWriteChain(data) : 0;
                WriteEntryFields(existing.Value.Lba, existing.Value.Offset, newStartCluster, (uint)data.Length, ArchiveAttribute);
                return;
            }

            uint startCluster = data.Length > 0 ? AllocateAndWriteChain(data) : 0;
            EntrySlot slot = FindFreeSlot(parent, allowGrow: true);
            WriteNewEntry(slot, name, ArchiveAttribute, startCluster, (uint)data.Length);
        }

        /// <summary>
        /// Deletes a file: frees its cluster chain and marks its directory entry as deleted.
        /// </summary>
        /// <param name="path">
        /// Path of the file.
        /// </param>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the file system is not initialized.
        /// </exception>
        /// <exception cref="ArgumentException">
        /// Thrown when <paramref name="path"/> is the root.
        /// </exception>
        /// <exception cref="DirectoryNotFoundException">
        /// Thrown when the parent directory does not exist.
        /// </exception>
        /// <exception cref="FileNotFoundException">
        /// Thrown when the file does not exist.
        /// </exception>
        /// <exception cref="IOException">
        /// Thrown when <paramref name="path"/> names a directory.
        /// </exception>
        public void DeleteFile(string path)
        {
            EnsureInitialized();
            (DirCursor parent, string name) = ResolveParentAndName(path);
            RawEntry raw = FindEntryInDirectory(parent, name) ?? throw new FileNotFoundException($"File not found: {path}");

            if (raw.Entry.IsDirectory)
            {
                throw new IOException($"'{path}' is a directory — use DeleteDirectory instead");
            }

            if (raw.Entry.StartCluster >= Fat16FirstDataCluster)
            {
                FreeChain(raw.Entry.StartCluster);
            }

            MarkSlotDeleted(raw.Lba, raw.Offset);
        }

        /// <summary>
        /// Gets metadata of a file or directory from its directory entry.
        /// </summary>
        /// <param name="path">
        /// Path of the file or directory.
        /// </param>
        /// <returns>
        /// The metadata, or <c>null</c> when no entry is found for <paramref name="path"/>.
        /// </returns>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the file system is not initialized.
        /// </exception>
        public FileMetadata? GetMetadata(string path)
        {
            EnsureInitialized();

            // The root directory has no directory entry of its own; it is always there.
            if (SplitPath(path).Length == 0)
            {
                return new FileMetadata
                {
                    Name = "/",
                    Path = "/",
                    IsDirectory = true,
                    FileType = "DIR",
                    UrnIdentifier = UrnIdentifier.Encode("/")
                };
            }

            RawEntry? raw = FindEntryByPath(path);
            if (raw == null)
            {
                return null;
            }

            FileMetadata metadata = ToMetadata(raw.Value.Entry);
            metadata.Path = ChildPath(path, string.Empty).TrimEnd('/');
            if (metadata.Path.Length == 0)
            {
                metadata.Path = "/";
            }
            return metadata;
        }

        /// <inheritdoc/>
        /// <remarks>
        /// Counted from the FAT: a cluster whose entry is 0 is free. The total is every data cluster
        /// after the reserved sectors, the FATs and the root directory, so a freshly formatted
        /// 1.44 MB disk has 2847 clusters of 512 bytes (1,457,664 bytes, the bytes free MS-DOS
        /// CHKDSK shows) and a 720 KB disk 713 clusters of 1024 bytes (730,112).
        /// </remarks>
        public bool TryGetSpace(out long freeBytes, out long totalBytes)
        {
            freeBytes = 0;
            totalBytes = 0;
            if (_bootSector == null)
            {
                return false;
            }

            freeBytes = (long)GetBlocksFree() * _bootSector.BytesPerSector;
            totalBytes = (long)GetTotalDataClusters() * _bootSector.SectorsPerCluster * _bootSector.BytesPerSector;
            return true;
        }

        /// <summary>
        /// Counts the free clusters in the FAT and gives the result in sectors.
        /// </summary>
        /// <returns>
        /// The number of free sectors: free clusters times sectors per cluster.
        /// </returns>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the file system is not initialized.
        /// </exception>
        public int GetBlocksFree()
        {
            EnsureInitialized();

            int freeClusters = 0;
            uint totalClusters = GetTotalDataClusters();

            for (uint cluster = Fat16FirstDataCluster; cluster < totalClusters + Fat16FirstDataCluster; cluster++)
            {
                if (ReadFatEntry(cluster) == 0)
                {
                    freeClusters++;
                }
            }

            return freeClusters * _bootSector!.SectorsPerCluster;
        }

        /// <summary>
        /// Creates a directory with one zeroed cluster holding its dot and dot-dot entries.
        /// </summary>
        /// <param name="path">
        /// Path of the new directory. Its parent must exist.
        /// </param>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the file system is not initialized.
        /// </exception>
        /// <exception cref="ArgumentException">
        /// Thrown when <paramref name="path"/> is the root or its name is not a valid 8.3 short name.
        /// </exception>
        /// <exception cref="DirectoryNotFoundException">
        /// Thrown when the parent directory does not exist.
        /// </exception>
        /// <exception cref="IOException">
        /// Thrown when the name already exists, the disk is full, or the parent directory is full.
        /// </exception>
        public void CreateDirectory(string path)
        {
            EnsureInitialized();
            (DirCursor parent, string name) = ResolveParentAndName(path);
            ValidateShortName(name);

            if (FindEntryInDirectory(parent, name).HasValue)
            {
                throw new IOException($"'{name}' already exists");
            }

            uint newCluster = AllocateSingleZeroedCluster();
            WriteDotEntries(newCluster, parent);

            EntrySlot slot = FindFreeSlot(parent, allowGrow: true);
            WriteNewEntry(slot, name, DirectoryAttribute, newCluster, 0);
        }

        /// <summary>
        /// Deletes an empty directory: frees its cluster chain and marks its entry as deleted.
        /// </summary>
        /// <param name="path">
        /// Path of the directory.
        /// </param>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the file system is not initialized.
        /// </exception>
        /// <exception cref="ArgumentException">
        /// Thrown when <paramref name="path"/> is the root.
        /// </exception>
        /// <exception cref="DirectoryNotFoundException">
        /// Thrown when the directory or its parent does not exist.
        /// </exception>
        /// <exception cref="IOException">
        /// Thrown when <paramref name="path"/> names a file or the directory is not empty.
        /// </exception>
        public void DeleteDirectory(string path)
        {
            EnsureInitialized();
            (DirCursor parent, string name) = ResolveParentAndName(path);
            RawEntry raw = FindEntryInDirectory(parent, name) ?? throw new DirectoryNotFoundException($"Directory not found: {path}");

            if (!raw.Entry.IsDirectory)
            {
                throw new IOException($"'{path}' is a file — use DeleteFile instead");
            }

            DirCursor target = DirCursor.Sub(raw.Entry.StartCluster);
            if (ListDirectoryEntries(target).Length > 0)
            {
                throw new IOException($"Directory '{path}' is not empty");
            }

            FreeChain(raw.Entry.StartCluster);
            MarkSlotDeleted(raw.Lba, raw.Offset);
        }

        /// <summary>
        /// Renames a file or directory, or moves it to another directory.
        /// </summary>
        /// <remarks>
        /// In the same directory only the name bytes are rewritten. A move to another directory deletes the old
        /// entry and writes a new one with the same attributes, start cluster and size; the data is not copied.
        /// When a directory is moved this way, its own dot-dot entry is rewritten to name the new parent
        /// (cluster 0 when the new parent is the root).
        /// </remarks>
        /// <param name="oldPath">
        /// Current path.
        /// </param>
        /// <param name="newPath">
        /// New path. Its parent must exist and its name must be a valid 8.3 short name.
        /// </param>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the file system is not initialized.
        /// </exception>
        /// <exception cref="ArgumentException">
        /// Thrown when a path is the root or the new name is not a valid 8.3 short name.
        /// </exception>
        /// <exception cref="DirectoryNotFoundException">
        /// Thrown when a parent directory does not exist.
        /// </exception>
        /// <exception cref="FileNotFoundException">
        /// Thrown when <paramref name="oldPath"/> does not exist.
        /// </exception>
        /// <exception cref="IOException">
        /// Thrown when <paramref name="newPath"/> already exists or the target directory is full.
        /// </exception>
        public void Rename(string oldPath, string newPath)
        {
            EnsureInitialized();
            (DirCursor oldParent, string oldName) = ResolveParentAndName(oldPath);
            (DirCursor newParent, string newName) = ResolveParentAndName(newPath);
            ValidateShortName(newName);

            RawEntry raw = FindEntryInDirectory(oldParent, oldName) ?? throw new FileNotFoundException($"Path not found: {oldPath}");

            if (FindEntryInDirectory(newParent, newName).HasValue)
            {
                throw new IOException($"'{newPath}' already exists");
            }

            if (DirCursorsEqual(oldParent, newParent))
            {
                WriteEntryName(raw.Lba, raw.Offset, newName);
                return;
            }

            MarkSlotDeleted(raw.Lba, raw.Offset);
            EntrySlot slot = FindFreeSlot(newParent, allowGrow: true);
            WriteNewEntry(slot, newName, raw.Entry.Attributes, raw.Entry.StartCluster, raw.Entry.FileSize);

            // A moved directory still names its old parent in its dot-dot entry: repoint it.
            if (raw.Entry.IsDirectory)
            {
                WriteDotDotCluster(raw.Entry.StartCluster, newParent);
            }
        }

        // ===================================================================
        // PATH RESOLUTION
        // ===================================================================

        private DirCursor ResolveDirectory(string path)
        {
            string[] segments = SplitPath(path);
            DirCursor cursor = DirCursor.Root;

            for (int i = 0; i < segments.Length; i++)
            {
                RawEntry entry = FindEntryInDirectory(cursor, segments[i])
                    ?? throw new DirectoryNotFoundException($"Directory not found: {segments[i]}");

                if (!entry.Entry.IsDirectory)
                {
                    throw new DirectoryNotFoundException($"'{segments[i]}' is not a directory");
                }

                cursor = DirCursor.Sub(entry.Entry.StartCluster);
            }

            return cursor;
        }

        private (DirCursor Parent, string Name) ResolveParentAndName(string path)
        {
            string[] segments = SplitPath(path);
            if (segments.Length == 0)
            {
                throw new ArgumentException("Path must reference a file or directory name, not root", nameof(path));
            }

            DirCursor cursor = DirCursor.Root;
            for (int i = 0; i < segments.Length - 1; i++)
            {
                RawEntry entry = FindEntryInDirectory(cursor, segments[i])
                    ?? throw new DirectoryNotFoundException($"Directory not found: {segments[i]}");

                if (!entry.Entry.IsDirectory)
                {
                    throw new DirectoryNotFoundException($"'{segments[i]}' is not a directory");
                }

                cursor = DirCursor.Sub(entry.Entry.StartCluster);
            }

            return (cursor, segments[segments.Length - 1]);
        }

        // The directory entry a path names, or null. The root directory has none, and neither has a path with a folder
        // in it that is missing or is a file.
        private RawEntry? FindEntryByPath(string path)
        {
            string[] segments = SplitPath(path);
            if (segments.Length == 0)
            {
                return null;
            }

            DirCursor cursor = DirCursor.Root;
            for (int i = 0; i < segments.Length - 1; i++)
            {
                RawEntry? folder = FindEntryInDirectory(cursor, segments[i]);
                if (!folder.HasValue || !folder.Value.Entry.IsDirectory)
                {
                    return null;
                }

                cursor = DirCursor.Sub(folder.Value.Entry.StartCluster);
            }

            return FindEntryInDirectory(cursor, segments[segments.Length - 1]);
        }

        private static string[] SplitPath(string path)
        {
            if (string.IsNullOrEmpty(path) || path == "/")
            {
                return Array.Empty<string>();
            }

            string trimmed = path.Trim('/');
            return trimmed.Length == 0 ? Array.Empty<string>() : trimmed.Split('/');
        }

        private static bool DirCursorsEqual(DirCursor a, DirCursor b)
        {
            if (a.IsRoot != b.IsRoot)
            {
                return false;
            }

            return a.IsRoot || a.StartCluster == b.StartCluster;
        }

        // ===================================================================
        // BOOT SECTOR / FAT TABLE
        // ===================================================================

        private FatBootSector ParseBootSector(byte[] data)
        {
            FatBootSector boot = new FatBootSector
            {
                BytesPerSector = (ushort)(data[11] | (data[12] << 8)),
                SectorsPerCluster = data[13],
                ReservedSectors = (ushort)(data[14] | (data[15] << 8)),
                NumberOfFATs = data[16],
                RootEntryCount = (ushort)(data[17] | (data[18] << 8)),
                TotalSectors = (ushort)(data[19] | (data[20] << 8)),
                MediaDescriptor = data[21],
                SectorsPerFAT = (ushort)(data[22] | (data[23] << 8))
            };

            if (boot.TotalSectors == 0)
            {
                boot.TotalSectors = (uint)(data[32] | (data[33] << 8) | (data[34] << 16) | (data[35] << 24));
            }

            if (boot.BytesPerSector != 512 && boot.BytesPerSector != 1024 && boot.BytesPerSector != 2048 && boot.BytesPerSector != 4096)
            {
                throw new InvalidDataException($"Invalid bytes per sector: {boot.BytesPerSector}");
            }

            if (boot.SectorsPerCluster == 0 || boot.SectorsPerCluster > 128)
            {
                throw new InvalidDataException($"Invalid sectors per cluster: {boot.SectorsPerCluster}");
            }

            if (boot.NumberOfFATs == 0 || boot.NumberOfFATs > 2)
            {
                throw new InvalidDataException($"Invalid number of FATs: {boot.NumberOfFATs}");
            }

            if (boot.SectorsPerFAT == 0)
            {
                throw new InvalidDataException("Invalid sectors per FAT: 0");
            }

            return boot;
        }

        private void ReadFatTable()
        {
            uint fatSizeBytes = (uint)(_bootSector!.SectorsPerFAT * _bootSector.BytesPerSector);
            _fatTable = new byte[fatSizeBytes];

            uint fatStart = _bootSector.ReservedSectors;

            for (int i = 0; i < _bootSector.SectorsPerFAT; i++)
            {
                byte[] sectorData = new byte[_bootSector.BytesPerSector];
                _device!.ReadBlock(BlockAddress.FromLBA(fatStart + (uint)i), sectorData);
                Array.Copy(sectorData, 0, _fatTable, i * _bootSector.BytesPerSector, _bootSector.BytesPerSector);
            }
        }

        private void FlushFatTable()
        {
            uint fatStart = _bootSector!.ReservedSectors;
            WriteFatCopy(fatStart);
            if (_bootSector.NumberOfFATs > 1)
            {
                WriteFatCopy(fatStart + _bootSector.SectorsPerFAT);
            }
        }

        private void WriteFatCopy(uint startSector)
        {
            for (int i = 0; i < _bootSector!.SectorsPerFAT; i++)
            {
                byte[] sectorData = new byte[_bootSector.BytesPerSector];
                Array.Copy(_fatTable!, i * _bootSector.BytesPerSector, sectorData, 0, _bootSector.BytesPerSector);
                _device!.WriteBlock(BlockAddress.FromLBA(startSector + (uint)i), sectorData);
            }
        }

        private uint ReadFatEntry(uint cluster)
        {
            // FAT16: 2 bytes per entry
            long offset = cluster * 2;
            if (offset >= _fatTable!.Length - 1)
            {
                return Fat16EndOfChain;
            }

            return (uint)(_fatTable[offset] | (_fatTable[offset + 1] << 8));
        }

        private void WriteFatEntry(uint cluster, uint value)
        {
            long offset = cluster * 2;
            _fatTable![offset] = (byte)(value & 0xFF);
            _fatTable[offset + 1] = (byte)((value >> 8) & 0xFF);
            FlushFatTable();
        }

        private uint GetTotalDataClusters()
        {
            uint dataSectors = _bootSector!.TotalSectors - _dataStart;
            return dataSectors / _bootSector.SectorsPerCluster;
        }

        // Refuses a write that cannot fit, BEFORE anything on the disk changes: the clusters the new
        // data needs, plus one when the directory must grow for a new entry, must not be more than
        // the free clusters plus the clusters the old file of the same name gives back. Before
        // 2026-11-18 an overwrite freed the old file's clusters first and then ran out part way, so
        // the old file was lost and a broken chain was left; a new file that did not fit kept the
        // clusters it had taken before running out.
        private void EnsureRoomForWrite(string path, DirCursor parent, int dataLength, RawEntry? existing)
        {
            long clusterBytes = (long)_bootSector!.SectorsPerCluster * _bootSector.BytesPerSector;
            long needed = (dataLength + clusterBytes - 1) / clusterBytes;
            long givenBack = 0;
            if (existing.HasValue)
            {
                givenBack = CountChainClusters(existing.Value.Entry.StartCluster);
            }
            else if (!HasFreeSlot(parent))
            {
                if (parent.IsRoot)
                {
                    throw new IOException($"Root directory is full and cannot grow (FAT12/16 fixed-size root); '{path}' was not written");
                }

                needed++;
            }

            long free = GetBlocksFree() / _bootSector.SectorsPerCluster;
            if (needed > free + givenBack)
            {
                throw new IOException(
                    $"Disk full: '{path}' needs {needed * clusterBytes} bytes but only {(free + givenBack) * clusterBytes} are free; nothing was written");
            }
        }

        // The number of clusters in a chain, 0 for an empty file; stops at the end mark and never
        // counts more clusters than the disk has, so a looped chain cannot hang the count.
        private long CountChainClusters(uint startCluster)
        {
            long total = GetTotalDataClusters();
            long count = 0;
            uint cluster = startCluster;
            while (cluster >= Fat16FirstDataCluster && cluster < Fat16ReservedThreshold && count <= total)
            {
                count++;
                cluster = ReadFatEntry(cluster);
            }
            return count;
        }

        // Whether a directory has a free entry (never used or deleted) without growing it.
        private bool HasFreeSlot(DirCursor dir)
        {
            uint[] lbas = GetDirLbas(dir);
            byte[] sectorData = new byte[_bootSector!.BytesPerSector];
            for (int s = 0; s < lbas.Length; s++)
            {
                _device!.ReadBlock(BlockAddress.FromLBA(lbas[s]), sectorData);
                for (int i = 0; i < _bootSector.BytesPerSector; i += DirEntrySize)
                {
                    if (sectorData[i] == EndOfDirectoryMarker || sectorData[i] == DeletedEntryMarker)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private uint FindFreeCluster()
        {
            uint totalClusters = GetTotalDataClusters();
            for (uint cluster = Fat16FirstDataCluster; cluster < totalClusters + Fat16FirstDataCluster; cluster++)
            {
                if (ReadFatEntry(cluster) == 0)
                {
                    return cluster;
                }
            }

            throw new IOException("No free space left on disk");
        }

        private void FreeChain(uint startCluster)
        {
            uint cluster = startCluster;
            while (cluster >= Fat16FirstDataCluster && cluster < Fat16ReservedThreshold)
            {
                uint next = ReadFatEntry(cluster);
                WriteFatEntry(cluster, 0);
                cluster = next;
            }
        }

        // ===================================================================
        // CLUSTER ALLOCATION AND FILE DATA
        // ===================================================================

        private uint AllocateAndWriteChain(byte[] data)
        {
            int clusterSizeBytes = _bootSector!.SectorsPerCluster * _bootSector.BytesPerSector;
            int clustersNeeded = (data.Length + clusterSizeBytes - 1) / clusterSizeBytes;

            uint firstCluster = 0;
            uint previousCluster = 0;
            int bytesWritten = 0;

            for (int c = 0; c < clustersNeeded; c++)
            {
                uint cluster = FindFreeCluster();
                WriteFatEntry(cluster, Fat16EndOfChain);

                if (c == 0)
                {
                    firstCluster = cluster;
                }
                else
                {
                    WriteFatEntry(previousCluster, cluster);
                }

                uint lba = ClusterToLBA(cluster);
                for (int s = 0; s < _bootSector.SectorsPerCluster; s++)
                {
                    byte[] sectorData = new byte[_bootSector.BytesPerSector];
                    int remaining = data.Length - bytesWritten;
                    if (remaining > 0)
                    {
                        int toCopy = Math.Min(remaining, _bootSector.BytesPerSector);
                        Array.Copy(data, bytesWritten, sectorData, 0, toCopy);
                        bytesWritten += toCopy;
                    }

                    _device!.WriteBlock(BlockAddress.FromLBA(lba + (uint)s), sectorData);
                }

                previousCluster = cluster;
            }

            return firstCluster;
        }

        private uint AllocateSingleZeroedCluster()
        {
            uint cluster = FindFreeCluster();
            WriteFatEntry(cluster, Fat16EndOfChain);

            uint lba = ClusterToLBA(cluster);
            byte[] zeroSector = new byte[_bootSector!.BytesPerSector];
            for (int s = 0; s < _bootSector.SectorsPerCluster; s++)
            {
                _device!.WriteBlock(BlockAddress.FromLBA(lba + (uint)s), zeroSector);
            }

            return cluster;
        }

        private byte[] ReadFileData(uint startCluster, uint fileSize)
        {
            byte[] fileData = new byte[fileSize];
            uint cluster = startCluster;
            uint bytesRemaining = fileSize;
            int written = 0;

            while (cluster >= Fat16FirstDataCluster && cluster < Fat16ReservedThreshold && bytesRemaining > 0)
            {
                uint lba = ClusterToLBA(cluster);

                for (int i = 0; i < _bootSector!.SectorsPerCluster && bytesRemaining > 0; i++)
                {
                    byte[] sectorData = new byte[_bootSector.BytesPerSector];
                    _device!.ReadBlock(BlockAddress.FromLBA(lba + (uint)i), sectorData);

                    uint bytesToCopy = Math.Min(bytesRemaining, (uint)_bootSector.BytesPerSector);
                    Array.Copy(sectorData, 0, fileData, written, (int)bytesToCopy);
                    written += (int)bytesToCopy;
                    bytesRemaining -= bytesToCopy;
                }

                cluster = ReadFatEntry(cluster);
            }

            return fileData;
        }

        private uint ClusterToLBA(uint cluster)
        {
            return _dataStart + ((cluster - Fat16FirstDataCluster) * _bootSector!.SectorsPerCluster);
        }

        // ===================================================================
        // DIRECTORY SCANNING (root: fixed sector range; subdir: cluster chain)
        // ===================================================================

        private uint[] GetDirLbas(DirCursor dir)
        {
            if (dir.IsRoot)
            {
                uint[] lbas = new uint[_rootDirSectors];
                for (int i = 0; i < lbas.Length; i++)
                {
                    lbas[i] = _rootDirStart + (uint)i;
                }

                return lbas;
            }

            List<uint> result = new List<uint>();
            uint cluster = dir.StartCluster;
            while (cluster >= Fat16FirstDataCluster && cluster < Fat16ReservedThreshold)
            {
                uint lba = ClusterToLBA(cluster);
                for (int s = 0; s < _bootSector!.SectorsPerCluster; s++)
                {
                    result.Add(lba + (uint)s);
                }

                cluster = ReadFatEntry(cluster);
            }

            return result.ToArray();
        }

        private DirectoryEntry[] ListDirectoryEntries(DirCursor dir)
        {
            List<DirectoryEntry> entries = new List<DirectoryEntry>();
            uint[] lbas = GetDirLbas(dir);

            for (int s = 0; s < lbas.Length; s++)
            {
                byte[] sectorData = new byte[_bootSector!.BytesPerSector];
                _device!.ReadBlock(BlockAddress.FromLBA(lbas[s]), sectorData);

                for (int i = 0; i < _bootSector.BytesPerSector; i += DirEntrySize)
                {
                    if (sectorData[i] == EndOfDirectoryMarker)
                    {
                        return entries.ToArray();
                    }

                    if (sectorData[i] == DeletedEntryMarker)
                    {
                        continue;
                    }

                    byte attributes = sectorData[i + 11];
                    if ((attributes & VolumeLabelAttribute) != 0 || (attributes & LfnAttributeMask) == LfnAttributeMask)
                    {
                        continue;
                    }

                    FatDirectoryEntry entry = ParseDirectoryEntry(sectorData, i);
                    if (entry.FileName == "." || entry.FileName == "..")
                    {
                        continue;
                    }

                    entries.Add(new DirectoryEntry { Name = entry.FileName, Metadata = ToMetadata(entry) });
                }
            }

            return entries.ToArray();
        }

        private RawEntry? FindEntryInDirectory(DirCursor dir, string name)
        {
            uint[] lbas = GetDirLbas(dir);

            for (int s = 0; s < lbas.Length; s++)
            {
                byte[] sectorData = new byte[_bootSector!.BytesPerSector];
                _device!.ReadBlock(BlockAddress.FromLBA(lbas[s]), sectorData);

                for (int i = 0; i < _bootSector.BytesPerSector; i += DirEntrySize)
                {
                    if (sectorData[i] == EndOfDirectoryMarker)
                    {
                        return null;
                    }

                    if (sectorData[i] == DeletedEntryMarker)
                    {
                        continue;
                    }

                    byte attributes = sectorData[i + 11];
                    if ((attributes & VolumeLabelAttribute) != 0 || (attributes & LfnAttributeMask) == LfnAttributeMask)
                    {
                        continue;
                    }

                    FatDirectoryEntry entry = ParseDirectoryEntry(sectorData, i);
                    if (string.Equals(entry.FileName, name, StringComparison.OrdinalIgnoreCase))
                    {
                        return new RawEntry { Lba = lbas[s], Offset = i, Entry = entry };
                    }
                }
            }

            return null;
        }

        private EntrySlot FindFreeSlot(DirCursor dir, bool allowGrow)
        {
            uint[] lbas = GetDirLbas(dir);

            for (int s = 0; s < lbas.Length; s++)
            {
                byte[] sectorData = new byte[_bootSector!.BytesPerSector];
                _device!.ReadBlock(BlockAddress.FromLBA(lbas[s]), sectorData);

                for (int i = 0; i < _bootSector.BytesPerSector; i += DirEntrySize)
                {
                    if (sectorData[i] == EndOfDirectoryMarker || sectorData[i] == DeletedEntryMarker)
                    {
                        return new EntrySlot { Lba = lbas[s], Offset = i };
                    }
                }
            }

            if (dir.IsRoot)
            {
                throw new IOException("Root directory is full and cannot grow (FAT12/16 fixed-size root)");
            }

            if (!allowGrow)
            {
                throw new IOException("Directory is full");
            }

            uint lastCluster = FindLastCluster(dir.StartCluster);
            uint newCluster = FindFreeCluster();
            WriteFatEntry(lastCluster, newCluster);
            WriteFatEntry(newCluster, Fat16EndOfChain);

            uint newLba = ClusterToLBA(newCluster);
            byte[] zeroSector = new byte[_bootSector!.BytesPerSector];
            for (int s = 0; s < _bootSector.SectorsPerCluster; s++)
            {
                _device!.WriteBlock(BlockAddress.FromLBA(newLba + (uint)s), zeroSector);
            }

            return new EntrySlot { Lba = newLba, Offset = 0 };
        }

        private uint FindLastCluster(uint startCluster)
        {
            uint cluster = startCluster;
            uint next = ReadFatEntry(cluster);
            while (next >= Fat16FirstDataCluster && next < Fat16ReservedThreshold)
            {
                cluster = next;
                next = ReadFatEntry(cluster);
            }

            return cluster;
        }

        // Points the dot-dot entry (second entry of the first cluster) of a directory at its new parent.
        // Cluster 0 stands for the root, as WriteDotEntries writes it.
        private void WriteDotDotCluster(uint dirCluster, DirCursor parent)
        {
            uint lba = ClusterToLBA(dirCluster);
            byte[] sector = new byte[_bootSector!.BytesPerSector];
            _device!.ReadBlock(BlockAddress.FromLBA(lba), sector);

            if (sector[DirEntrySize] != (byte)'.' || sector[DirEntrySize + 1] != (byte)'.')
            {
                return;
            }

            uint parentCluster = parent.IsRoot ? 0u : parent.StartCluster;
            sector[DirEntrySize + 26] = (byte)(parentCluster & 0xFF);
            sector[DirEntrySize + 27] = (byte)((parentCluster >> 8) & 0xFF);

            _device.WriteBlock(BlockAddress.FromLBA(lba), sector);
        }

        private void WriteDotEntries(uint newCluster, DirCursor parent)
        {
            uint lba = ClusterToLBA(newCluster);
            byte[] sector = new byte[_bootSector!.BytesPerSector];

            uint parentCluster = parent.IsRoot ? 0u : parent.StartCluster;
            WriteRawEntryBytes(sector, 0, ".", DirectoryAttribute, newCluster, 0);
            WriteRawEntryBytes(sector, DirEntrySize, "..", DirectoryAttribute, parentCluster, 0);

            _device!.WriteBlock(BlockAddress.FromLBA(lba), sector);
        }

        // ===================================================================
        // DIRECTORY ENTRY BYTE LAYOUT
        // ===================================================================

        private FatDirectoryEntry ParseDirectoryEntry(byte[] data, int offset)
        {
            string name = Encoding.ASCII.GetString(data, offset, 8).TrimEnd();
            string ext = Encoding.ASCII.GetString(data, offset + 8, 3).TrimEnd();
            string fileName = string.IsNullOrEmpty(ext) ? name : $"{name}.{ext}";

            byte attributes = data[offset + 11];
            ushort startClusterLow = (ushort)(data[offset + 26] | (data[offset + 27] << 8));
            uint fileSize = (uint)(data[offset + 28] | (data[offset + 29] << 8) | (data[offset + 30] << 16) | (data[offset + 31] << 24));

            return new FatDirectoryEntry
            {
                FileName = fileName,
                Attributes = attributes,
                StartCluster = startClusterLow,
                FileSize = fileSize,
                IsDirectory = (attributes & DirectoryAttribute) != 0
            };
        }

        private void WriteNewEntry(EntrySlot slot, string name, byte attributes, uint startCluster, uint fileSize)
        {
            byte[] sector = new byte[_bootSector!.BytesPerSector];
            _device!.ReadBlock(BlockAddress.FromLBA(slot.Lba), sector);
            WriteRawEntryBytes(sector, slot.Offset, name, attributes, startCluster, fileSize);
            _device.WriteBlock(BlockAddress.FromLBA(slot.Lba), sector);
        }

        private void WriteEntryFields(uint lba, int offset, uint startCluster, uint fileSize, byte attributes)
        {
            byte[] sector = new byte[_bootSector!.BytesPerSector];
            _device!.ReadBlock(BlockAddress.FromLBA(lba), sector);

            sector[offset + 11] = attributes;
            sector[offset + 26] = (byte)(startCluster & 0xFF);
            sector[offset + 27] = (byte)((startCluster >> 8) & 0xFF);
            sector[offset + 28] = (byte)(fileSize & 0xFF);
            sector[offset + 29] = (byte)((fileSize >> 8) & 0xFF);
            sector[offset + 30] = (byte)((fileSize >> 16) & 0xFF);
            sector[offset + 31] = (byte)((fileSize >> 24) & 0xFF);

            _device.WriteBlock(BlockAddress.FromLBA(lba), sector);
        }

        private void WriteEntryName(uint lba, int offset, string name)
        {
            byte[] sector = new byte[_bootSector!.BytesPerSector];
            _device!.ReadBlock(BlockAddress.FromLBA(lba), sector);
            WriteNameBytes(sector, offset, name);
            _device.WriteBlock(BlockAddress.FromLBA(lba), sector);
        }

        private void MarkSlotDeleted(uint lba, int offset)
        {
            byte[] sector = new byte[_bootSector!.BytesPerSector];
            _device!.ReadBlock(BlockAddress.FromLBA(lba), sector);
            sector[offset] = DeletedEntryMarker;
            _device.WriteBlock(BlockAddress.FromLBA(lba), sector);
        }

        private static void WriteRawEntryBytes(byte[] sector, int offset, string name, byte attributes, uint startCluster, uint fileSize)
        {
            WriteNameBytes(sector, offset, name);
            sector[offset + 11] = attributes;
            sector[offset + 26] = (byte)(startCluster & 0xFF);
            sector[offset + 27] = (byte)((startCluster >> 8) & 0xFF);
            sector[offset + 28] = (byte)(fileSize & 0xFF);
            sector[offset + 29] = (byte)((fileSize >> 8) & 0xFF);
            sector[offset + 30] = (byte)((fileSize >> 16) & 0xFF);
            sector[offset + 31] = (byte)((fileSize >> 24) & 0xFF);
        }

        private static void WriteNameBytes(byte[] sector, int offset, string name)
        {
            for (int i = 0; i < 11; i++)
            {
                sector[offset + i] = (byte)' ';
            }

            if (name == "." || name == "..")
            {
                for (int i = 0; i < name.Length; i++)
                {
                    sector[offset + i] = (byte)name[i];
                }

                return;
            }

            int dot = name.LastIndexOf('.');
            string baseName = dot >= 0 ? name.Substring(0, dot) : name;
            string ext = dot >= 0 ? name.Substring(dot + 1) : string.Empty;

            baseName = baseName.ToUpperInvariant();
            ext = ext.ToUpperInvariant();

            for (int i = 0; i < baseName.Length && i < 8; i++)
            {
                sector[offset + i] = (byte)baseName[i];
            }

            for (int i = 0; i < ext.Length && i < 3; i++)
            {
                sector[offset + 8 + i] = (byte)ext[i];
            }
        }

        private static void ValidateShortName(string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                throw new ArgumentException("Name cannot be empty", nameof(name));
            }

            int dot = name.LastIndexOf('.');
            string baseName = dot >= 0 ? name.Substring(0, dot) : name;
            string ext = dot >= 0 ? name.Substring(dot + 1) : string.Empty;

            if (baseName.Length == 0 || baseName.Length > 8 || ext.Length > 3)
            {
                throw new ArgumentException($"'{name}' is not a valid 8.3 short name (long filenames are not supported for write)", nameof(name));
            }
        }

        private static FileMetadata ToMetadata(FatDirectoryEntry entry)
        {
            return new FileMetadata
            {
                Name = entry.FileName,
                Path = "/" + entry.FileName,
                IsDirectory = entry.IsDirectory,
                Size = entry.FileSize,
                FileType = entry.IsDirectory ? "DIR" : "FILE",
                Attributes = entry.Attributes.ToString("X2"),
                UrnIdentifier = UrnIdentifier.Encode(entry.FileName)
            };
        }

        private void ReadVolumeLabel()
        {
            byte[] rootDir = new byte[_bootSector!.BytesPerSector];
            _device!.ReadBlock(BlockAddress.FromLBA(_rootDirStart), rootDir);

            for (int i = 0; i < rootDir.Length; i += DirEntrySize)
            {
                if (rootDir[i] == EndOfDirectoryMarker || rootDir[i] == DeletedEntryMarker)
                {
                    continue;
                }

                byte attributes = rootDir[i + 11];
                if ((attributes & VolumeLabelAttribute) != 0)
                {
                    _volumeLabel = Encoding.ASCII.GetString(rootDir, i, 11).Trim();
                    return;
                }
            }

            _volumeLabel = "NO NAME";
        }

        private void EnsureInitialized()
        {
            if (_device == null || _bootSector == null)
            {
                throw new InvalidOperationException("FAT16 filesystem not initialized");
            }
        }

        // ===================================================================
        // INTERNAL STRUCTURES
        // ===================================================================

        private class FatDirectoryEntry
        {
            public string FileName { get; set; } = string.Empty;
            public byte Attributes { get; set; }
            public uint StartCluster { get; set; }
            public uint FileSize { get; set; }
            public bool IsDirectory { get; set; }
        }

        private class FatBootSector
        {
            public ushort BytesPerSector { get; set; }
            public byte SectorsPerCluster { get; set; }
            public ushort ReservedSectors { get; set; }
            public byte NumberOfFATs { get; set; }
            public ushort RootEntryCount { get; set; }
            public uint TotalSectors { get; set; }
            public byte MediaDescriptor { get; set; }
            public ushort SectorsPerFAT { get; set; }
        }

        private readonly struct DirCursor
        {
            public bool IsRoot { get; }
            public uint StartCluster { get; }

            private DirCursor(bool isRoot, uint startCluster)
            {
                IsRoot = isRoot;
                StartCluster = startCluster;
            }

            public static DirCursor Root => new DirCursor(true, 0);
            public static DirCursor Sub(uint startCluster) => new DirCursor(false, startCluster);
        }

        private readonly struct RawEntry
        {
            public uint Lba { get; init; }
            public int Offset { get; init; }
            public FatDirectoryEntry Entry { get; init; }
        }

        private readonly struct EntrySlot
        {
            public uint Lba { get; init; }
            public int Offset { get; init; }
        }

        // The path of an entry in a folder: the folder's path (any slashes at its ends dropped), a
        // slash, and the name. The root gives "/NAME".
        private static string ChildPath(string folder, string name)
        {
            string trimmed = (folder ?? string.Empty).Replace((char)0x5C, '/').Trim('/');
            return trimmed.Length == 0 ? "/" + name : "/" + trimmed + "/" + name;
        }

        private static DirectoryEntry[] WithPaths(string folder, DirectoryEntry[] entries)
        {
            for (int i = 0; i < entries.Length; i++)
            {
                entries[i].Metadata.Path = ChildPath(folder, entries[i].Name);
            }

            return entries;
        }
    }
}
