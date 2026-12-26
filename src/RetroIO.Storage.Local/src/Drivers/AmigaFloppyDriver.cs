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
using RetroIO.Storage.Core;
using RetroIO.Storage.Local.BlockDevices;
using RetroIO.Storage.Local.FileSystems;
using RetroIO.Storage.Local.Streams;

namespace RetroIO.Storage.Local.Drivers
{
    /// <summary>
    /// Reads and writes Amiga floppy images (.adf) with an AmigaDOS file system.
    /// </summary>
    public sealed class AmigaFloppyDriver : IFileSystemDriver, IExtendedAttributeSupport, ISpaceReport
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

        // The flags in the order of bits 0 to 7 of the protection long. The first four are stored the other way
        // round: the bit is set when the action is not allowed (ADF FAQ 4.3).
        private static readonly string[] FlagKeys = { DeleteKey, ExecuteKey, WriteKey, ReadKey, ArchiveKey, PureKey, ScriptKey, HoldKey };
        private const int InvertedFlags = 4;

        private static readonly OptionDescription[] PropertyDescriptionList =
        {
            new OptionDescription { Id = CommentKey, Label = "Comment", Description = "The note the FileNote command puts on a file.", Kind = OptionKind.Text, MaxLength = AmigaDosFileSystem.LongestComment },
            new OptionDescription { Id = DateKey, Label = "Changed", Description = "When the file was last changed, by the clock of the Amiga.", Kind = OptionKind.Date },
            Flag(ReadKey, "Can be read", "The r bit.", "true"),
            Flag(WriteKey, "Can be written", "The w bit.", "true"),
            Flag(ExecuteKey, "Can be run", "The e bit.", "true"),
            Flag(DeleteKey, "Can be deleted", "The d bit.", "true"),
            Flag(ArchiveKey, "Backed up", "The a bit: set by a backup program, and cleared when the file is changed.", "false"),
            Flag(PureKey, "Pure", "The p bit: the program can be kept in memory and used by several tasks at once.", "false"),
            Flag(ScriptKey, "Script", "The s bit: the file is a list of commands that can be run by its name.", "false"),
            Flag(HoldKey, "Hold", "The h bit: a pure program stays in memory after it was run.", "false"),
            new OptionDescription { Id = OtherProtectionKey, Label = "Other protection bits", Description = "Bits 8 to 31 of the protection as one number: what the group and other users may do. 0 on a normal Amiga.", Kind = OptionKind.Number, Minimum = 0, Maximum = 0xFFFFFF, Default = "0" },
            new OptionDescription { Id = UserKey, Label = "User number", Description = "The owner of the file on a multi-user system. 0 on a normal Amiga.", Kind = OptionKind.Number, Minimum = 0, Maximum = 0xFFFF, Default = "0" },
            new OptionDescription { Id = GroupKey, Label = "Group number", Description = "The group of the file on a multi-user system. 0 on a normal Amiga.", Kind = OptionKind.Number, Minimum = 0, Maximum = 0xFFFF, Default = "0" },
        };

        private Stream? _image;
        private GenericBlockDevice? _device;
        private AmigaDosFileSystem? _files;

        private static OptionDescription Flag(string id, string label, string description, string normal)
        {
            return new OptionDescription { Id = id, Label = label, Description = description, Kind = OptionKind.Flag, Default = normal };
        }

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
                    ? caps | DriverCapabilities.Write | DriverCapabilities.Delete | DriverCapabilities.Rename | DriverCapabilities.CreateDirectory | DriverCapabilities.BlockWrite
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
        /// <exception cref="InvalidDataException">The image has not the size of an Amiga floppy, or no AmigaDOS file system.</exception>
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
        public bool TryGetSpace(out long freeBytes, out long totalBytes)
        {
            freeBytes = (long)Files().GetBlocksFree() * _device!.BlockSize;
            totalBytes = ((long)_device.TotalBlocks - AmigaDosFileSystem.FloppyReservedBlocks) * _device.BlockSize;
            return true;
        }

        // ===================================================================
        // EXTENDED ATTRIBUTES
        // ===================================================================

        /// <inheritdoc/>
        public FileSystemCapabilities GetCapabilities()
        {
            string[] keys = new string[PropertyDescriptionList.Length];
            for (int i = 0; i < keys.Length; i++)
            {
                keys[i] = PropertyDescriptionList[i].Id;
            }

            return new FileSystemCapabilities
            {
                SupportsExtendedAttributes = true,
                SupportedPropertyKeys = keys,
                WritablePropertyKeys = (string[])keys.Clone(),
                PropertyDescriptions = PropertyDescriptionList,
            };
        }

        /// <inheritdoc/>
        public IDictionary<string, object>? GetFileProperties(string path)
        {
            FileMetadata? metadata = Files().GetMetadata(path);
            if (metadata == null)
            {
                return null;
            }

            uint protection = metadata.GetProperty<uint>("Protection");
            uint owner = metadata.GetProperty<uint>("Owner");
            Dictionary<string, object> properties = new Dictionary<string, object>
            {
                { CommentKey, metadata.GetProperty<string>("Comment") ?? string.Empty },
                { DateKey, metadata.ModifiedTime.HasValue ? metadata.ModifiedTime.Value : string.Empty },
                { OtherProtectionKey, (long)(protection >> 8) },
                { UserKey, (long)(owner >> 16) },
                { GroupKey, (long)(owner & 0xFFFF) },
            };
            for (int i = 0; i < FlagKeys.Length; i++)
            {
                properties[FlagKeys[i]] = ((protection & (1u << i)) != 0) != (i < InvertedFlags);
            }

            return properties;
        }

        /// <inheritdoc/>
        public void SetFileProperties(string path, IReadOnlyDictionary<string, object> changes)
        {
            ExtendedAttributeValues.CheckChanges(GetCapabilities(), changes);
            Apply(path, new Dictionary<string, object>(changes, StringComparer.Ordinal));
        }

        /// <inheritdoc/>
        public void WriteFileWithProperties(string path, byte[] data, IDictionary<string, object> propertyBag)
        {
            Files().WriteFile(path, data);
            Apply(path, propertyBag);
        }

        // Stores the properties that are given; the others stay.
        private void Apply(string path, IDictionary<string, object> given)
        {
            FileMetadata metadata = Files().GetMetadata(path) ?? throw new FileNotFoundException("There is no such file: " + path);
            uint protection = metadata.GetProperty<uint>("Protection");
            uint owner = metadata.GetProperty<uint>("Owner");
            for (int i = 0; i < FlagKeys.Length; i++)
            {
                if (ExtendedAttributeValues.TryGetBool(given, FlagKeys[i], out bool on))
                {
                    protection = on != (i < InvertedFlags) ? protection | (1u << i) : protection & ~(1u << i);
                }
            }

            protection = (protection & 0xFF) | (Number(given, OtherProtectionKey, protection >> 8, 0xFFFFFF) << 8);
            owner = (Number(given, UserKey, owner >> 16, 0xFFFF) << 16) | Number(given, GroupKey, owner & 0xFFFF, 0xFFFF);
            string? comment = ExtendedAttributeValues.TryGetString(given, CommentKey, out string text) ? text : null;
            Files().SetAttributes(path, protection, owner, comment, DateIn(given, metadata.ModifiedTime));
        }

        private static uint Number(IDictionary<string, object> given, string key, uint current, uint most)
        {
            if (!ExtendedAttributeValues.TryGetLong(given, key, out long value))
            {
                return current;
            }

            return value >= 0 && value <= most ? (uint)value : throw new ArgumentException($"{key} must be from 0 to {most}, not {value}", nameof(given));
        }

        // The date to store, or null to leave it. A date shown on a screen has whole seconds, while the disk counts
        // fiftieths: the same second as the disk already has is not a change.
        private static DateTime? DateIn(IDictionary<string, object> given, DateTime? current)
        {
            if (!given.TryGetValue(DateKey, out object? value) || value is null or "")
            {
                return null;
            }

            DateTime date;
            if (value is DateTime exact)
            {
                date = exact;
            }
            else if (!DateTime.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out date))
            {
                throw new ArgumentException($"{DateKey} is not a date: {value}", nameof(given));
            }

            bool sameSecond = current.HasValue && date.Ticks == current.Value.Ticks - current.Value.Ticks % TimeSpan.TicksPerSecond;
            return sameSecond ? null : date;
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
