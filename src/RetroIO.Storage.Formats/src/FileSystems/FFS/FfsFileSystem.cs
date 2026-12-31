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
using RetroIO.Storage.Formats.BSD.Partitions;
using RetroIO.Storage.Formats.BSD.Structures;
using RetroIO.Storage.Formats.FFS.Core;
using RetroIO.Storage.Formats.FFS.Structures;
using RetroIO.Storage.Formats.Sun.Partitions;
using RetroIO.Storage.Formats.Sun.Structures;

namespace RetroIO.Storage.Formats.FFS.FileSystems
{
    /// <summary>
    /// Berkeley Fast File System (FFS/UFS) implementation.
    /// Supports SunOS 3.4 / 4.2BSD with fragment allocation and cylinder groups.
    /// Does not implement IBlockFileSystem to avoid circular dependencies.
    /// FfsDriver in RetroIO.Storage.Formats wraps this class.
    /// </summary>
    public class FfsFileSystem
    {
        private IBlockDevice? _device;
        private FfsSuperblock? _superblock;

        private FfsBlockMapper? _mapper;
        private FfsInodeReader? _inodeReader;
        private FfsDirectoryReader? _dirReader;

        private BsdDiskLabel? _diskLabel;
        private BsdPartition? _currentPartition;

        private SunDiskLabel? _sunDiskLabel;
        private SunPartition? _currentSunPartition;

        // =================================================================
        // CONFIGURATION
        // =================================================================

        /// <summary>
        /// Partition letter to mount ('a' through 'h'). Default is 'a' (root).
        /// </summary>
        public char PartitionLetter { get; set; } = 'a';

        /// <summary>
        /// If true, attempts to read BSD disk label at sector 1.
        /// If false, assumes filesystem starts at block 0 (no partitions).
        /// </summary>
        public bool UseDiskLabel { get; set; } = true;

        /// <summary>
        /// Optional: Source image path for detecting known disk images with corrupt labels.
        /// </summary>
        public string? ImagePath { get; set; }

        /// <summary>
        /// Explicit byte offset at which the filesystem begins within the image.
        /// -1 (default) means "discover it": use the partition table if there is one,
        /// otherwise fall back to scanning for the superblock.
        ///
        /// Set this when the base is already known and guessing is undesirable — e.g. an
        /// NDIX di70 pack, whose filesystem starts one cylinder in at 90 * 1024 = 92160.
        /// See <see cref="FfsSuperblockLocator"/> for why that gap exists.
        /// </summary>
        public long FilesystemOffsetBytes { get; set; } = -1;

        /// <summary>
        /// Byte offset at which the mounted filesystem actually begins.
        /// 0 for a normal image, non-zero when the filesystem sits behind a gap or partition.
        /// Valid only after <see cref="Initialize"/> succeeds.
        /// </summary>
        public long ResolvedFilesystemOffsetBytes { get; private set; }

        // =================================================================
        // PUBLIC PROPERTIES
        // =================================================================

        /// <summary>
        /// Gets the text FFS.
        /// </summary>
        public string FileSystemType => "FFS";

        /// <summary>
        /// Gets the mount point name stored in the superblock, or an empty string before initialization.
        /// </summary>
        public string VolumeLabel => _superblock?.fs_fsmnt ?? string.Empty;

        /// <summary>
        /// The mounted superblock, or null when not initialized.
        /// Exposed so callers can report on-disk geometry without re-reading the image.
        /// </summary>
        public FfsSuperblock? Superblock => _superblock;

        /// <summary>
        /// Finds the start of the file system (an explicit offset, a BSD or Sun disk label, or a scan), then reads and checks the superblock and creates the block mapper, inode reader and directory reader.
        /// </summary>
        /// <param name="device">
        /// The block device that holds the file system.
        /// </param>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="device"/> is null.
        /// </exception>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the superblock is not valid.
        /// </exception>
        public void Initialize(IBlockDevice device)
        {
            _device = device ?? throw new ArgumentNullException(nameof(device));

            // Device to use for filesystem operations (may be wrapped in PartitionBlockDevice)
            IBlockDevice fsDevice = device;

            ResolvedFilesystemOffsetBytes = 0;

            // An explicit offset wins over every form of discovery: the caller already knows
            // where the filesystem starts, so neither the disk label nor the scan may override it.
            if (FilesystemOffsetBytes >= 0)
            {
                fsDevice = ApplyExplicitOffset(device, FilesystemOffsetBytes);
            }
            // Try to read BSD or Sun disk label (if enabled)
            else if (UseDiskLabel)
            {
                // ReadDiskLabel and ReadSunDiskLabel return null when a label cannot be read or parsed;
                // that is treated as "no label" and falls through to raw filesystem mode below. The block
                // is deliberately NOT wrapped in a catch-all: the checks inside throw when a label names a
                // partition this class cannot use, and that has to reach the caller.
                // Try BSD disk label first (sector 1)
                _diskLabel = ReadDiskLabel();

                if (_diskLabel != null && _diskLabel.IsValid())
                {
                    // Found BSD disk label
                    int partitionIndex = BsdPartition.GetPartitionIndex(PartitionLetter);
                    _currentPartition = _diskLabel.Partitions[partitionIndex];

                    if (_currentPartition.Value.IsUnused)
                    {
                        throw new InvalidOperationException($"Partition '{PartitionLetter}' is not in use");
                    }

                    if (!_currentPartition.Value.IsFfsFilesystem)
                    {
                        throw new InvalidOperationException(
                            $"Partition '{PartitionLetter}' is not an FFS filesystem (type={_currentPartition.Value.FileSystemTypeName})");
                    }

                    // Wrap device in partition accessor
                    fsDevice = new PartitionBlockDevice(
                        device,
                        _currentPartition.Value.Offset,
                        _currentPartition.Value.Size,
                        PartitionLetter.ToString());

                    ResolvedFilesystemOffsetBytes = (long)_currentPartition.Value.Offset * device.BlockSize;
                }
                else
                {
                    // Try Sun disk label (sector 0)
                    _sunDiskLabel = ReadSunDiskLabel();

                    if (_sunDiskLabel != null && _sunDiskLabel.IsValid())
                    {
                        // Found Sun disk label
                        int partitionIndex = PartitionLetter - 'a';
                        if (partitionIndex < 0 || partitionIndex >= SunDiskLabel.MAX_PARTITIONS)
                        {
                            throw new InvalidOperationException($"Invalid Sun partition letter '{PartitionLetter}'");
                        }

                        _currentSunPartition = _sunDiskLabel.Partitions[partitionIndex];

                        if (_currentSunPartition.Value.IsUnused)
                        {
                            throw new InvalidOperationException($"Sun partition '{PartitionLetter}' is not in use");
                        }

                        // Calculate partition start sector (Sun uses cylinders)
                        var partMgr = new SunPartitionManager(device);
                        uint startSector = partMgr.GetPartitionStartSector(_currentSunPartition.Value, _sunDiskLabel);

                        System.Diagnostics.Debug.WriteLine($"[FfsFileSystem] Sun partition '{PartitionLetter}': start={startSector}, size={_currentSunPartition.Value.NumSectors}");

                        // Wrap device in partition accessor
                        fsDevice = new PartitionBlockDevice(
                            device,
                            startSector,
                            _currentSunPartition.Value.NumSectors,
                            PartitionLetter.ToString());

                        ResolvedFilesystemOffsetBytes = (long)startSector * device.BlockSize;
                    }
                    // If no valid label, fall through to raw filesystem mode
                }
            }

            // Read superblock at offset 8192 (16 sectors) from partition/disk start
            _superblock = ReadSuperblock(fsDevice);

            // No superblock where we expected one. If we are in raw mode — no partition table
            // told us where to look — the filesystem may simply start further into the image.
            // Scan for it. This is what makes a flat NDIX-style image mountable: its filesystem
            // begins one disk cylinder in (90 sectors on a di70) with nothing on disk to say so.
            // See FfsSuperblockLocator for the full explanation.
            if (!_superblock.Validate() && ResolvedFilesystemOffsetBytes == 0 && FilesystemOffsetBytes < 0)
            {
                if (FfsSuperblockLocator.TryLocate(device, out long scannedBase, out FfsSuperblock? scannedSb)
                    && scannedBase > 0
                    && scannedSb != null)
                {
                    fsDevice = ApplyExplicitOffset(device, scannedBase);
                    _superblock = scannedSb;

                    System.Diagnostics.Debug.WriteLine(
                        $"[FfsFileSystem] Located filesystem at byte offset {scannedBase} by superblock scan");
                }
            }

            if (!_superblock.Validate())
            {
                var sb = _superblock;
                string validationDetails = $"Magic=0x{sb.fs_magic:X6}, BlockSize={sb.fs_bsize}, " +
                    $"FragSize={sb.fs_fsize}, Frag={sb.fs_frag}, NCG={sb.fs_ncg}, IPG={sb.fs_ipg}";

                throw new InvalidOperationException($"Invalid FFS superblock. {validationDetails}");
            }

            // Initialize readers with partition-aware device
            _mapper = new FfsBlockMapper(fsDevice, _superblock);
            _inodeReader = new FfsInodeReader(_mapper, _superblock);
            _dirReader = new FfsDirectoryReader(_mapper, _superblock.UsesBsd44DirectoryFormat);
        }

        /// <summary>
        /// Checks whether the device holds a valid FFS superblock at byte offset 8192.
        /// </summary>
        /// <param name="device">
        /// The block device to check.
        /// </param>
        /// <returns>
        /// True when a valid superblock is found, false otherwise.
        /// </returns>
        public bool CanHandle(IBlockDevice device)
        {
            try
            {
                // Try to read superblock at offset 8192
                byte[] buffer = new byte[FfsConstants.SBSIZE];

                // Read 16 sectors starting at sector 16 (offset 8192)
                int sectorsToRead = FfsConstants.SBSIZE / device.BlockSize;
                for (int i = 0; i < sectorsToRead; i++)
                {
                    int bufferOffset = i * device.BlockSize;
                    Span<byte> sectorBuffer = buffer.AsSpan(bufferOffset, device.BlockSize);
                    device.ReadBlock(BlockAddress.FromLBA((uint)(FfsConstants.SBLOCK_SECTOR + i)), sectorBuffer);
                }

                var sb = FfsSuperblock.Parse(buffer);

                // Basic sanity checks
                return sb.Validate();
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Lists the entries of a directory.
        /// </summary>
        /// <param name="path">
        /// The directory path. An empty path or a slash is the root.
        /// </param>
        /// <returns>
        /// One entry for each file or subdirectory.
        /// </returns>
        /// <exception cref="System.IO.DirectoryNotFoundException">
        /// Thrown when the path does not exist.
        /// </exception>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the path is not a directory.
        /// </exception>
        public DirectoryEntry[] ListDirectory(string path)
        {
            EnsureInitialized();

            // Resolve path to inode
            uint inodeNum = ResolvePath(path);

            if (inodeNum == 0)
            {
                throw new System.IO.DirectoryNotFoundException($"Directory not found: {path}");
            }

            FfsInode dirInode = _inodeReader!.ReadInode(inodeNum);

            if (!dirInode.IsDirectory)
            {
                throw new InvalidOperationException($"Path is not a directory: {path}");
            }

            // Read directory entries
            var ffsEntries = _dirReader!.ListEntries(dirInode, includeDots: false);

            // Convert to RetroFS DirectoryEntry format
            var entries = new List<DirectoryEntry>();

            for (int i = 0; i < ffsEntries.Length; i++)
            {
                var ffsEntry = ffsEntries[i];
                var entryInode = _inodeReader!.ReadInode(ffsEntry.d_ino);

                // Construct full path for navigation
                string fullPath = string.IsNullOrEmpty(path) || path == "/"
                    ? $"/{ffsEntry.d_name}"
                    : $"{path.TrimEnd('/')}/{ffsEntry.d_name}";

                var metadata = new FileMetadata
                {
                    Name = ffsEntry.d_name,
                    Path = fullPath,
                    IsDirectory = entryInode.IsDirectory,
                    Size = (long)entryInode.di_size,
                    CreatedTime = entryInode.ChangeTime,
                    ModifiedTime = entryInode.ModificationTime,
                    AccessedTime = entryInode.AccessTime
                };

                // Add device file properties
                if (entryInode.IsCharDevice)
                {
                    metadata.SetProperty("IsCharDevice", true);
                    metadata.SetProperty("IsDevice", true);
                }
                if (entryInode.IsBlockDevice)
                {
                    metadata.SetProperty("IsBlockDevice", true);
                    metadata.SetProperty("IsDevice", true);
                }
                if (entryInode.IsSymLink)
                {
                    metadata.SetProperty("IsSymLink", true);
                }
                if (entryInode.IsSocket)
                {
                    metadata.SetProperty("IsSocket", true);
                }

                // The same properties GetMetadata gives, so a file list can show the mode without asking again.
                FillUnixProperties(metadata, entryInode);

                var retroEntry = new DirectoryEntry
                {
                    Name = ffsEntry.d_name,
                    Metadata = metadata
                };

                entries.Add(retroEntry);
            }

            return entries.ToArray();
        }

        /// <summary>
        /// Reads the whole contents of a file.
        /// </summary>
        /// <param name="path">
        /// The file path.
        /// </param>
        /// <returns>
        /// The file contents.
        /// </returns>
        /// <exception cref="System.IO.FileNotFoundException">
        /// Thrown when the path does not exist.
        /// </exception>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the path is a directory.
        /// </exception>
        public byte[] ReadFile(string path)
        {
            EnsureInitialized();

            // Resolve path to inode
            uint inodeNum = ResolvePath(path);

            if (inodeNum == 0)
            {
                throw new System.IO.FileNotFoundException($"File not found: {path}");
            }

            FfsInode fileInode = _inodeReader!.ReadInode(inodeNum);

            if (fileInode.IsDirectory)
            {
                throw new InvalidOperationException($"Path is a directory, not a file: {path}");
            }

            // Read file contents
            return _mapper!.ReadFile(fileInode);
        }

        /// <summary>
        /// Returns the name, kind, size and change, modification and access times of a file or directory.
        /// </summary>
        /// <param name="path">
        /// The file or directory path.
        /// </param>
        /// <returns>
        /// The metadata, or null when the path does not exist.
        /// </returns>
        public FileMetadata? GetMetadata(string path)
        {
            EnsureInitialized();

            // Resolve path to inode
            uint inodeNum = ResolvePath(path);

            if (inodeNum == 0)
            {
                return null;
            }

            FfsInode inode = _inodeReader!.ReadInode(inodeNum);

            FileMetadata metadata = new FileMetadata
            {
                Name = System.IO.Path.GetFileName(path),
                IsDirectory = inode.IsDirectory,
                Size = (long)inode.di_size,
                CreatedTime = inode.ChangeTime,
                ModifiedTime = inode.ModificationTime,
                AccessedTime = inode.AccessTime
            };

            // The type, permission bits (with set-user-id, set-group-id and sticky), links, owner, group, and
            // for a device its number, for a symbolic link its target.
            FillUnixProperties(metadata, inode);
            return metadata;
        }

        /// <summary>
        /// Puts the UNIX properties of an inode on its metadata (<see cref="UnixFileProperties.Fill"/>).
        /// </summary>
        /// <param name="metadata">
        /// The metadata to fill.
        /// </param>
        /// <param name="inode">
        /// The file's inode.
        /// </param>
        private void FillUnixProperties(FileMetadata metadata, FfsInode inode)
        {
            // A device's number is the first direct block address: 4.2BSD sys/h/inode.h,
            // #define di_rdev di_ic.ic_db[0].
            int mode = inode.di_mode;
            string? target = null;
            if (((mode >> 12) & 0xF) == UnixFileProperties.TypeSymbolicLink)
            {
                target = ReadLinkTarget(inode);
            }

            UnixFileProperties.Fill(metadata, mode, inode.di_nlink, inode.di_uid, inode.di_gid, (int)(inode.di_db[0] & 0xFFFF), target);
        }

        /// <summary>
        /// Reads a symbolic link's target: the link's data, the path as its bytes (4.2BSD and 2.11BSD keep it in
        /// the link's data blocks, readlink returns those bytes).
        /// </summary>
        /// <param name="inode">
        /// The link's inode.
        /// </param>
        /// <returns>
        /// The target, or null when the link is empty or longer than a path can be (1024 bytes, MAXPATHLEN).
        /// </returns>
        private string? ReadLinkTarget(FfsInode inode)
        {
            ulong size = inode.di_size;
            if (size == 0 || size > 1024)
            {
                return null;
            }

            byte[] data = _mapper!.ReadFileData(inode, 0, (ulong)size);
            return System.Text.Encoding.Latin1.GetString(data);
        }

        /// <summary>
        /// Returns the total number of free blocks stored in the superblock.
        /// </summary>
        /// <returns>
        /// The free block count.
        /// </returns>
        public int GetBlocksFree()
        {
            EnsureInitialized();
            return (int)_superblock!.fs_cstotal_cs_nbfree;
        }

        // =================================================================
        // WRITE OPERATIONS (NOT IMPLEMENTED IN READ-ONLY PHASE)
        // =================================================================

        /// <summary>
        /// Always throws IOException: the FFS file system has no write support, so the volume is read-only.
        /// </summary>
        /// <param name="path">
        /// Not used.
        /// </param>
        /// <param name="data">
        /// Not used.
        /// </param>
        /// <exception cref="IOException">
        /// Always thrown.
        /// </exception>
        public void WriteFile(string path, byte[] data)
        {
            throw new IOException("The FFS file system has no write support, so the volume is read-only");
        }

        /// <summary>
        /// Always throws IOException: the FFS file system has no write support, so the volume is read-only.
        /// </summary>
        /// <param name="path">
        /// Not used.
        /// </param>
        /// <exception cref="IOException">
        /// Always thrown.
        /// </exception>
        public void DeleteFile(string path)
        {
            throw new IOException("The FFS file system has no write support, so the volume is read-only");
        }

        /// <summary>
        /// Always throws IOException: the FFS file system has no write support, so the volume is read-only.
        /// </summary>
        /// <param name="path">
        /// Not used.
        /// </param>
        /// <exception cref="IOException">
        /// Always thrown.
        /// </exception>
        public void CreateDirectory(string path)
        {
            throw new IOException("The FFS file system has no write support, so the volume is read-only");
        }

        /// <summary>
        /// Always throws IOException: the FFS file system has no write support, so the volume is read-only.
        /// </summary>
        /// <param name="path">
        /// Not used.
        /// </param>
        /// <exception cref="IOException">
        /// Always thrown.
        /// </exception>
        public void DeleteDirectory(string path)
        {
            throw new IOException("The FFS file system has no write support, so the volume is read-only");
        }

        /// <summary>
        /// Always throws IOException: the FFS file system has no write support, so the volume is read-only.
        /// </summary>
        /// <param name="oldPath">
        /// Not used.
        /// </param>
        /// <param name="newPath">
        /// Not used.
        /// </param>
        /// <exception cref="IOException">
        /// Always thrown.
        /// </exception>
        public void Rename(string oldPath, string newPath)
        {
            throw new IOException("The FFS file system has no write support, so the volume is read-only");
        }

        // =================================================================
        // HELPER METHODS
        // =================================================================

        private void EnsureInitialized()
        {
            if (_device == null || _mapper == null || _inodeReader == null || _dirReader == null)
            {
                throw new InvalidOperationException("Filesystem not initialized. Call Initialize() first.");
            }
        }

        /// <summary>
        /// Windows the device so that block 0 of the result is the first block of the
        /// filesystem, given a base expressed in bytes.
        /// </summary>
        /// <param name="device">
        /// Underlying whole-image device.
        /// </param>
        /// <param name="offsetBytes">
        /// Filesystem base in bytes. Must be a whole number of device blocks.
        /// </param>
        /// <returns>
        /// The windowed device, or the original device when the offset is zero.
        /// </returns>
        private IBlockDevice ApplyExplicitOffset(IBlockDevice device, long offsetBytes)
        {
            if (offsetBytes == 0)
            {
                ResolvedFilesystemOffsetBytes = 0;
                return device;
            }

            int blockSize = device.BlockSize;

            if (offsetBytes < 0 || (offsetBytes % blockSize) != 0)
            {
                throw new InvalidOperationException(
                    $"Filesystem offset {offsetBytes} is not a multiple of the device block size {blockSize}");
            }

            uint startBlock = (uint)(offsetBytes / blockSize);

            if (startBlock >= device.TotalBlocks)
            {
                throw new InvalidOperationException(
                    $"Filesystem offset {offsetBytes} lies beyond the end of the image");
            }

            uint remainingBlocks = device.TotalBlocks - startBlock;

            ResolvedFilesystemOffsetBytes = offsetBytes;

            return new PartitionBlockDevice(device, startBlock, remainingBlocks, "raw");
        }

        /// <summary>
        /// Reads superblock from offset 8192 (16 sectors from start).
        /// </summary>
        private FfsSuperblock ReadSuperblock(IBlockDevice device)
        {
            if (device == null)
                throw new ArgumentNullException(nameof(device));

            // Read superblock at offset 8192 (SBLOCK_OFFSET)
            byte[] buffer = new byte[FfsConstants.SBSIZE];

            // Read 16 sectors starting at sector 16 (from partition/disk start)
            int sectorsToRead = FfsConstants.SBSIZE / device.BlockSize;
            for (int i = 0; i < sectorsToRead; i++)
            {
                int bufferOffset = i * device.BlockSize;
                Span<byte> sectorBuffer = buffer.AsSpan(bufferOffset, device.BlockSize);
                device.ReadBlock(BlockAddress.FromLBA((uint)(FfsConstants.SBLOCK_SECTOR + i)), sectorBuffer);
            }

            return FfsSuperblock.Parse(buffer);
        }

        private BsdDiskLabel? ReadDiskLabel()
        {
            if (_device == null)
                return null;

            try
            {
                int physicalSectorSize = _device.BlockSize;

                if (physicalSectorSize == 512)
                {
                    // Read sector 1 directly
                    byte[] buffer = new byte[512];
                    _device.ReadBlock(BlockAddress.FromLBA(1), buffer);
                    return BsdDiskLabel.Parse(buffer);
                }
                else if (physicalSectorSize == 1024)
                {
                    // Sector 1 doesn't exist - label is in second half of block 0
                    byte[] block = new byte[1024];
                    _device.ReadBlock(BlockAddress.FromLBA(0), block);

                    // Copy second half to new buffer
                    byte[] labelBuffer = new byte[512];
                    Array.Copy(block, 512, labelBuffer, 0, 512);
                    return BsdDiskLabel.Parse(labelBuffer);
                }
                else
                {
                    // Unsupported sector size for BSD disk labels
                    return null;
                }
            }
            catch
            {
                return null;
            }
        }

        private SunDiskLabel? ReadSunDiskLabel()
        {
            if (_device == null)
                return null;

            try
            {
                // Sun disk label is at sector 0 (unlike BSD which is at sector 1)
                byte[] buffer = new byte[512];
                _device.ReadBlock(BlockAddress.FromLBA(0), buffer);

                var sunLabel = SunDiskLabel.Parse(buffer);

                if (sunLabel != null && sunLabel.IsValid())
                {
                    System.Diagnostics.Debug.WriteLine($"[FfsFileSystem] Found valid Sun disk label: magic=0x{sunLabel.Magic:X4}");
                    return sunLabel;
                }

                return null;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Resolves a path to an inode number.
        /// </summary>
        private uint ResolvePath(string path)
        {
            if (_inodeReader == null || _dirReader == null)
                throw new InvalidOperationException("Readers not initialized");

            // Handle root
            if (string.IsNullOrEmpty(path) || path == "/")
            {
                return FfsConstants.ROOTINO;
            }

            // Clean path
            path = path.TrimStart('/').TrimEnd('/');

            if (string.IsNullOrEmpty(path))
            {
                return FfsConstants.ROOTINO;
            }

            // Start from root directory
            uint currentInodeNum = FfsConstants.ROOTINO;
            FfsInode currentInode = _inodeReader.ReadRootInode();

            // Split path into components
            string[] components = path.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);

            for (int i = 0; i < components.Length; i++)
            {
                if (!currentInode.IsDirectory)
                {
                    return 0; // Not a directory
                }

                var entry = _dirReader.FindEntry(currentInode, components[i]);

                if (entry == null)
                {
                    return 0; // Component not found
                }

                currentInodeNum = entry.d_ino;
                currentInode = _inodeReader.ReadInode(currentInodeNum);
            }

            return currentInodeNum;
        }
    }
}
