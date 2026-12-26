//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.IO;

namespace RetroIO.Storage.Core
{
    /// <summary>
    /// Unified interface for retro filesystem drivers.
    /// Combines high-level file operations with low-level block access.
    /// </summary>
    /// <remarks>
    /// Each driver implements support for a specific filesystem format (D64, NDFS, HFS, etc.).
    /// Drivers are stateless and operate on a mounted Stream.
    /// <para>
    /// For filesystems with extended attribute support (like NDFS), implement the optional
    /// <see cref="IExtendedAttributeSupport"/> interface. Standard filesystems (D64, T64, FAT) do not need
    /// to implement this interface.
    /// </para>
    /// <para>
    /// Usage: <c>if (driver is IExtendedAttributeSupport xatDriver) { ... }</c>
    /// </para>
    /// </remarks>
    public interface IFileSystemDriver : IDisposable
    {
        /// <summary>
        /// Gets the filesystem type identifier (e.g., "D64", "NDFS", "HFS").
        /// </summary>
        string FileSystemType { get; }

        /// <summary>
        /// Gets the separator character(s) used between filename and extension.
        /// Examples: "." for FAT/Windows, ":" for NDFS, "" (empty) for CBM DOS.
        /// </summary>
        string ExtensionSeparator { get; }

        /// <summary>
        /// Gets the volume label/name from the filesystem.
        /// </summary>
        string VolumeLabel { get; }

        /// <summary>
        /// Gets what can be done with the disk that is open now. A program offers a function when its flag is set, and does
        /// not have to know the driver: a flag that is set works, and a change without its flag is refused.
        /// </summary>
        DriverCapabilities Capabilities { get; }

        /// <summary>
        /// Gets what can be done in one folder: with the entries it holds, and with new ones put in it. A disk can differ from place to place,
        /// for example when only some partitions can hold folders. The default is the answer for the whole disk.
        /// </summary>
        /// <param name="path">
        /// The folder, <c>/</c> for the first level.
        /// </param>
        /// <returns>
        /// The flags; never one that <see cref="Capabilities"/> does not have.
        /// </returns>
        DriverCapabilities CapabilitiesAt(string path) => Capabilities;

        /// <summary>
        /// Indicates whether this driver supports read operations.
        /// </summary>
        bool CanRead { get; }

        /// <summary>
        /// Indicates whether this driver supports write operations.
        /// </summary>
        bool CanWrite { get; }

        /// <summary>
        /// Indicates whether this driver supports block-level access.
        /// </summary>
        bool HasBlockAccess { get; }

        /// <summary>
        /// Mounts a filesystem from the provided stream.
        /// </summary>
        /// <remarks>
        /// The driver owns the stream from here on: it closes it when the driver is disposed, so a
        /// file opened for the mount is free again once the driver is. A test over every provider
        /// (BlankImageRuleTests) holds every driver to this.
        /// </remarks>
        /// <param name="imageStream">
        /// Stream containing the filesystem image; the driver closes it on Dispose.
        /// </param>
        /// <param name="readOnly">
        /// If true, mount as read-only
        /// </param>
        /// <exception cref="InvalidDataException">
        /// Thrown when stream does not contain a valid filesystem
        /// </exception>
        void Mount(Stream imageStream, bool readOnly);

        /// <summary>
        /// Reads an entire file from the filesystem.
        /// </summary>
        /// <param name="path">
        /// Filesystem path (e.g., "/GAMES/PITFALL.PRG")
        /// </param>
        /// <returns>
        /// File contents as byte array
        /// </returns>
        /// <exception cref="FileNotFoundException">
        /// Thrown when file does not exist
        /// </exception>
        byte[] ReadFile(string path);

        /// <summary>
        /// Writes data to a file in the filesystem.
        /// </summary>
        /// <param name="path">
        /// Filesystem path
        /// </param>
        /// <param name="data">
        /// Data to write
        /// </param>
        /// <exception cref="UnauthorizedAccessException">
        /// Thrown when filesystem is read-only
        /// </exception>
        /// <exception cref="IOException">
        /// Thrown when write fails
        /// </exception>
        void WriteFile(string path, byte[] data);

        /// <summary>
        /// Deletes a file from the filesystem.
        /// </summary>
        /// <param name="path">
        /// Filesystem path
        /// </param>
        /// <exception cref="FileNotFoundException">
        /// Thrown when file does not exist
        /// </exception>
        /// <exception cref="UnauthorizedAccessException">
        /// Thrown when filesystem is read-only
        /// </exception>
        void DeleteFile(string path);

        /// <summary>
        /// Renames a file. The default implementation throws <see cref="NotSupportedException"/>;
        /// drivers that support renaming (e.g. CBM DOS) override this.
        /// </summary>
        /// <param name="oldPath">
        /// Existing file path.
        /// </param>
        /// <param name="newPath">
        /// The full new path, folders included. A name alone means a file in the root, so on a disk with folders the file
        /// would move there.
        /// </param>
        void RenameFile(string oldPath, string newPath)
            => throw new NotSupportedException("Rename is not supported by this driver");

        /// <summary>
        /// Creates a directory at the given path. The default implementation throws
        /// <see cref="NotSupportedException"/>; drivers that support directories override this.
        /// For NDFS a root-level path (e.g. "/ALICE") creates a User.
        /// </summary>
        /// <param name="path">
        /// Directory path to create.
        /// </param>
        void CreateDirectory(string path)
            => throw new NotSupportedException("Directory creation is not supported by this driver");

        /// <summary>
        /// Deletes an empty directory. The default implementation throws <see cref="NotSupportedException"/>;
        /// drivers that support it override this and report <see cref="DriverCapabilities.DeleteDirectory"/>.
        /// For NDFS a root-level path (e.g. "/ALICE") deletes a User that has no files.
        /// </summary>
        /// <param name="path">
        /// Directory path to delete. A directory that still holds something is refused, never emptied.
        /// </param>
        void DeleteDirectory(string path)
            => throw new NotSupportedException("Directory deletion is not supported by this driver");

        /// <summary>
        /// Lists contents of a directory.
        /// </summary>
        /// <param name="path">
        /// Directory path (use "/" or "" for root)
        /// </param>
        /// <returns>
        /// Array of directory entries
        /// </returns>
        /// <exception cref="DirectoryNotFoundException">
        /// Thrown when directory does not exist
        /// </exception>
        DirectoryEntry[] ListDirectory(string path);

        /// <summary>
        /// Gets metadata about a file or directory.
        /// </summary>
        /// <param name="path">
        /// Path to file or directory
        /// </param>
        /// <returns>
        /// File metadata, or null if not found
        /// </returns>
        FileMetadata? GetMetadata(string path);

        /// <summary>
        /// Reads a block of data at the specified address.
        /// </summary>
        /// <param name="address">
        /// Block address (LBA, track/sector, etc.)
        /// </param>
        /// <param name="buffer">
        /// Buffer to receive block data
        /// </param>
        /// <returns>
        /// Number of bytes read
        /// </returns>
        /// <exception cref="NotSupportedException">
        /// Thrown when HasBlockAccess is false
        /// </exception>
        /// <exception cref="ArgumentException">
        /// Thrown when <paramref name="address"/> is invalid
        /// </exception>
        int ReadBlock(BlockAddress address, Span<byte> buffer);

        /// <summary>
        /// Writes a block of data at the specified address.
        /// </summary>
        /// <param name="address">
        /// Block address
        /// </param>
        /// <param name="data">
        /// Data to write
        /// </param>
        /// <exception cref="NotSupportedException">
        /// Thrown when HasBlockAccess is false
        /// </exception>
        /// <exception cref="UnauthorizedAccessException">
        /// Thrown when filesystem is read-only
        /// </exception>
        /// <exception cref="ArgumentException">
        /// Thrown when <paramref name="address"/> is invalid
        /// </exception>
        void WriteBlock(BlockAddress address, ReadOnlySpan<byte> data);

        /// <summary>
        /// Gets information about block device characteristics.
        /// </summary>
        /// <returns>
        /// Block device information, or null if block access is not supported
        /// </returns>
        BlockDeviceInfo? GetBlockDeviceInfo();
    }
}
