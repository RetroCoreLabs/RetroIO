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
using RetroIO.Storage.Local.FileSystems;

namespace RetroIO.Storage.Local.Drivers
{
    /// <summary>
    /// What the read-only drivers for Unix disks and archives share: they read the names into a tree when the disk is opened, and
    /// the contents of a file when it is asked for.
    /// </summary>
    public abstract class UnixTreeDriver : IFileSystemDriver, IExtendedAttributeSupport, IPropertyTextForm
    {
        private UnixNode? _root;

        private protected UnixTreeDriver()
        {
        }

        /// <inheritdoc/>
        public abstract string FileSystemType { get; }

        /// <inheritdoc/>
        public virtual string VolumeLabel => string.Empty;

        /// <summary>
        /// Gets an empty string: a dot in a Unix name has no meaning to the system.
        /// </summary>
        public string ExtensionSeparator => string.Empty;

        /// <inheritdoc/>
        public virtual DriverCapabilities Capabilities =>
            DriverCapabilities.Read
            | DriverCapabilities.ListDirectory
            | DriverCapabilities.Subdirectories
            | DriverCapabilities.Permissions
            | DriverCapabilities.Timestamps
            | DriverCapabilities.ExtendedAttributes
            | DriverCapabilities.CaseSensitive
            | DriverCapabilities.SymbolicLinks
            | DriverCapabilities.HardLinks;

        /// <summary>
        /// Gets <see langword="true"/>.
        /// </summary>
        public bool CanRead => true;

        /// <summary>
        /// Gets <see langword="false"/>.
        /// </summary>
        public bool CanWrite => false;

        /// <summary>
        /// Gets <see langword="false"/>.
        /// </summary>
        public bool HasBlockAccess => false;

        /// <summary>
        /// Reads the names on the disk or in the archive.
        /// </summary>
        /// <param name="image">
        /// The file; it stays open as long as the driver is in use.
        /// </param>
        /// <returns>
        /// The root folder.
        /// </returns>
        private protected abstract UnixNode Load(Stream image);

        /// <summary>
        /// Opens a disk or archive.
        /// </summary>
        /// <param name="imageStream">
        /// The file. It must be possible to move to any place in it.
        /// </param>
        /// <param name="readOnly">
        /// Not used: nothing is ever written.
        /// </param>
        /// <exception cref="InvalidDataException">
        /// Thrown when it is not of this kind.
        /// </exception>
        public void Mount(Stream imageStream, bool readOnly)
        {
            ArgumentNullException.ThrowIfNull(imageStream);
            _root = Load(imageStream);
        }

        /// <inheritdoc/>
        public byte[] ReadFile(string path)
        {
            UnixNode node = Find(path) ?? throw new FileNotFoundException("File not found: " + path);
            if (node.Type == UnixFileProperties.TypeDirectory)
            {
                throw new InvalidOperationException("Path is a directory, not a file: " + path);
            }

            Check(node, path);
            try
            {
                return node.Read();
            }
            catch (InvalidDataException problem)
            {
                throw new InvalidDataException(path + ": " + problem.Message, problem);
            }
        }

        /// <inheritdoc/>
        public DirectoryEntry[] ListDirectory(string path)
        {
            UnixNode folder = Find(path) ?? throw new DirectoryNotFoundException("Directory not found: " + path);
            if (folder.Type != UnixFileProperties.TypeDirectory)
            {
                throw new InvalidOperationException("Path is not a directory: " + path);
            }

            Check(folder, path);
            string start = "/" + (path ?? string.Empty).Trim('/');
            DirectoryEntry[] entries = new DirectoryEntry[folder.Names.Count];
            for (int i = 0; i < entries.Length; i++)
            {
                string name = folder.Names[i];
                entries[i] = new DirectoryEntry { Name = name, Metadata = Describe(folder.Children[i], name, start == "/" ? start + name : start + "/" + name) };
            }

            return entries;
        }

        /// <inheritdoc/>
        public FileMetadata? GetMetadata(string path)
        {
            UnixNode? node = Find(path);
            string full = "/" + (path ?? string.Empty).Trim('/');
            return node == null ? null : Describe(node, full.Substring(full.LastIndexOf('/') + 1), full);
        }

        /// <inheritdoc/>
        public FileSystemCapabilities GetCapabilities() => ExtendedAttributeValues.ReadOnly(UnixFileProperties.Keys, UnixFileProperties.Descriptions);

        /// <inheritdoc/>
        public IDictionary<string, object>? GetFileProperties(string path) => ExtendedAttributeValues.FromMetadata(GetMetadata(path), UnixFileProperties.Keys);

        /// <inheritdoc/>
        public string? PropertyText(string key, IDictionary<string, object> properties) => UnixFileProperties.PropertyText(key, properties);

        /// <inheritdoc/>
        public byte[] ReadFileWithProperties(string path, IDictionary<string, object> propertyBag)
        {
            byte[] data = ReadFile(path);
            ExtendedAttributeValues.CopyInto(GetFileProperties(path), propertyBag);
            return data;
        }

        /// <inheritdoc/>
        public void SetFileProperties(string path, IReadOnlyDictionary<string, object> changes) => ExtendedAttributeValues.CheckChanges(GetCapabilities(), changes);

        /// <inheritdoc/>
        public void WriteFileWithProperties(string path, byte[] data, IDictionary<string, object> propertyBag) => throw ReadOnly();

        /// <inheritdoc/>
        public void WriteFile(string path, byte[] data) => throw ReadOnly();

        /// <inheritdoc/>
        public void DeleteFile(string path) => throw ReadOnly();

        /// <inheritdoc/>
        public int ReadBlock(BlockAddress address, Span<byte> buffer) => throw new NotSupportedException(FileSystemType + ": only files are read");

        /// <inheritdoc/>
        public void WriteBlock(BlockAddress address, ReadOnlySpan<byte> data) => throw ReadOnly();

        /// <summary>
        /// Gets null: only files are read.
        /// </summary>
        /// <returns>
        /// Always null.
        /// </returns>
        public BlockDeviceInfo? GetBlockDeviceInfo() => null;

        /// <summary>
        /// Lets go of the disk or archive.
        /// </summary>
        public void Dispose()
        {
            _root = null;
            GC.SuppressFinalize(this);
        }

        private UnauthorizedAccessException ReadOnly() => new UnauthorizedAccessException(FileSystemType + " is only read, nothing can be changed");

        private static void Check(UnixNode node, string? path)
        {
            if (node.Problem.Length != 0)
            {
                throw new InvalidDataException(path + ": " + node.Problem);
            }
        }

        private UnixNode? Find(string? path)
        {
            UnixNode? node = _root ?? throw new InvalidOperationException("Disk image not mounted");
            string[] names = (path ?? string.Empty).Split('/', StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < names.Length && node != null; i++)
            {
                node = node.Find(names[i]);
            }

            return node;
        }

        // A damaged link is shown without the place it points to, so the rest of its folder can be seen.
        private static string? TargetOf(UnixNode link)
        {
            try
            {
                return link.Problem.Length == 0 ? Encoding.Latin1.GetString(link.Read()) : null;
            }
            catch (InvalidDataException)
            {
                return null;
            }
        }

        private static FileMetadata Describe(UnixNode node, string name, string path)
        {
            FileMetadata metadata = new FileMetadata
            {
                Name = name,
                Path = path,
                IsDirectory = node.Type == UnixFileProperties.TypeDirectory,
                Size = node.Size,
                ModifiedTime = DateTimeOffset.FromUnixTimeSeconds(node.Modified).DateTime,
                AccessedTime = node.Accessed == null ? null : DateTimeOffset.FromUnixTimeSeconds(node.Accessed.Value).DateTime,
            };
            string? target = node.Type == UnixFileProperties.TypeSymbolicLink ? TargetOf(node) : null;
            (int major, int minor) = node.Device ?? (0, 0);
            UnixFileProperties.Fill(metadata, node.Mode, node.Links, node.Uid, node.Gid, major << 8 | minor, target);

            // The property has room for 8 bits of each. Nothing is better than a wrong number.
            if (node.Device == null || major > 255 || minor > 255)
            {
                metadata.Properties.Remove(UnixFileProperties.DeviceKey);
            }

            return metadata;
        }
    }
}
