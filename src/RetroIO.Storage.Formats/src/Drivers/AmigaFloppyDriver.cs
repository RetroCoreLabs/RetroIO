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
using RetroIO.Storage.Formats.FileSystems;
using RetroIO.Storage.Formats.Streams;

namespace RetroIO.Storage.Formats.Drivers
{
    /// <summary>
    /// Reads and writes Amiga floppy images (.adf) with an AmigaDOS file system.
    /// </summary>
    public sealed class AmigaFloppyDriver : IFileSystemDriver, IExtendedAttributeSupport, ISpaceReport, IDirectoryDamageReport, IFileDamageReport
    {
        /// <summary>
        /// The property with the comment of a file, up to 79 characters.
        /// </summary>
        public const string CommentKey = "amiga.comment";

        /// <summary>
        /// The property with the date of the last change.
        /// </summary>
        public const string DateKey = "amiga.date";

        /// <summary>
        /// The property that says a file may be read.
        /// </summary>
        public const string ReadKey = "amiga.read";

        /// <summary>
        /// The property that says a file may be written.
        /// </summary>
        public const string WriteKey = "amiga.write";

        /// <summary>
        /// The property that says a file may be run.
        /// </summary>
        public const string ExecuteKey = "amiga.execute";

        /// <summary>
        /// The property that says a file may be deleted.
        /// </summary>
        public const string DeleteKey = "amiga.delete";

        /// <summary>
        /// The property that says a file has been backed up since it was last changed.
        /// </summary>
        public const string ArchiveKey = "amiga.archive";

        /// <summary>
        /// The property that says a program can be kept in memory and shared.
        /// </summary>
        public const string PureKey = "amiga.pure";

        /// <summary>
        /// The property that says a file is a script.
        /// </summary>
        public const string ScriptKey = "amiga.script";

        /// <summary>
        /// The property that holds the hold bit.
        /// </summary>
        public const string HoldKey = "amiga.hold";

        /// <summary>
        /// The property with the protection bits 8 to 31, which only multi-user systems use.
        /// </summary>
        public const string OtherProtectionKey = "amiga.other_protection";

        /// <summary>
        /// The property with the user number.
        /// </summary>
        public const string UserKey = "amiga.user";

        /// <summary>
        /// The property with the group number.
        /// </summary>
        public const string GroupKey = "amiga.group";

        private Stream? _image;
        private GenericBlockDevice? _device;
        private AmigaDosFileSystem? _files;

        /// <inheritdoc/>
        public string FileSystemType => "Amiga";

        /// <inheritdoc/>
        public string ExtensionSeparator => ".";

        /// <inheritdoc/>
        public string VolumeLabel => _files?.VolumeLabel ?? string.Empty;

        /// <summary>
        /// Gets the kind of AmigaDOS file system on the disk, such as "OFS" or "FFS international"; empty before mount.
        /// </summary>
        public string DiskFormat => _files?.FileSystemType ?? string.Empty;

        /// <inheritdoc/>
        public DriverCapabilities Capabilities
        {
            get
            {
                DriverCapabilities caps = DriverCapabilities.Read | DriverCapabilities.ListDirectory | DriverCapabilities.Subdirectories
                    | DriverCapabilities.Timestamps | DriverCapabilities.Permissions | DriverCapabilities.ExtendedAttributes
                    | DriverCapabilities.VolumeLabel | DriverCapabilities.BlockRead;
                return CanWrite
                    ? caps | DriverCapabilities.Write | DriverCapabilities.Delete | DriverCapabilities.Rename | DriverCapabilities.CreateDirectory | DriverCapabilities.DeleteDirectory | DriverCapabilities.RenameDirectory | DriverCapabilities.BlockWrite
                    : caps;
            }
        }

        /// <inheritdoc/>
        public bool CanRead => true;

        /// <inheritdoc/>
        public bool CanWrite => _device != null && !_device.IsReadOnly;

        /// <inheritdoc/>
        public bool HasBlockAccess => true;

        /// <summary>
        /// The layout of the disk in an image of a given size.
        /// </summary>
        /// <remarks>
        /// Some drives step past cylinder 79, and an image can hold those tracks too, up to cylinder 82; the file system
        /// still covers 80. A double density image can have up to 511 stray bytes at its end. Both as in WinUAE,
        /// disk.cpp lines 1720 to 1785 (commit d90954e2).
        /// </remarks>
        /// <param name="imageSize">
        /// The size of the image in bytes.
        /// </param>
        /// <returns>
        /// The layout of the 80 cylinders, or <see langword="null"/> when it is not the size of an Amiga floppy.
        /// </returns>
        public static BlockDeviceDescriptor? LayoutOf(long imageSize)
        {
            BlockDeviceDescriptor[] layouts = { BlockDeviceDescriptor.AmigaADF, BlockDeviceDescriptor.AmigaADF_HD };
            for (int i = 0; i < layouts.Length; i++)
            {
                long size = layouts[i].ExpectedImageSize;
                long cylinder = size / 80;
                bool strayBytes = i == 0 && imageSize > size && imageSize < size + 512;
                if (strayBytes || (imageSize >= size && imageSize <= size + 3 * cylinder && imageSize % cylinder == 0))
                {
                    return layouts[i];
                }
            }

            return null;
        }

        /// <inheritdoc/>
        /// <exception cref="InvalidDataException">
        /// The image has not the size of an Amiga floppy, or no AmigaDOS file system.
        /// </exception>
        public void Mount(Stream imageStream, bool readOnly)
        {
            ArgumentNullException.ThrowIfNull(imageStream);
            BlockDeviceDescriptor layout = LayoutOf(imageStream.Length)
                ?? throw new InvalidDataException($"An image of {imageStream.Length} bytes is not an Amiga floppy; those have 901,120 or 1,802,240 bytes");
            GenericBlockDevice device = new GenericBlockDevice(layout);
            device.Mount(imageStream.Length == layout.ExpectedImageSize ? imageStream : new SubStream(imageStream, 0, layout.ExpectedImageSize), readOnly);
            AmigaDosFileSystem files = new AmigaDosFileSystem();
            files.Initialize(device);
            _files = files;
            _device = device;
            _image = imageStream;
        }

        // ===================================================================
        // FILES
        // ===================================================================

        /// <inheritdoc/>
        public DirectoryEntry[] ListDirectory(string path) => Files().ListDirectory(path);

        /// <inheritdoc/>
        public string[] GetDirectoryDamage(string path) => Files().GetDirectoryDamage(path);

        /// <inheritdoc/>
        public string GetFileDamage(string path) => Files().GetFileDamage(path);

        /// <inheritdoc/>
        public FileMetadata? GetMetadata(string path) => Files().GetMetadata(path);

        /// <inheritdoc/>
        public byte[] ReadFile(string path) => Files().ReadFile(path);

        /// <inheritdoc/>
        public void WriteFile(string path, byte[] data) => Files().WriteFile(path, data);

        /// <inheritdoc/>
        public void DeleteFile(string path) => Files().DeleteFile(path);

        /// <inheritdoc/>
        public void RenameFile(string oldPath, string newPath) => Files().Rename(oldPath, newPath);

        /// <inheritdoc/>
        public void CreateDirectory(string path) => Files().CreateDirectory(path);

        /// <summary>
        /// Deletes an empty directory.
        /// </summary>
        /// <param name="path">
        /// The path of the directory.
        /// </param>
        public void DeleteDirectory(string path) => Files().DeleteDirectory(path);

        /// <inheritdoc/>
        public bool TryGetSpace(out long freeBytes, out long totalBytes) => Files().TryGetSpace(out freeBytes, out totalBytes);

        // ===================================================================
        // EXTENDED ATTRIBUTES
        // ===================================================================

        /// <inheritdoc/>
        public FileSystemCapabilities GetCapabilities() => AmigaFileProperties.Capabilities();

        /// <inheritdoc/>
        public IDictionary<string, object>? GetFileProperties(string path) => AmigaFileProperties.Read(GetMetadata(path));

        /// <inheritdoc/>
        public void SetFileProperties(string path, IReadOnlyDictionary<string, object> changes) => AmigaFileProperties.Change(Files(), path, changes);

        /// <inheritdoc/>
        public void WriteFileWithProperties(string path, byte[] data, IDictionary<string, object> propertyBag)
        {
            Files().WriteFile(path, data);
            AmigaFileProperties.Apply(Files(), path, propertyBag, justWritten: true);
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

        /// <inheritdoc/>
        public int ReadBlock(BlockAddress address, Span<byte> buffer)
        {
            Files();
            return _device!.ReadBlock(address, buffer);
        }

        /// <inheritdoc/>
        public void WriteBlock(BlockAddress address, ReadOnlySpan<byte> data)
        {
            Files();
            _device!.WriteBlock(address, data);
        }

        /// <inheritdoc/>
        public BlockDeviceInfo? GetBlockDeviceInfo()
        {
            Files();
            return _device!.GetBlockDeviceInfo();
        }

        /// <inheritdoc/>
        public void Dispose()
        {
            _files = null;
            _device?.Dispose();
            _device = null;
            _image?.Dispose();
            _image = null;
        }

        private AmigaDosFileSystem Files() => _files ?? throw new InvalidOperationException("Disk image not mounted");
    }
}
