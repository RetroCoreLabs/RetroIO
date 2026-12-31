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
using RetroIO.Storage.Formats.FileSystems;

namespace RetroIO.Storage.Formats.Drivers
{
    /// <summary>
    /// The file properties of a CBM DOS file system, shared by the driver of the Commodore floppies and the one
    /// of the CMD hard disk. The keys are the constants of <see cref="CommodoreDiskDriver"/>.
    /// </summary>
    internal static class CommodoreFileProperties
    {
        // The properties. The type's choices are the four a file can be given (CBM DOS 2.6:
        // DEL, SEQ, PRG, USR). A REL file reads as such and can be written with its record length, but no
        // file is changed to or from REL in place, because that type has side sectors.
        private static readonly OptionDescription[] PropertyDescriptionList =
        {
            new OptionDescription
            {
                Id = CommodoreDiskDriver.FileTypeKey,
                Label = "File type",
                Description = "The type in the directory entry, shown after the name in a listing. Changing it rewrites only the directory entry.",
                Kind = OptionKind.Choice,
                Default = "PRG",
                Choices = new[] { "DEL", "SEQ", "PRG", "USR" },
                ChoiceLabels = new[] { "DEL (deleted)", "SEQ (sequential data)", "PRG (program)", "USR (user)" },
            },
            new OptionDescription
            {
                Id = CommodoreDiskDriver.LockedKey,
                Label = "Locked",
                Description = "Bit 6 of the type byte: a locked file cannot be scratched, and the listing shows it with a less-than sign after the type.",
                Kind = OptionKind.Flag,
                Default = "false",
            },
            new OptionDescription
            {
                Id = CommodoreDiskDriver.GeosKey,
                Label = "GEOS file",
                Description = "The file belongs to GEOS and has an info block with its icon. It is copied out as one .CVT file, and a .CVT file copied in becomes a GEOS file again.",
                Kind = OptionKind.Flag,
                Default = "false",
                CanChange = false,
            },
            new OptionDescription
            {
                Id = CommodoreDiskDriver.RecordLengthKey,
                Label = "Record length",
                Description = "The number of bytes in each record of a relative (REL) file, 1 to 254; 0 for any other file.",
                Kind = OptionKind.Number,
                Minimum = 0,
                Maximum = CbmDosFileSystem.LongestRecord,
                Default = "0",
                CanChange = false,
            },
        };

        internal static FileSystemCapabilities Capabilities()
        {
            return new FileSystemCapabilities
            {
                SupportsExtendedAttributes = true,
                SupportedPropertyKeys = new[] { CommodoreDiskDriver.FileTypeKey, CommodoreDiskDriver.LockedKey, CommodoreDiskDriver.GeosKey, CommodoreDiskDriver.RecordLengthKey },
                WritablePropertyKeys = new[] { CommodoreDiskDriver.FileTypeKey, CommodoreDiskDriver.LockedKey, CommodoreDiskDriver.RecordLengthKey },
                PropertyDescriptions = PropertyDescriptionList,
            };
        }

        internal static IDictionary<string, object>? Read(FileMetadata? metadata)
        {
            if (metadata == null)
            {
                return null;
            }

            return new Dictionary<string, object>
            {
                { CommodoreDiskDriver.FileTypeKey, metadata.FileType ?? string.Empty },
                { CommodoreDiskDriver.LockedKey, (metadata.Attributes ?? string.Empty).Contains('L') },
                { CommodoreDiskDriver.GeosKey, metadata.GetProperty<bool>("Geos") },
                { CommodoreDiskDriver.RecordLengthKey, metadata.GetProperty<int>("RecordLength") },
            };
        }

        internal static void Change(CbmDosFileSystem disk, string path, IReadOnlyDictionary<string, object> changes)
        {
            ExtendedAttributeValues.CheckChanges(Capabilities(), changes);
            IDictionary<string, object> current = Read(disk.GetMetadata(path)) ?? throw new FileNotFoundException("File not found: " + path);
            Dictionary<string, object> merged = new Dictionary<string, object>(current, StringComparer.Ordinal);
            using IEnumerator<KeyValuePair<string, object>> e = changes.GetEnumerator();
            while (e.MoveNext())
            {
                merged[e.Current.Key] = e.Current.Value;
            }

            ExtendedAttributeValues.TryGetString(merged, CommodoreDiskDriver.FileTypeKey, out string type);
            ExtendedAttributeValues.TryGetBool(merged, CommodoreDiskDriver.LockedKey, out bool locked);
            disk.SetFileType(path, type, locked);
        }

        internal static void Write(CbmDosFileSystem disk, string path, byte[] data, IDictionary<string, object> propertyBag)
        {
            bool hasType = ExtendedAttributeValues.TryGetString(propertyBag, CommodoreDiskDriver.FileTypeKey, out string type);
            bool hasLocked = ExtendedAttributeValues.TryGetBool(propertyBag, CommodoreDiskDriver.LockedKey, out bool locked);
            bool relative = hasType && type == "REL";
            if (hasType && !relative && type != "DEL" && type != "SEQ" && type != "PRG" && type != "USR")
            {
                throw new ArgumentException("A written file can be DEL, SEQ, PRG, USR or REL, not " + type, nameof(propertyBag));
            }

            byte recordLength = relative ? RecordLengthOf(propertyBag) : (byte)0;

            bool plain = ExtendedAttributeValues.TryGetBool(propertyBag, CommodoreDiskDriver.GeosKey, out bool geos) && !geos;
            disk.StoreFile(path, data, unpackGeos: !plain && !relative, recordLength);
            if (!hasType && !hasLocked)
            {
                return;
            }

            // What was not asked for stays as the write made it.
            FileMetadata written = disk.GetMetadata(path) ?? throw new FileNotFoundException("File not found: " + path);
            disk.SetFileType(path, hasType ? type : written.FileType ?? "PRG", hasLocked ? locked : written.Attributes == "L");
        }

        // The value is a number, or its text when it comes from a .xat file.
        private static byte RecordLengthOf(IDictionary<string, object> propertyBag)
        {
            if (!propertyBag.TryGetValue(CommodoreDiskDriver.RecordLengthKey, out object? value)
                || !byte.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.None, CultureInfo.InvariantCulture, out byte length)
                || length < 1 || length > CbmDosFileSystem.LongestRecord)
            {
                throw new ArgumentException("A REL file needs " + CommodoreDiskDriver.RecordLengthKey + " from 1 to " + CbmDosFileSystem.LongestRecord, nameof(propertyBag));
            }

            return length;
        }
    }
}
