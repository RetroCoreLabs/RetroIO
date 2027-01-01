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

namespace RetroIO.Storage.Formats.Drivers
{
    /// <summary>
    /// What drivers share whose file is not the plain sectors of a disk: the sectors are taken out into memory, another driver works on
    /// them, and after every change the whole file is made again.
    /// </summary>
    public abstract class UnpackedImageDriver : ISpaceReport, IDirectoryDamageReport, IFileDamageReport, IFileSystemDriver, IExtendedAttributeSupport
    {
        private readonly IFileSystemDriver _inner;
        private MemoryStream? _sectors;
        private Stream? _file;
        private bool _writable;

        /// <summary>
        /// Makes the driver.
        /// </summary>
        /// <param name="inner">
        /// The driver for the plain sectors. It is owned by this one.
        /// </param>
        private protected UnpackedImageDriver(IFileSystemDriver inner) => _inner = inner;

        /// <inheritdoc/>
        public virtual string FileSystemType => _inner.FileSystemType;

        /// <inheritdoc/>
        public string ExtensionSeparator => _inner.ExtensionSeparator;

        /// <inheritdoc/>
        public string VolumeLabel => _inner.VolumeLabel;

        /// <inheritdoc/>
        public DriverCapabilities Capabilities => CanWrite ? _inner.Capabilities : _inner.Capabilities & ~DriverCapabilities.AllChanges;

        /// <inheritdoc/>
        public bool CanRead => _inner.CanRead;

        /// <inheritdoc/>
        public bool CanWrite => _writable && _inner.CanWrite;

        /// <inheritdoc/>
        public bool HasBlockAccess => _inner.HasBlockAccess;

        /// <summary>
        /// Takes the sectors out of the file and opens them.
        /// </summary>
        /// <param name="imageStream">
        /// The file. The driver owns it from here on.
        /// </param>
        /// <param name="readOnly">
        /// Whether nothing may be changed. A file that cannot be written is always read-only.
        /// </param>
        /// <exception cref="InvalidDataException">
        /// Thrown when the file is damaged or of another kind.
        /// </exception>
        public void Mount(Stream imageStream, bool readOnly)
        {
            // The one before is closed; every change of it is in its file already. The new one is ours also when it is refused below.
            _sectors?.Dispose();
            _sectors = null;
            if (_file != imageStream)
            {
                _file?.Dispose();
            }

            _file = imageStream;
            byte[] sectors = Unpack(imageStream, out bool writeProtected);
            _writable = !readOnly && !writeProtected && imageStream.CanWrite && imageStream.CanSeek;
            _sectors = new MemoryStream(sectors, _writable);
            OpenInner(_sectors, !_writable);
        }

        /// <inheritdoc/>
        public byte[] ReadFile(string path) => _inner.ReadFile(path);

        /// <inheritdoc/>
        public DirectoryEntry[] ListDirectory(string path) => _inner.ListDirectory(path);

        /// <inheritdoc/>
        public string[] GetDirectoryDamage(string path) => _inner is IDirectoryDamageReport report ? report.GetDirectoryDamage(path) : Array.Empty<string>();

        /// <inheritdoc/>
        public string GetFileDamage(string path) => _inner is IFileDamageReport report ? report.GetFileDamage(path) : string.Empty;

        /// <inheritdoc/>
        public FileMetadata? GetMetadata(string path) => _inner.GetMetadata(path);

        /// <inheritdoc/>
        public int ReadBlock(BlockAddress address, Span<byte> buffer) => _inner.ReadBlock(address, buffer);

        /// <inheritdoc/>
        public BlockDeviceInfo? GetBlockDeviceInfo() => _inner.GetBlockDeviceInfo();

        /// <inheritdoc/>
        public bool TryGetSpace(out long freeBytes, out long totalBytes)
        {
            freeBytes = 0;
            totalBytes = 0;
            return _inner is ISpaceReport space && space.TryGetSpace(out freeBytes, out totalBytes);
        }

        /// <inheritdoc/>
        public FileSystemCapabilities GetCapabilities() => Properties.GetCapabilities();

        /// <inheritdoc/>
        public IDictionary<string, object>? GetFileProperties(string path) => Properties.GetFileProperties(path);

        /// <inheritdoc/>
        public byte[] ReadFileWithProperties(string path, IDictionary<string, object> propertyBag) => Properties.ReadFileWithProperties(path, propertyBag);

        /// <inheritdoc/>
        public void WriteFileWithProperties(string path, byte[] data, IDictionary<string, object> propertyBag)
        {
            Properties.WriteFileWithProperties(path, data, propertyBag);
            Save();
        }

        /// <inheritdoc/>
        public void SetFileProperties(string path, IReadOnlyDictionary<string, object> changes)
        {
            Properties.SetFileProperties(path, changes);
            Save();
        }

        /// <inheritdoc/>
        public void WriteFile(string path, byte[] data)
        {
            _inner.WriteFile(path, data);
            Save();
        }

        /// <inheritdoc/>
        public void DeleteFile(string path)
        {
            _inner.DeleteFile(path);
            Save();
        }

        /// <inheritdoc/>
        public void RenameFile(string oldPath, string newPath)
        {
            _inner.RenameFile(oldPath, newPath);
            Save();
        }

        /// <inheritdoc/>
        public void CreateDirectory(string path)
        {
            _inner.CreateDirectory(path);
            Save();
        }

        /// <inheritdoc/>
        public void DeleteDirectory(string path)
        {
            _inner.DeleteDirectory(path);
            Save();
        }

        /// <inheritdoc/>
        public void WriteBlock(BlockAddress address, ReadOnlySpan<byte> data)
        {
            _inner.WriteBlock(address, data);
            Save();
        }

        /// <summary>
        /// Closes the disk and its file.
        /// </summary>
        public void Dispose()
        {
            _inner.Dispose();
            _sectors?.Dispose();
            _sectors = null;
            _file?.Dispose();
            _file = null;
            GC.SuppressFinalize(this);
        }

        // Opens the sectors that Unpack gave. A disk with sectors that cannot be read does it in its own way.
        private protected virtual void OpenInner(Stream sectors, bool readOnly) => _inner.Mount(sectors, readOnly);

        // The plain sectors in the file, and whether the disk itself says that it may not be written.
        private protected abstract byte[] Unpack(Stream file, out bool writeProtected);

        // The whole file with these sectors, or null when they are the ones it has.
        private protected abstract byte[]? Pack(byte[] sectors);

        private IExtendedAttributeSupport Properties => (IExtendedAttributeSupport)_inner;

        // A packed disk can become smaller. A file on some servers (TNFS, FTP) cannot be made shorter while it is open. What is left of
        // the old one does no harm there: the header says how many tracks there are, and nobody reads on after the last.
        private void ShortenTo(long length)
        {
            try
            {
                _file!.SetLength(length);
            }
            catch (NotSupportedException)
            {
            }
        }

        private void Save()
        {
            if (_sectors == null || _file == null)
            {
                return;
            }

            byte[]? file = Pack(_sectors.ToArray());
            if (file == null)
            {
                return;
            }

            _file.Position = 0;
            _file.Write(file, 0, file.Length);
            if (file.Length < _file.Length)
            {
                ShortenTo(file.Length);
            }

            _file.Flush();
        }
    }
}
