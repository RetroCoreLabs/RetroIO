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
using System.Text;
using RetroIO.Storage.Core;

namespace RetroIO.Storage.Formats.FileSystems
{
    /// <summary>
    /// What FAT12, FAT16 and FAT32 share: folders, names, chains of clusters, reading and writing, and formatting. Folders may
    /// be nested to any depth.
    /// </summary>
    /// <remarks>
    /// The three differ only in how an entry of the file allocation table is stored, in the value that ends a chain, and in where
    /// the top folder lies: FAT12 and FAT16 have a fixed area for it, in FAT32 it is a chain like any other folder. The layout is
    /// that of the Microsoft FAT specification (fatgen103).
    /// </remarks>
    public abstract class FatFileSystem : IBlockFileSystem, ISpaceReport
    {
        private const int DirEntrySize = 32;
        private const int EndOfDirectoryMarker = 0x00;
        private const int DeletedEntryMarker = 0xE5;
        private const int VolumeLabelAttribute = 0x08;
        private const int DirectoryAttribute = 0x10;
        private const int ArchiveAttribute = 0x20;
        private const int LfnAttributeMask = 0x0F;
        private const uint FirstDataCluster = 2;

        private readonly uint _endOfChain;
        private readonly uint _firstReserved; // clusters from here on are not data: end of chain
        private IBlockDevice? _device;
        private string _volumeLabel = string.Empty;
        private FatBootSector? _bootSector;
        private byte[]? _fatTable;
        private uint _rootDirStart;
        private uint _rootDirSectors;
        private uint _dataStart;

        /// <summary>
        /// Makes the shared part.
        /// </summary>
        /// <param name="endOfChain">
        /// The entry that ends a chain when it is written: every bit of an entry set. The seven values below it end a chain too.
        /// </param>
        private protected FatFileSystem(uint endOfChain)
        {
            _endOfChain = endOfChain;
            _firstReserved = endOfChain - 7;
        }

        /// <summary>
        /// Gets the file system type identifier: <c>FAT12</c>, <c>FAT16</c> or <c>FAT32</c>.
        /// </summary>
        public abstract string FileSystemType { get; }

        /// <summary>
        /// Gets the volume label read by <see cref="Initialize(IBlockDevice)"/>.
        /// </summary>
        /// <value>
        /// The label entry of the top folder, else <c>NO NAME</c>; FAT32 looks in the boot sector before that. An empty string before
        /// <see cref="Initialize(IBlockDevice)"/>.
        /// </value>
        public string VolumeLabel => _volumeLabel;

        /// <summary>
        /// Gets <c>.</c>, the separator between file name and extension in FAT.
        /// </summary>
        public string ExtensionSeparator => ".";

        /// <inheritdoc/>
        public abstract bool CanHandle(IBlockDevice device);

        /// <summary>
        /// Gets what comes before the paths of the files: <c>/C</c> for a partition that is shown as a folder, else nothing.
        /// </summary>
        internal string PathOfPartition { get; init; } = string.Empty;

        // Whether the top folder is a chain of clusters (FAT32) and not a fixed area.
        private protected virtual bool TopFolderIsChain => false;

        // The largest sector the boot sector may name.
        private protected virtual int LargestSector => 4096;

        // One entry of the table. A cluster outside the table counts as the end of a chain, so a damaged chain ends there.
        private protected abstract uint GetEntry(byte[] table, uint cluster);

        private protected abstract void SetEntry(byte[] table, uint cluster, uint value);

        // The label in the boot sector, for a disk without a label in its top folder; empty when it is not used.
        private protected virtual string LabelInBootSector(byte[] bootSector) => string.Empty;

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
        /// Thrown when the boot sector has bytes per sector that are no power of 2 from 512 to 4096 (16384 in FAT16), sectors per
        /// cluster of 0 or over 128, a FAT count other than 1 or 2, or zero sectors per FAT.
        /// </exception>
        public void Initialize(IBlockDevice device)
        {
            _device = device ?? throw new ArgumentNullException(nameof(device));

            byte[] bootSectorData = new byte[Math.Max(512, device.BlockSize)];
            device.ReadBlock(BlockAddress.FromLBA(0), bootSectorData);

            _bootSector = ParseBootSector(bootSectorData);
            ReadFatTable();

            // In FAT32 the fixed area has no entries, so it takes no room.
            _rootDirStart = _bootSector.ReservedSectors + (_bootSector.NumberOfFATs * _bootSector.SectorsPerFAT);
            _rootDirSectors = TopFolderIsChain ? 0 : ((uint)_bootSector.RootEntryCount * DirEntrySize + _bootSector.BytesPerSector - 1) / _bootSector.BytesPerSector;
            _dataStart = _rootDirStart + _rootDirSectors;

            ReadVolumeLabel(bootSectorData);
        }

        /// <summary>
        /// Writes an empty file system: the boot sector, the copies of the table and the top folder.
        /// </summary>
        /// <param name="device">
        /// The disk, opened for writing and as large as the file system.
        /// </param>
        /// <param name="format">
        /// What to write.
        /// </param>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="device"/> is <c>null</c>.
        /// </exception>
        private protected static void WriteEmpty(IBlockDevice device, FatFormat format)
        {
            if (device == null)
            {
                throw new ArgumentNullException(nameof(device));
            }

            int bytesPerSector = format.BytesPerSector;
            bool fat32 = format.EntryBits == 32;
            uint rootDirSectors = (uint)((format.RootEntries * DirEntrySize + bytesPerSector - 1) / bytesPerSector);
            uint sectorsPerFat = format.SectorsPerFat != 0 ? format.SectorsPerFat : SectorsPerFat(format, rootDirSectors, bytesPerSector);

            byte[] boot = new byte[bytesPerSector];
            boot[0] = 0xEB; boot[1] = 0x3C; boot[2] = 0x90; // JMP short and NOP, as the boot sectors of DOS start
            WriteAsciiField(boot, 3, "RETROFS ", 8);
            Put(boot, 11, (uint)bytesPerSector, 2);
            boot[13] = format.SectorsPerCluster;
            Put(boot, 14, format.ReservedSectors, 2);
            boot[16] = format.NumberOfFats;
            Put(boot, 17, format.RootEntries, 2);
            boot[21] = format.MediaDescriptor;

            // A count that does not fit in 16 bits goes in the 32-bit field, and FAT32 always uses that one.
            if (fat32 || format.TotalSectors > 0xFFFF)
            {
                Put(boot, 32, format.TotalSectors, 4);
            }
            else
            {
                Put(boot, 19, format.TotalSectors, 2);
            }

            // mtools refuses a disk without a geometry, and DOS needs it to read a floppy.
            BlockDeviceInfo disk = device.GetBlockDeviceInfo();
            Put(boot, 24, Geometry(format.SectorsPerTrack, disk.SectorsPerTrack, 63), 2);
            Put(boot, 26, Geometry(format.Heads, disk.HeadCount, 255), 2);
            Put(boot, 28, format.HiddenSectors, 4);

            int longer = 36; // the longer boot sector of DOS 4: drive, mark, serial number, label and kind
            if (fat32)
            {
                Put(boot, 36, sectorsPerFat, 4);
                Put(boot, 44, FirstDataCluster, 4); // where the top folder starts
                longer = 64;
            }
            else
            {
                Put(boot, 22, sectorsPerFat, 2);
            }

            boot[longer] = format.MediaDescriptor == 0xF8 ? (byte)0x80 : (byte)0; // the number of the drive for the BIOS
            boot[longer + 2] = 0x29; // the three fields after this are there
            Put(boot, longer + 3, (uint)Random.Shared.NextInt64(1, uint.MaxValue), 4); // tells one disk from the next in the same drive
            WriteAsciiField(boot, longer + 7, string.IsNullOrEmpty(format.VolumeLabel) ? "NO NAME" : format.VolumeLabel.ToUpperInvariant(), 11);
            WriteAsciiField(boot, longer + 18, "FAT" + format.EntryBits.ToString(CultureInfo.InvariantCulture), 8);

            boot[510] = 0x55;
            boot[511] = 0xAA;
            if (format.ForAtari)
            {
                MakeAtariBootSector(boot);
            }

            device.WriteBlock(BlockAddress.FromLBA(0), boot);

            // Entry 0 holds the media byte with every other bit set, entry 1 an end mark. FAT32 also has the chain of its top folder.
            byte[] tableStart = new byte[bytesPerSector];
            tableStart[0] = format.MediaDescriptor;
            int entryBytes = format.EntryBits * (fat32 ? 3 : 2) / 8;
            for (int i = 1; i < entryBytes; i++)
            {
                tableStart[i] = fat32 && i % 4 == 3 ? (byte)0x0F : (byte)0xFF; // the top 4 bits of a FAT32 entry are not used
            }

            byte[] zero = new byte[bytesPerSector];
            for (uint copy = 0; copy < format.NumberOfFats; copy++)
            {
                uint copyStart = format.ReservedSectors + copy * sectorsPerFat;
                device.WriteBlock(BlockAddress.FromLBA(copyStart), tableStart);
                for (uint i = 1; i < sectorsPerFat; i++)
                {
                    device.WriteBlock(BlockAddress.FromLBA(copyStart + i), zero);
                }
            }

            // After the tables comes the fixed top folder, or in FAT32 cluster 2, the first cluster of the top folder.
            uint folderStart = format.ReservedSectors + format.NumberOfFats * sectorsPerFat;
            uint folderSectors = fat32 ? format.SectorsPerCluster : rootDirSectors;
            for (uint i = 0; i < folderSectors; i++)
            {
                device.WriteBlock(BlockAddress.FromLBA(folderStart + i), zero);
            }

            if (!string.IsNullOrEmpty(format.VolumeLabel))
            {
                byte[] first = new byte[bytesPerSector];
                WriteAsciiField(first, 0, format.VolumeLabel.ToUpperInvariant(), 11);
                first[11] = VolumeLabelAttribute;
                device.WriteBlock(BlockAddress.FromLBA(folderStart), first);
            }
        }

        // The fields from 11 to 29 are the same. The rest is different, as EmuTOS (Protobt in bios/floppy.c) and Hatari
        // (createBlankImage.c) write it: a serial number of 3 bytes at offset 8, by which TOS sees that the disk was changed, nothing
        // of the longer boot sector of DOS, and at the end a word that makes the sum of all words 1235h. With 1234h TOS would run it.
        private static void MakeAtariBootSector(byte[] boot)
        {
            boot[0] = 0xE9; // DOS wants a jump here
            boot[1] = 0;
            boot.AsSpan(2, 6).Fill(0x4E);
            Put(boot, 8, (uint)Random.Shared.Next(1, 0x1000000), 3);
            boot.AsSpan(30).Clear();
            int sum = 0;
            for (int i = 0; i < 510; i += 2)
            {
                sum += boot[i] << 8 | boot[i + 1];
            }

            int last = 0x1235 - sum;
            boot[510] = (byte)(last >> 8);
            boot[511] = (byte)last;
        }

        // What the caller says, else what the disk is, else the largest values a PC BIOS can use, as hard disks without a geometry
        // of their own have them.
        private static uint Geometry(ushort given, byte ofDisk, uint normal)
        {
            return given != 0 ? given : ofDisk != 0 ? ofDisk : normal;
        }

        // The table must hold an entry for each cluster, and a larger table leaves less room for clusters: tried until it fits.
        private static uint SectorsPerFat(FatFormat format, uint rootDirSectors, int bytesPerSector)
        {
            uint sectorsPerFat = 1;
            for (int round = 0; round < 10; round++)
            {
                uint dataStart = format.ReservedSectors + format.NumberOfFats * sectorsPerFat + rootDirSectors;
                uint dataSectors = format.TotalSectors > dataStart ? format.TotalSectors - dataStart : 0;
                long clusters = dataSectors / format.SectorsPerCluster;

                // The two entries without a cluster, and a little to spare.
                long bytes = ((clusters + 2) * format.EntryBits + 7) / 8 + (format.EntryBits == 32 ? 16 : 8);
                uint needed = (uint)((bytes + bytesPerSector - 1) / bytesPerSector);
                if (needed == sectorsPerFat)
                {
                    break;
                }

                sectorsPerFat = needed;
            }

            return sectorsPerFat;
        }

        // A number with its low byte first.
        private static void Put(byte[] buffer, int offset, uint value, int bytes)
        {
            for (int i = 0; i < bytes; i++)
            {
                buffer[offset + i] = (byte)(value >> (8 * i));
            }
        }

        private static uint Get(byte[] buffer, int offset, int bytes)
        {
            uint value = 0;
            for (int i = bytes - 1; i >= 0; i--)
            {
                value = (value << 8) | buffer[offset + i];
            }

            return value;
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
            Save();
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
                if (existing.Value.Entry.StartCluster >= FirstDataCluster)
                {
                    FreeChain(existing.Value.Entry.StartCluster);
                }

                uint newStartCluster = data.Length > 0 ? AllocateAndWriteChain(data) : 0;
                WriteEntryFields(existing.Value.Lba, existing.Value.Offset, newStartCluster, (uint)data.Length, ArchiveAttribute, DateTime.Now);
                Save();
                return;
            }

            uint startCluster = data.Length > 0 ? AllocateAndWriteChain(data) : 0;
            EntrySlot slot = FindFreeSlot(parent);
            WriteNewEntry(slot, name, ArchiveAttribute, startCluster, (uint)data.Length);
            Save();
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

            if (raw.Entry.StartCluster >= FirstDataCluster)
            {
                FreeChain(raw.Entry.StartCluster);
            }

            MarkSlotDeleted(raw.Lba, raw.Offset);
            Save();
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

            for (uint cluster = FirstDataCluster; cluster < totalClusters + FirstDataCluster; cluster++)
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

            // Room for its cluster and for its entry, before anything changes.
            EnsureRoomForWrite(path, parent, _bootSector!.SectorsPerCluster * _bootSector.BytesPerSector, null);
            uint newCluster = AllocateSingleZeroedCluster();
            WriteDotEntries(newCluster, parent);

            EntrySlot slot = FindFreeSlot(parent);
            WriteNewEntry(slot, name, DirectoryAttribute, newCluster, 0);
            Save();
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
            Save();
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
                Save();
                return;
            }

            if (raw.Entry.IsDirectory && IsInside(newPath, oldPath))
            {
                throw new IOException($"'{oldPath}' cannot be moved into itself");
            }

            // The new entry comes first: a full folder throws here, and the file is still where it was. It is a copy of the old
            // one, so the dates stay.
            EntrySlot slot = FindFreeSlot(newParent);
            byte[] entry = new byte[_bootSector!.BytesPerSector];
            _device!.ReadBlock(BlockAddress.FromLBA(raw.Lba), entry);
            byte[] sector = new byte[_bootSector.BytesPerSector];
            _device.ReadBlock(BlockAddress.FromLBA(slot.Lba), sector);
            entry.AsSpan(raw.Offset, DirEntrySize).CopyTo(sector.AsSpan(slot.Offset));
            WriteNameBytes(sector, slot.Offset, newName);
            _device.WriteBlock(BlockAddress.FromLBA(slot.Lba), sector);
            EndAfter(slot);
            MarkSlotDeleted(raw.Lba, raw.Offset);

            // A moved directory still names its old parent in its dot-dot entry: repoint it.
            if (raw.Entry.IsDirectory)
            {
                WriteDotDotCluster(raw.Entry.StartCluster, newParent);
            }
            Save();
        }

        // The block device keeps written blocks in memory. Every change ends with this, so that it is in the image when the program
        // stops without closing the disk.
        private void Save() => _device!.Flush();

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

        // Whether a path goes through a folder. Names are the same in capitals and small letters.
        private static bool IsInside(string path, string folder)
        {
            string[] parts = SplitPath(path);
            string[] outer = SplitPath(folder);
            for (int i = 0; i < outer.Length; i++)
            {
                if (i >= parts.Length || !string.Equals(parts[i], outer[i], StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            return parts.Length > outer.Length;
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
                BytesPerSector = (ushort)Get(data, 11, 2),
                SectorsPerCluster = data[13],
                ReservedSectors = Get(data, 14, 2),
                NumberOfFATs = data[16],
                RootEntryCount = (ushort)Get(data, 17, 2),
                TotalSectors = Get(data, 19, 2),
                SectorsPerFAT = TopFolderIsChain ? Get(data, 36, 4) : Get(data, 22, 2),
                RootCluster = TopFolderIsChain ? Get(data, 44, 4) : 0
            };

            if (boot.TotalSectors == 0 || TopFolderIsChain)
            {
                boot.TotalSectors = Get(data, 32, 4);
            }

            bool powerOfTwo = (boot.BytesPerSector & (boot.BytesPerSector - 1)) == 0;
            if (boot.BytesPerSector < 512 || boot.BytesPerSector > LargestSector || !powerOfTwo)
            {
                throw new InvalidDataException($"Invalid bytes per sector: {boot.BytesPerSector}");
            }

            if (boot.SectorsPerCluster == 0 || boot.SectorsPerCluster > 128)
            {
                throw new InvalidDataException($"Invalid sectors per cluster: {boot.SectorsPerCluster}");
            }

            if (boot.NumberOfFATs == 0 || boot.NumberOfFATs > 2)
            {
                throw new InvalidDataException($"Invalid number of FATs: {boot.NumberOfFATs} (expected 1 or 2)");
            }

            if (boot.SectorsPerFAT == 0)
            {
                throw new InvalidDataException("Invalid sectors per FAT: 0");
            }

            if (TopFolderIsChain && boot.RootCluster < FirstDataCluster)
            {
                throw new InvalidDataException($"Invalid root cluster: {boot.RootCluster}");
            }

            return boot;
        }

        /// <summary>
        /// Gets a value indicating whether the second copy of the table is the one to read, when there are two. DOS reads the first and
        /// TOS the second (EmuTOS, bios/blkdev.c: fatrec). They differ only on disks made so on purpose.
        /// </summary>
        internal bool ReadsSecondTable { get; init; }

        private void ReadFatTable()
        {
            uint fatSizeBytes = _bootSector!.SectorsPerFAT * _bootSector.BytesPerSector;
            _fatTable = new byte[fatSizeBytes];

            uint fatStart = _bootSector.ReservedSectors + (ReadsSecondTable && _bootSector.NumberOfFATs > 1 ? _bootSector.SectorsPerFAT : 0u);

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

        private uint ReadFatEntry(uint cluster) => GetEntry(_fatTable!, cluster);

        private void WriteFatEntry(uint cluster, uint value)
        {
            SetEntry(_fatTable!, cluster, value);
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
                if (parent.IsRoot && !TopFolderIsChain)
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
            while (cluster >= FirstDataCluster && cluster < _firstReserved && count <= total)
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
            for (uint cluster = FirstDataCluster; cluster < totalClusters + FirstDataCluster; cluster++)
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
            while (cluster >= FirstDataCluster && cluster < _firstReserved)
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
                WriteFatEntry(cluster, _endOfChain);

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
            WriteFatEntry(cluster, _endOfChain);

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

            while (cluster >= FirstDataCluster && cluster < _firstReserved && bytesRemaining > 0)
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
            return _dataStart + ((cluster - FirstDataCluster) * _bootSector!.SectorsPerCluster);
        }

        // ===================================================================
        // DIRECTORY SCANNING (a fixed area or a chain of clusters)
        // ===================================================================

        // The first cluster of a folder that is a chain.
        private uint StartOf(DirCursor dir) => dir.IsRoot ? _bootSector!.RootCluster : dir.StartCluster;

        private uint[] GetDirLbas(DirCursor dir)
        {
            if (dir.IsRoot && !TopFolderIsChain)
            {
                uint[] lbas = new uint[_rootDirSectors];
                for (int i = 0; i < lbas.Length; i++)
                {
                    lbas[i] = _rootDirStart + (uint)i;
                }

                return lbas;
            }

            List<uint> result = new List<uint>();
            uint cluster = StartOf(dir);
            uint clusters = GetTotalDataClusters();
            if (cluster < FirstDataCluster || cluster >= clusters + FirstDataCluster)
            {
                throw new InvalidDataException($"The folder is damaged: it starts at cluster {cluster}, which is not on the disk");
            }

            uint count = 0;
            while (cluster >= FirstDataCluster && cluster < _firstReserved)
            {
                // Without this a chain that comes back to itself takes all memory.
                if (++count > clusters)
                {
                    throw new InvalidDataException("The folder is damaged: its chain of clusters is a loop");
                }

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

        private EntrySlot FindFreeSlot(DirCursor dir)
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
                        return new EntrySlot { Lba = lbas[s], Offset = i, EndsFolder = sectorData[i] == EndOfDirectoryMarker, NextLba = s + 1 < lbas.Length ? lbas[s + 1] : 0 };
                    }
                }
            }

            if (dir.IsRoot && !TopFolderIsChain)
            {
                throw new IOException("Root directory is full and cannot grow (FAT12/16 fixed-size root)");
            }

            uint lastCluster = FindLastCluster(StartOf(dir));
            uint newCluster = FindFreeCluster();
            WriteFatEntry(lastCluster, newCluster);
            WriteFatEntry(newCluster, _endOfChain);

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
            while (next >= FirstDataCluster && next < _firstReserved)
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
            PutStartCluster(sector, DirEntrySize, parentCluster);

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
            uint startCluster = Get(data, offset + 26, 2);
            if (TopFolderIsChain)
            {
                startCluster |= Get(data, offset + 20, 2) << 16;
            }

            return new FatDirectoryEntry
            {
                FileName = fileName,
                Attributes = attributes,
                StartCluster = startCluster,
                FileSize = Get(data, offset + 28, 4),
                Modified = GetModified(data, offset),
                IsDirectory = (attributes & DirectoryAttribute) != 0
            };
        }

        private void WriteNewEntry(EntrySlot slot, string name, byte attributes, uint startCluster, uint fileSize)
        {
            byte[] sector = new byte[_bootSector!.BytesPerSector];
            _device!.ReadBlock(BlockAddress.FromLBA(slot.Lba), sector);
            WriteRawEntryBytes(sector, slot.Offset, name, attributes, startCluster, fileSize);
            _device.WriteBlock(BlockAddress.FromLBA(slot.Lba), sector);
            EndAfter(slot);
        }

        // An entry that was never used ends the folder, whatever comes after it. When it is taken, the next one must end it.
        private void EndAfter(EntrySlot slot)
        {
            if (!slot.EndsFolder)
            {
                return;
            }

            uint lba = slot.Lba;
            int offset = slot.Offset + DirEntrySize;
            if (offset == _bootSector!.BytesPerSector)
            {
                if (slot.NextLba == 0)
                {
                    return; // the last entry there is room for
                }

                lba = slot.NextLba;
                offset = 0;
            }

            byte[] sector = new byte[_bootSector.BytesPerSector];
            _device!.ReadBlock(BlockAddress.FromLBA(lba), sector);
            if (sector[offset] != EndOfDirectoryMarker)
            {
                sector[offset] = EndOfDirectoryMarker;
                _device.WriteBlock(BlockAddress.FromLBA(lba), sector);
            }
        }

        private void WriteEntryFields(uint lba, int offset, uint startCluster, uint fileSize, byte attributes, DateTime modified)
        {
            byte[] sector = new byte[_bootSector!.BytesPerSector];
            _device!.ReadBlock(BlockAddress.FromLBA(lba), sector);

            sector[offset + 11] = attributes;
            PutStartCluster(sector, offset, startCluster);
            Put(sector, offset + 28, fileSize, 4);
            PutModified(sector, offset, modified);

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

        // FAT32 keeps the high half of the cluster at offset 20. FAT12 and FAT16 have no such half, and other systems keep
        // other things there.
        private void PutStartCluster(byte[] sector, int offset, uint startCluster)
        {
            Put(sector, offset + 26, startCluster, 2);
            if (TopFolderIsChain)
            {
                Put(sector, offset + 20, startCluster >> 16, 2);
            }
        }

        private void WriteRawEntryBytes(byte[] sector, int offset, string name, byte attributes, uint startCluster, uint fileSize)
        {
            // Nothing of a deleted file that was here may stay: its dates, or parts of a long name.
            sector.AsSpan(offset, DirEntrySize).Clear();
            WriteNameBytes(sector, offset, name);
            sector[offset + 11] = attributes;
            PutStartCluster(sector, offset, startCluster);
            Put(sector, offset + 28, fileSize, 4);
            PutModified(sector, offset, DateTime.Now);
        }

        // Time at offset 22: hours, minutes, and seconds in steps of two. Date at offset 24: years from 1980, month, day.
        private static void PutModified(byte[] sector, int offset, DateTime time)
        {
            int year = Math.Clamp(time.Year - 1980, 0, 127);
            Put(sector, offset + 22, (uint)(time.Hour << 11 | time.Minute << 5 | time.Second / 2), 2);
            Put(sector, offset + 24, (uint)(year << 9 | time.Month << 5 | time.Day), 2);
        }

        // Null when there is no date (0) or one that cannot be.
        private static DateTime? GetModified(byte[] data, int offset)
        {
            int time = (int)Get(data, offset + 22, 2);
            int date = (int)Get(data, offset + 24, 2);
            int year = 1980 + (date >> 9);
            int month = date >> 5 & 15;
            int day = date & 31;
            int hour = time >> 11;
            int minute = time >> 5 & 63;
            int second = (time & 31) * 2;
            if (month < 1 || month > 12 || day < 1 || day > DateTime.DaysInMonth(year, month) || hour > 23 || minute > 59 || second > 59)
            {
                return null;
            }

            return new DateTime(year, month, day, hour, minute, second);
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
                ModifiedTime = entry.Modified,
                FileType = entry.IsDirectory ? "DIR" : "FILE",
                Attributes = entry.Attributes.ToString("X2"),
                UrnIdentifier = UrnIdentifier.Encode(entry.FileName)
            };
        }

        private void ReadVolumeLabel(byte[] bootSectorData)
        {
            uint[] lbas = GetDirLbas(DirCursor.Root);
            byte[] sector = new byte[_bootSector!.BytesPerSector];
            bool end = false;
            for (int s = 0; s < lbas.Length && !end; s++)
            {
                _device!.ReadBlock(BlockAddress.FromLBA(lbas[s]), sector);
                for (int i = 0; i < sector.Length && !end; i += DirEntrySize)
                {
                    end = sector[i] == EndOfDirectoryMarker;
                    byte attributes = sector[i + 11];
                    bool longName = (attributes & LfnAttributeMask) == LfnAttributeMask; // has the bit of a label set too
                    if (end || sector[i] == DeletedEntryMarker || longName || (attributes & VolumeLabelAttribute) == 0)
                    {
                        continue;
                    }

                    _volumeLabel = Encoding.ASCII.GetString(sector, i, 11).Trim();
                    if (_volumeLabel.Length > 0)
                    {
                        return;
                    }
                }
            }

            _volumeLabel = LabelInBootSector(bootSectorData);
            if (_volumeLabel.Length == 0)
            {
                _volumeLabel = "NO NAME";
            }
        }

        private void EnsureInitialized()
        {
            if (_device == null || _bootSector == null)
            {
                throw new InvalidOperationException(FileSystemType + " filesystem not initialized");
            }
        }

        // ===================================================================
        // INTERNAL STRUCTURES
        // ===================================================================

        private sealed class FatDirectoryEntry
        {
            public string FileName { get; set; } = string.Empty;
            public byte Attributes { get; set; }
            public uint StartCluster { get; set; }
            public uint FileSize { get; set; }
            public DateTime? Modified { get; set; }
            public bool IsDirectory { get; set; }
        }

        private sealed class FatBootSector
        {
            public ushort BytesPerSector { get; init; }
            public byte SectorsPerCluster { get; init; }
            public uint ReservedSectors { get; init; }
            public byte NumberOfFATs { get; init; }
            public ushort RootEntryCount { get; init; }
            public uint TotalSectors { get; set; }
            public uint SectorsPerFAT { get; init; }
            public uint RootCluster { get; init; }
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
            public bool EndsFolder { get; init; } // no entry was ever here
            public uint NextLba { get; init; } // the sector of the folder after this one, or 0
        }

        // The path of an entry in a folder: the folder's path (any slashes at its ends dropped), a
        // slash, and the name. The root gives "/NAME".
        private string ChildPath(string folder, string name)
        {
            string trimmed = (folder ?? string.Empty).Replace((char)0x5C, '/').Trim('/');
            return PathOfPartition + (trimmed.Length == 0 ? "/" + name : "/" + trimmed + "/" + name);
        }

        private DirectoryEntry[] WithPaths(string folder, DirectoryEntry[] entries)
        {
            for (int i = 0; i < entries.Length; i++)
            {
                entries[i].Metadata.Path = ChildPath(folder, entries[i].Name);
            }

            return entries;
        }
    }
}
