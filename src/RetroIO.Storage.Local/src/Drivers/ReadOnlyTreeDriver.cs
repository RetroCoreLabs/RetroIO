//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.IO;
using RetroIO.Storage.Core;
using RetroIO.Storage.Local.FileSystems;

namespace RetroIO.Storage.Local.Drivers
{
    /// <summary>
    /// What drivers share that only read: they read the names into a tree when the disk or archive is opened, and the contents of
    /// a file when it is asked for.
    /// </summary>
    public abstract class ReadOnlyTreeDriver : IFileSystemDriver
    {
        private TreeNode? _root;
        private Stream? _image;

        private protected ReadOnlyTreeDriver()
        {
        }

        /// <inheritdoc/>
        public abstract string FileSystemType { get; }

        /// <inheritdoc/>
        public virtual string VolumeLabel => string.Empty;

        /// <summary>
        /// Gets an empty string: a dot in a name has no meaning to these systems.
        /// </summary>
        public string ExtensionSeparator => string.Empty;

        /// <inheritdoc/>
        public abstract DriverCapabilities Capabilities { get; }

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
        private protected abstract TreeNode Load(Stream image);

        /// <summary>
        /// Opens a disk or archive.
        /// </summary>
        /// <param name="imageStream">
        /// The file. It must be possible to move to any place in it. The driver closes it when it is disposed.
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
            if (_image != imageStream)
            {
                _image?.Dispose();
            }

            // Kept before it is read, so that Dispose closes it also when it is refused.
            _image = imageStream;
            _root = null;
            _root = Load(imageStream);
        }

        /// <inheritdoc/>
        public byte[] ReadFile(string path)
        {
            TreeNode node = Find(path) ?? throw new FileNotFoundException("File not found: " + path);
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
            TreeNode folder = Find(path) ?? throw new DirectoryNotFoundException("Directory not found: " + path);
            if (folder.Type != UnixFileProperties.TypeDirectory)
            {
                throw new InvalidOperationException("Path is not a directory: " + path);
            }

            Open(folder);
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
            TreeNode? node = Find(path);
            string full = "/" + (path ?? string.Empty).Trim('/');
            return node == null ? null : Describe(node, full.Substring(full.LastIndexOf('/') + 1), full);
        }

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
            Close();
            _image?.Dispose();
            _image = null;
            GC.SuppressFinalize(this);
        }

        /// <summary>
        /// Lets go of what the driver has opened itself.
        /// </summary>
        private protected virtual void Close()
        {
        }

        /// <summary>
        /// Makes the error for every attempt to change something.
        /// </summary>
        /// <returns>
        /// The error.
        /// </returns>
        private protected UnauthorizedAccessException ReadOnly() => new UnauthorizedAccessException(FileSystemType + " is only read, nothing can be changed");

        // A folder that cannot be filled says why when it is listed.
        private static void Open(TreeNode folder)
        {
            Action<TreeNode>? fill = folder.Fill;
            folder.Fill = null;
            try
            {
                fill?.Invoke(folder);
            }
            catch (Exception problem) when (problem is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                folder.Problem = problem.Message;
            }
        }

        private static void Check(TreeNode node, string? path)
        {
            if (node.Problem.Length != 0)
            {
                throw new InvalidDataException(path + ": " + node.Problem);
            }
        }

        private TreeNode? Find(string? path)
        {
            TreeNode? node = _root ?? throw new InvalidOperationException("Disk image not mounted");
            string[] names = (path ?? string.Empty).Split('/', StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < names.Length && node != null; i++)
            {
                Open(node);
                node = node.Find(names[i]);
            }

            return node;
        }

        /// <summary>
        /// Describes a file or folder.
        /// </summary>
        /// <param name="node">
        /// The file or folder.
        /// </param>
        /// <param name="name">
        /// Its name.
        /// </param>
        /// <param name="path">
        /// Its full path.
        /// </param>
        /// <returns>
        /// What a listing shows.
        /// </returns>
        private protected virtual FileMetadata Describe(TreeNode node, string name, string path)
        {
            return new FileMetadata
            {
                Name = name,
                Path = path,
                IsDirectory = node.Type == UnixFileProperties.TypeDirectory,
                Size = node.Size,
                ModifiedTime = TimeOf(node.Modified),
                AccessedTime = TimeOf(node.Accessed),
            };
        }

        private static DateTime? TimeOf(uint? seconds) => seconds == null ? null : DateTimeOffset.FromUnixTimeSeconds(seconds.Value).DateTime;
    }
}
