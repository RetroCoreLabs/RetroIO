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
    /// Driver for Dragon and Color Computer DMK disk images (DragonDOS, DECB and OS-9 volumes).
    /// </summary>
    /// <remarks>
    /// The DMK file is decoded by <see cref="DmkDiskImage"/>, which also describes the format. The decoded sectors are handed to a
    /// <see cref="DragonDskDriver"/> behind a JVC header, so the choice of file system and everything after it is the DSK driver's.
    /// <para><b>Writing</b></para>
    /// A change made through the DSK driver lands in the decoded sectors. After every write, delete, rename or block write this driver gives the
    /// decoded sectors back to <see cref="DmkDiskImage.SetSectorImage"/>, which rebuilds the sector headers, data and both CRCs of the changed
    /// sectors, and writes the DMK file back to the stream from its start. An image whose header marks it write protected is mounted read-only.
    /// </remarks>
    public sealed class DragonDmkDriver : ISpaceReport, IFileSystemDriver, IExtendedAttributeSupport
    {
        private readonly DragonDskDriver _inner = new DragonDskDriver();
        private MemoryStream? _sectors;
        private DmkDiskImage? _image;
        private Stream? _fileStream;
        private bool _writable;

        /// <summary>
        /// Gets the file system type of the mounted volume.
        /// </summary>
        public string FileSystemType => _inner.FileSystemType;

        /// <summary>
        /// Gets the separator between a file name and its extension.
        /// </summary>
        public string ExtensionSeparator => _inner.ExtensionSeparator;

        /// <summary>
        /// Gets the volume label of the mounted volume.
        /// </summary>
        public string VolumeLabel => _inner.VolumeLabel;

        /// <summary>
        /// Gets what can be done with the mounted disk, as the DSK driver does. An image marked write protected cannot be changed.
        /// </summary>
        public DriverCapabilities Capabilities => CanWrite ? _inner.Capabilities : _inner.Capabilities & ~DriverCapabilities.AllChanges;

        /// <summary>
        /// Gets <c>true</c>, because this driver reads files.
        /// </summary>
        public bool CanRead => _inner.CanRead;

        /// <summary>
        /// Gets <c>true</c> when the image is mounted read-write, is not marked write protected and holds a volume that can be written.
        /// </summary>
        public bool CanWrite => _writable && _inner.CanWrite;

        /// <summary>
        /// Gets <c>true</c>, because the decoded sectors can be read as blocks.
        /// </summary>
        public bool HasBlockAccess => _inner.HasBlockAccess;

        /// <summary>
        /// Decodes the DMK image and mounts the volume on it.
        /// </summary>
        /// <param name="imageStream">
        /// The DMK file.
        /// </param>
        /// <param name="readOnly">
        /// Whether the image is mounted read-only.
        /// </param>
        /// <exception cref="InvalidDataException">
        /// Thrown when the image is damaged. See <see cref="DmkDiskImage.Parse(Stream)"/>.
        /// </exception>
        /// <exception cref="NotSupportedException">
        /// Thrown for a DMK disk that is not decoded. See <see cref="DmkDiskImage.Parse(Stream)"/>.
        /// </exception>
        public void Mount(Stream imageStream, bool readOnly)
        {
            DmkDiskImage image = DmkDiskImage.Parse(imageStream);

            // A disk the header marks write protected is never written, and a stream that cannot be written cannot take the changes back.
            _writable = !readOnly && !image.WriteProtected && imageStream.CanWrite && imageStream.CanSeek;
            _sectors = new MemoryStream(image.ToJvcImage(), _writable);
            _inner.Mount(_sectors, !_writable);
            _image = image;
            _fileStream = imageStream;
        }

        /// <summary>
        /// Reads a whole file from the mounted volume.
        /// </summary>
        /// <param name="path">
        /// The file.
        /// </param>
        /// <returns>
        /// The bytes of the file.
        /// </returns>
        public byte[] ReadFile(string path)
        {
            return _inner.ReadFile(path);
        }

        /// <summary>
        /// Gets the property keys of the mounted file system.
        /// </summary>
        /// <returns>
        /// The capabilities.
        /// </returns>
        public FileSystemCapabilities GetCapabilities() => _inner.GetCapabilities();

        /// <summary>
        /// Gets a file's properties.
        /// </summary>
        /// <param name="path">
        /// The file's path.
        /// </param>
        /// <returns>
        /// The properties, or <c>null</c> when there is no such file.
        /// </returns>
        public IDictionary<string, object>? GetFileProperties(string path) => _inner.GetFileProperties(path);

        /// <summary>
        /// Writes a file with its properties and saves the DMK file.
        /// </summary>
        /// <param name="path">
        /// The file's path.
        /// </param>
        /// <param name="data">
        /// The file's bytes.
        /// </param>
        /// <param name="propertyBag">
        /// The properties.
        /// </param>
        public void WriteFileWithProperties(string path, byte[] data, IDictionary<string, object> propertyBag)
        {
            _inner.WriteFileWithProperties(path, data, propertyBag);
            SaveToFile();
        }

        /// <summary>
        /// Changes a file's properties in place and saves the DMK file.
        /// </summary>
        /// <param name="path">
        /// The file's path.
        /// </param>
        /// <param name="changes">
        /// The new values by key.
        /// </param>
        public void SetFileProperties(string path, IReadOnlyDictionary<string, object> changes)
        {
            _inner.SetFileProperties(path, changes);
            SaveToFile();
        }

        /// <summary>
        /// Reads a file and its properties.
        /// </summary>
        /// <param name="path">
        /// The file's path.
        /// </param>
        /// <param name="propertyBag">
        /// Receives the properties.
        /// </param>
        /// <returns>
        /// The file's bytes.
        /// </returns>
        public byte[] ReadFileWithProperties(string path, IDictionary<string, object> propertyBag) => _inner.ReadFileWithProperties(path, propertyBag);

        /// <summary>
        /// Creates or replaces a file on the mounted volume and writes the DMK file back.
        /// </summary>
        /// <param name="path">
        /// The file.
        /// </param>
        /// <param name="data">
        /// The file contents.
        /// </param>
        /// <exception cref="UnauthorizedAccessException">
        /// Thrown when nothing is mounted for writing or the volume cannot be written.
        /// </exception>
        public void WriteFile(string path, byte[] data)
        {
            _inner.WriteFile(path, data);
            SaveToFile();
        }

        /// <summary>
        /// Deletes a file from the mounted volume and writes the DMK file back.
        /// </summary>
        /// <param name="path">
        /// The file.
        /// </param>
        /// <exception cref="UnauthorizedAccessException">
        /// Thrown when nothing is mounted for writing or the volume cannot be written.
        /// </exception>
        public void DeleteFile(string path)
        {
            _inner.DeleteFile(path);
            SaveToFile();
        }

        /// <summary>
        /// Renames a file, or a folder of an OS-9 disk, and writes the DMK file back.
        /// </summary>
        /// <param name="oldPath">
        /// Current full path.
        /// </param>
        /// <param name="newPath">
        /// New full path.
        /// </param>
        /// <exception cref="UnauthorizedAccessException">
        /// Thrown when nothing is mounted for writing or the volume cannot be written.
        /// </exception>
        public void RenameFile(string oldPath, string newPath)
        {
            _inner.RenameFile(oldPath, newPath);
            SaveToFile();
        }

        /// <summary>
        /// Makes an empty folder on an OS-9 disk and writes the DMK file back.
        /// </summary>
        /// <param name="path">
        /// The new folder. The folder it goes in must exist.
        /// </param>
        /// <exception cref="NotSupportedException">
        /// Thrown for a DragonDOS or DECB disk, which has one level of files.
        /// </exception>
        /// <exception cref="UnauthorizedAccessException">
        /// Thrown when nothing is mounted, the image is mounted read-only or the volume cannot be written.
        /// </exception>
        public void CreateDirectory(string path)
        {
            _inner.CreateDirectory(path);
            SaveToFile();
        }

        /// <summary>
        /// Deletes an empty folder on an OS-9 disk and writes the DMK file back.
        /// </summary>
        /// <param name="path">
        /// The folder.
        /// </param>
        /// <exception cref="NotSupportedException">
        /// Thrown for a DragonDOS or DECB disk, which has one level of files.
        /// </exception>
        /// <exception cref="IOException">
        /// Thrown when the folder is not empty.
        /// </exception>
        /// <exception cref="UnauthorizedAccessException">
        /// Thrown when nothing is mounted, the image is mounted read-only or the volume cannot be written.
        /// </exception>
        public void DeleteDirectory(string path)
        {
            _inner.DeleteDirectory(path);
            SaveToFile();
        }

        /// <summary>
        /// Lists a directory of the mounted volume.
        /// </summary>
        /// <param name="path">
        /// The directory.
        /// </param>
        /// <returns>
        /// The entries of the directory.
        /// </returns>
        public DirectoryEntry[] ListDirectory(string path)
        {
            return _inner.ListDirectory(path);
        }

        /// <summary>
        /// Gets the details of a file or directory of the mounted volume.
        /// </summary>
        /// <param name="path">
        /// The file or directory.
        /// </param>
        /// <returns>
        /// The metadata, or null when the path does not exist.
        /// </returns>
        public FileMetadata? GetMetadata(string path)
        {
            return _inner.GetMetadata(path);
        }

        /// <inheritdoc/>
        public bool TryGetSpace(out long freeBytes, out long totalBytes)
        {
            freeBytes = 0;
            totalBytes = 0;
            return _inner is ISpaceReport space && space.TryGetSpace(out freeBytes, out totalBytes);
        }

        /// <summary>
        /// Gets the number of free sectors of the mounted volume.
        /// </summary>
        /// <returns>
        /// The free sectors.
        /// </returns>
        public int GetBlocksFree()
        {
            return _inner.GetBlocksFree();
        }

        /// <summary>
        /// Reads one decoded sector.
        /// </summary>
        /// <param name="address">
        /// The logical block address of the sector.
        /// </param>
        /// <param name="buffer">
        /// Receives the 256 bytes of the sector.
        /// </param>
        /// <returns>
        /// The number of bytes read.
        /// </returns>
        public int ReadBlock(BlockAddress address, Span<byte> buffer)
        {
            return _inner.ReadBlock(address, buffer);
        }

        /// <summary>
        /// Writes one decoded sector and writes the DMK file back.
        /// </summary>
        /// <param name="address">
        /// The block to write.
        /// </param>
        /// <param name="data">
        /// The 256 bytes of the sector.
        /// </param>
        /// <exception cref="UnauthorizedAccessException">
        /// Thrown when nothing is mounted for writing.
        /// </exception>
        public void WriteBlock(BlockAddress address, ReadOnlySpan<byte> data)
        {
            _inner.WriteBlock(address, data);
            SaveToFile();
        }

        /// <summary>
        /// Gets the geometry of the decoded disk.
        /// </summary>
        /// <returns>
        /// The block device information.
        /// </returns>
        public BlockDeviceInfo? GetBlockDeviceInfo()
        {
            return _inner.GetBlockDeviceInfo();
        }

        /// <summary>
        /// Releases the volume and the decoded sectors.
        /// </summary>
        public void Dispose()
        {
            _inner.Dispose();
            _sectors?.Dispose();
            _sectors = null;
            _image = null;
            _fileStream?.Dispose();
            _fileStream = null;
        }

        // Gives the decoded sectors to the DMK image, which rebuilds the changed ones (headers, data, CRCs), and writes the whole file back.
        // The sectors in the memory stream are up to date because the DSK driver flushes its block device after every write.
        private void SaveToFile()
        {
            if (_image == null || _sectors == null || _fileStream == null)
            {
                return;
            }

            byte[] jvc = _sectors.ToArray();
            int changed = _image.SetSectorImage(new ReadOnlySpan<byte>(jvc, 5, jvc.Length - 5));
            if (changed == 0)
            {
                return;
            }

            byte[] file = _image.ToFileBytes();
            _fileStream.Position = 0;
            _fileStream.Write(file, 0, file.Length);
            _fileStream.Flush();
        }
    }
}
