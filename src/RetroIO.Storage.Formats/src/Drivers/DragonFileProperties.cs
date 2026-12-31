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
using RetroIO.Storage.Formats.FileSystems;

namespace RetroIO.Storage.Formats.Drivers
{
    /// <summary>
    /// The file properties of the three file systems a Dragon or CoCo disk image can hold, shared by
    /// the DSK, VDK and DMK drivers.
    /// </summary>
    /// <remarks>
    /// What each directory entry holds beyond its name, size and dates:
    ///  - DragonDOS: the write-protect flag (bit 1 of the entry's flag byte).
    ///  - DECB: the file type (entry byte 11) and the ASCII flag (entry byte 12).
    ///  - OS-9 RBF: the attribute byte and the owner of the file descriptor.
    /// A machine-code file's load and start addresses are in the file's own first bytes on all
    /// three, so they travel with the data and are not properties.
    /// </remarks>
    public static class DragonFileProperties
    {
        /// <summary>
        /// The DragonDOS write-protect flag.
        /// </summary>
        public const string DragonDosWriteProtectedKey = "dragondos.write_protected";

        /// <summary>
        /// The DECB file type: 0 BASIC program, 1 BASIC data, 2 machine language, 3 text.
        /// </summary>
        public const string DecbFileTypeKey = "decb.file_type";

        /// <summary>
        /// The DECB ASCII flag: <c>true</c> for an ASCII file (FFh), <c>false</c> for binary (00h).
        /// </summary>
        public const string DecbAsciiKey = "decb.ascii";

        /// <summary>
        /// The OS-9 attribute byte, bit 7 (directory) left out.
        /// </summary>
        public const string Os9AttributesKey = "os9.attributes";

        /// <summary>
        /// The OS-9 owner's user number.
        /// </summary>
        public const string Os9OwnerKey = "os9.owner";

        /// <summary>
        /// The OS-9 attribute byte as the letters OS-9 listings show (read only; change the
        /// attributes number instead).
        /// </summary>
        public const string Os9AccessKey = "os9.access";

        /// <summary>
        /// What can be done with a disk, the same for all Dragon and Color Computer image types.
        /// </summary>
        /// <param name="fileSystem">
        /// The file system on it, or null when nothing is mounted.
        /// </param>
        /// <param name="canWrite">
        /// Whether the volume can be written.
        /// </param>
        /// <returns>
        /// The flags. Only OS-9 has folders, dates and access rights.
        /// </returns>
        internal static DriverCapabilities DiskCapabilities(IBlockFileSystem? fileSystem, bool canWrite)
        {
            DriverCapabilities caps = DriverCapabilities.Read | DriverCapabilities.ListDirectory | DriverCapabilities.FileTypes
                | DriverCapabilities.VolumeLabel | DriverCapabilities.BlockRead;
            if (Capabilities(fileSystem).SupportsExtendedAttributes)
            {
                caps |= DriverCapabilities.ExtendedAttributes;
            }

            if (canWrite)
            {
                caps |= DriverCapabilities.Write | DriverCapabilities.Delete | DriverCapabilities.Rename | DriverCapabilities.BlockWrite;
            }

            if (fileSystem is Os9RbfFileSystem)
            {
                caps |= DriverCapabilities.Subdirectories | DriverCapabilities.Timestamps | DriverCapabilities.Permissions;
                if (canWrite)
                {
                    caps |= DriverCapabilities.CreateDirectory | DriverCapabilities.DeleteDirectory | DriverCapabilities.RenameDirectory;
                }
            }

            return caps;
        }

        /// <summary>
        /// The file system of a disk that can hold folders.
        /// </summary>
        /// <param name="fileSystem">
        /// The file system on the disk.
        /// </param>
        /// <returns>
        /// The same file system.
        /// </returns>
        /// <exception cref="NotSupportedException">
        /// Thrown for a disk with one level of files.
        /// </exception>
        internal static IBlockFileSystem FoldersOf(IBlockFileSystem fileSystem)
        {
            return fileSystem is Os9RbfFileSystem
                ? fileSystem
                : throw new NotSupportedException("A " + fileSystem.FileSystemType + " disk has one level of files and cannot hold folders; an OS-9 disk can");
        }

        /// <summary>
        /// Gets the property keys of a mounted file system.
        /// </summary>
        /// <param name="fileSystem">
        /// The mounted file system, or <c>null</c>.
        /// </param>
        /// <returns>
        /// The capabilities; none before a mount.
        /// </returns>
        public static FileSystemCapabilities Capabilities(IBlockFileSystem? fileSystem)
        {
            string[] keys = fileSystem switch
            {
                Os9RbfFileSystem => new[] { Os9AttributesKey, Os9OwnerKey, Os9AccessKey },
                DecbFileSystem => new[] { DecbFileTypeKey, DecbAsciiKey },
                DragonDosFileSystem => new[] { DragonDosWriteProtectedKey },
                _ => Array.Empty<string>(),
            };
            OptionDescription[] descriptions = fileSystem switch
            {
                Os9RbfFileSystem => new[] { Os9AttributesDescription, Os9OwnerDescription, Os9AccessDescription },
                DecbFileSystem => new[] { DecbFileTypeDescription, DecbAsciiDescription },
                DragonDosFileSystem => new[] { DragonDosWriteProtectedDescription },
                _ => Array.Empty<OptionDescription>(),
            };
            return new FileSystemCapabilities
            {
                SupportsExtendedAttributes = keys.Length > 0,
                SupportedPropertyKeys = keys,
                WritablePropertyKeys = Writable(keys),
                PropertyDescriptions = descriptions,
            };
        }

        /// <summary>
        /// Changes a file's properties in place, in its directory entry or file descriptor.
        /// </summary>
        /// <remarks>
        /// The OS-9 attributes and owner are rewritten in the file descriptor, and the DragonDOS
        /// protect flag in the directory entry. The DECB type and ASCII flag are described as not
        /// changeable: the DECB file system has no call that rewrites them without writing the file
        /// again, so the check refuses them.
        /// </remarks>
        /// <param name="fileSystem">
        /// The mounted file system.
        /// </param>
        /// <param name="path">
        /// The file's path.
        /// </param>
        /// <param name="changes">
        /// The new values by key; a key not given keeps its value.
        /// </param>
        /// <exception cref="FileNotFoundException">
        /// Thrown when there is no such file.
        /// </exception>
        public static void Set(IBlockFileSystem fileSystem, string path, IReadOnlyDictionary<string, object> changes)
        {
            ExtendedAttributeValues.CheckChanges(Capabilities(fileSystem), changes);
            if (fileSystem.GetMetadata(path) == null)
            {
                throw new FileNotFoundException("File not found: " + path);
            }

            Dictionary<string, object> given = new Dictionary<string, object>(StringComparer.Ordinal);
            using (IEnumerator<KeyValuePair<string, object>> e = changes.GetEnumerator())
            {
                while (e.MoveNext())
                {
                    given[e.Current.Key] = e.Current.Value;
                }
            }

            switch (fileSystem)
            {
                case Os9RbfFileSystem os9:
                    os9.GetDescriptorFields(path, out byte attributes, out ushort owner);
                    long a = ExtendedAttributeValues.TryGetLong(given, Os9AttributesKey, out long na) ? na : attributes & 0x7F;
                    long o = ExtendedAttributeValues.TryGetLong(given, Os9OwnerKey, out long no) ? no : owner;
                    os9.SetDescriptorFields(path, (byte)a, (ushort)o);
                    return;
                case DragonDosFileSystem dragonDos:
                    if (ExtendedAttributeValues.TryGetBool(given, DragonDosWriteProtectedKey, out bool protect))
                    {
                        dragonDos.SetWriteProtected(path, protect);
                    }

                    return;
                default:
                    return;
            }
        }

        // The descriptions. OS-9 attribute bits are from the RBF file descriptor (FD.ATT: bit 0 read,
        // 1 write, 2 execute, 3 public read, 4 public write, 5 public execute, 6 single user); DECB
        // types from the Disk Extended Color BASIC directory entry (byte 11: 0 BASIC, 1 data,
        // 2 machine code, 3 text editor; byte 12: 00h binary, FFh ASCII).
        private static readonly OptionDescription Os9AttributesDescription = new OptionDescription
        {
            Id = Os9AttributesKey,
            Label = "Attributes",
            Description = "The OS-9 attribute byte of the file descriptor: bit 0 read, 1 write, 2 execute, 3 public read, 4 public write, 5 public execute, 6 single user.",
            Kind = OptionKind.Number,
            Minimum = 0,
            Maximum = 127,
        };

        // The letters are the form the file system already gives in its listings: directory,
        // sharable, then public execute, write, read and owner execute, write, read, a dash for a
        // clear bit. The number stays the one to change.
        private static readonly OptionDescription Os9AccessDescription = new OptionDescription
        {
            Id = Os9AccessKey,
            Label = "Access",
            Description = "The attribute byte as OS-9 listings show it: d directory, s sharable, then e w r for everyone and e w r for the owner; a dash where the bit is clear. Change the Attributes number to change it.",
            Kind = OptionKind.Text,
            CanChange = false,
            ReadableFormOf = Os9AttributesKey,
        };

        // Every key but the readable letters, which a write never takes.
        private static string[] Writable(string[] keys)
        {
            int n = 0;
            for (int i = 0; i < keys.Length; i++)
            {
                if (keys[i] != Os9AccessKey)
                {
                    n++;
                }
            }

            string[] w = new string[n];
            n = 0;
            for (int i = 0; i < keys.Length; i++)
            {
                if (keys[i] != Os9AccessKey)
                {
                    w[n++] = keys[i];
                }
            }

            return w;
        }

        private static readonly OptionDescription Os9OwnerDescription = new OptionDescription
        {
            Id = Os9OwnerKey,
            Label = "Owner",
            Description = "The OS-9 user number of the file's owner, from the file descriptor.",
            Kind = OptionKind.Number,
            Minimum = 0,
            Maximum = 65535,
        };

        private static readonly OptionDescription DecbFileTypeDescription = new OptionDescription
        {
            Id = DecbFileTypeKey,
            Label = "File type",
            Description = "The DECB file type in the directory entry. Given when a file is written; not changed in place.",
            Kind = OptionKind.Choice,
            Default = "2",
            Choices = new[] { "0", "1", "2", "3" },
            ChoiceLabels = new[] { "BASIC program", "BASIC data", "Machine code", "Text editor source" },
            CanChange = false,
        };

        private static readonly OptionDescription DecbAsciiDescription = new OptionDescription
        {
            Id = DecbAsciiKey,
            Label = "ASCII",
            Description = "The DECB ASCII flag: the file is plain text rather than tokenised or binary. Given when a file is written; not changed in place.",
            Kind = OptionKind.Flag,
            Default = "false",
            CanChange = false,
        };

        private static readonly OptionDescription DragonDosWriteProtectedDescription = new OptionDescription
        {
            Id = DragonDosWriteProtectedKey,
            Label = "Protected",
            Description = "The DragonDOS protect flag in the directory entry: the file cannot be overwritten or killed.",
            Kind = OptionKind.Flag,
            Default = "false",
        };

        /// <summary>
        /// Gets the properties of one file.
        /// </summary>
        /// <param name="fileSystem">
        /// The mounted file system.
        /// </param>
        /// <param name="path">
        /// The file's path.
        /// </param>
        /// <returns>
        /// The properties, or <c>null</c> when there is no such file.
        /// </returns>
        public static IDictionary<string, object>? Get(IBlockFileSystem fileSystem, string path)
        {
            if (fileSystem.GetMetadata(path) == null)
            {
                return null;
            }

            switch (fileSystem)
            {
                case Os9RbfFileSystem os9:
                    os9.GetDescriptorFields(path, out byte attributes, out ushort owner);
                    return new Dictionary<string, object>
                    {
                        { Os9AttributesKey, attributes & 0x7F },
                        { Os9OwnerKey, (int)owner },
                        { Os9AccessKey, Os9RbfFileSystem.FormatAttributes(attributes) },
                    };
                case DecbFileSystem decb:
                    decb.GetFileType(path, out byte fileType, out byte ascii);
                    return new Dictionary<string, object>
                    {
                        { DecbFileTypeKey, (int)fileType },
                        { DecbAsciiKey, ascii == 0xFF },
                    };
                case DragonDosFileSystem dragonDos:
                    return new Dictionary<string, object>
                    {
                        { DragonDosWriteProtectedKey, dragonDos.IsWriteProtected(path) },
                    };
                default:
                    return new Dictionary<string, object>();
            }
        }

        /// <summary>
        /// Writes a file and applies its properties.
        /// </summary>
        /// <param name="fileSystem">
        /// The mounted file system.
        /// </param>
        /// <param name="path">
        /// The file's path.
        /// </param>
        /// <param name="data">
        /// The file's bytes.
        /// </param>
        /// <param name="propertyBag">
        /// The properties; a missing one keeps what a plain write gives.
        /// </param>
        /// <exception cref="ArgumentException">
        /// Thrown when a value is out of range.
        /// </exception>
        public static void Write(IBlockFileSystem fileSystem, string path, byte[] data, IDictionary<string, object> propertyBag)
        {
            switch (fileSystem)
            {
                case DecbFileSystem decb:
                    if (ExtendedAttributeValues.TryGetLong(propertyBag, DecbFileTypeKey, out long fileType))
                    {
                        if (fileType < 0 || fileType > 3)
                        {
                            throw new ArgumentException(DecbFileTypeKey + " is 0 to 3, not " + fileType, nameof(propertyBag));
                        }

                        ExtendedAttributeValues.TryGetBool(propertyBag, DecbAsciiKey, out bool ascii);
                        decb.WriteFile(path, data, (byte)fileType, ascii ? (byte)0xFF : (byte)0x00);
                        return;
                    }

                    decb.WriteFile(path, data);
                    return;
                case DragonDosFileSystem dragonDos:
                    dragonDos.WriteFile(path, data);
                    if (ExtendedAttributeValues.TryGetBool(propertyBag, DragonDosWriteProtectedKey, out bool protect) && protect)
                    {
                        dragonDos.SetWriteProtected(path, true);
                    }

                    return;
                case Os9RbfFileSystem os9:
                    os9.WriteFile(path, data);
                    os9.GetDescriptorFields(path, out byte attributes, out ushort owner);
                    long newAttributes = attributes;
                    long newOwner = owner;
                    bool hasAttributes = ExtendedAttributeValues.TryGetLong(propertyBag, Os9AttributesKey, out long a);
                    bool hasOwner = ExtendedAttributeValues.TryGetLong(propertyBag, Os9OwnerKey, out long o);
                    if (hasAttributes)
                    {
                        if (a < 0 || a > 0x7F)
                        {
                            throw new ArgumentException(Os9AttributesKey + " is 0 to 127, not " + a, nameof(propertyBag));
                        }

                        newAttributes = a;
                    }

                    if (hasOwner)
                    {
                        if (o < 0 || o > 0xFFFF)
                        {
                            throw new ArgumentException(Os9OwnerKey + " is 0 to 65535, not " + o, nameof(propertyBag));
                        }

                        newOwner = o;
                    }

                    if (hasAttributes || hasOwner)
                    {
                        os9.SetDescriptorFields(path, (byte)newAttributes, (ushort)newOwner);
                    }

                    return;
                default:
                    throw new IOException("This disk's file system cannot be written.");
            }
        }
    }
}
