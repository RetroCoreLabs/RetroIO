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
    /// The properties of files in FAT, the same for the disks of a PC and of an Atari ST.
    /// </summary>
    internal static class FatFileProperties
    {
        // The four attributes of a FAT directory entry, byte 11 (Microsoft FAT specification:
        // ATTR_READ_ONLY 01h, ATTR_HIDDEN 02h, ATTR_SYSTEM 04h, ATTR_ARCHIVE 20h).
        private static readonly OptionDescription[] PropertyDescriptionList =
        {
            new OptionDescription
            {
                Id = PcFloppyDriver.ReadOnlyKey,
                Label = "Read-only",
                Description = "DOS refuses to change or delete the file.",
                Kind = OptionKind.Flag,
                Default = "false",
            },
            new OptionDescription
            {
                Id = PcFloppyDriver.HiddenKey,
                Label = "Hidden",
                Description = "DIR does not list the file.",
                Kind = OptionKind.Flag,
                Default = "false",
            },
            new OptionDescription
            {
                Id = PcFloppyDriver.SystemKey,
                Label = "System",
                Description = "A file of the operating system itself, such as IO.SYS; hidden from DIR like a hidden file.",
                Kind = OptionKind.Flag,
                Default = "false",
            },
            new OptionDescription
            {
                Id = PcFloppyDriver.ArchiveKey,
                Label = "Archive",
                Description = "Set by DOS whenever the file is written; cleared by a backup program once it has copied the file.",
                Kind = OptionKind.Flag,
                Default = "true",
            },
        };

        /// <summary>
        /// Says which properties a file has.
        /// </summary>
        /// <returns>
        /// The description.
        /// </returns>
        internal static FileSystemCapabilities Capabilities()
        {
            string[] keys = { PcFloppyDriver.ReadOnlyKey, PcFloppyDriver.HiddenKey, PcFloppyDriver.SystemKey, PcFloppyDriver.ArchiveKey };
            return new FileSystemCapabilities
            {
                SupportsExtendedAttributes = true,
                SupportedPropertyKeys = keys,
                WritablePropertyKeys = (string[])keys.Clone(),
                PropertyDescriptions = PropertyDescriptionList,
            };
        }

        /// <summary>
        /// Reads the properties of a file.
        /// </summary>
        /// <param name="files">
        /// The file system.
        /// </param>
        /// <param name="path">
        /// The file.
        /// </param>
        /// <returns>
        /// The properties, or null when there is no such file.
        /// </returns>
        internal static IDictionary<string, object>? Read(FatFileSystem files, string path)
        {
            byte attributes;
            try
            {
                attributes = files.GetFileAttributes(path);
            }
            catch (FileNotFoundException)
            {
                return null;
            }

            return new Dictionary<string, object>
            {
                { PcFloppyDriver.ReadOnlyKey, (attributes & 0x01) != 0 },
                { PcFloppyDriver.HiddenKey, (attributes & 0x02) != 0 },
                { PcFloppyDriver.SystemKey, (attributes & 0x04) != 0 },
                { PcFloppyDriver.ArchiveKey, (attributes & 0x20) != 0 },
            };
        }

        /// <summary>
        /// Changes the properties that are given and keeps the others.
        /// </summary>
        /// <param name="files">
        /// The file system.
        /// </param>
        /// <param name="path">
        /// The file.
        /// </param>
        /// <param name="changes">
        /// The new values.
        /// </param>
        internal static void Change(FatFileSystem files, string path, IReadOnlyDictionary<string, object> changes)
        {
            ExtendedAttributeValues.CheckChanges(Capabilities(), changes);
            Dictionary<string, object> given = new Dictionary<string, object>(StringComparer.Ordinal);
            using (IEnumerator<KeyValuePair<string, object>> e = changes.GetEnumerator())
            {
                while (e.MoveNext())
                {
                    given[e.Current.Key] = e.Current.Value;
                }
            }

            files.SetFileAttributes(path, With(given, files.GetFileAttributes(path)));
        }

        /// <summary>
        /// Writes a file with its properties. One that is not given gets its normal value: only the archive attribute is set.
        /// </summary>
        /// <param name="files">
        /// The file system.
        /// </param>
        /// <param name="path">
        /// The file.
        /// </param>
        /// <param name="data">
        /// The contents.
        /// </param>
        /// <param name="properties">
        /// The properties. Those of other file systems are left alone.
        /// </param>
        internal static void Write(FatFileSystem files, string path, byte[] data, IDictionary<string, object> properties)
        {
            byte attributes = With(properties, 0x20);
            files.WriteFile(path, data);
            files.SetFileAttributes(path, attributes);
        }

        private static byte With(IDictionary<string, object> given, int attributes)
        {
            attributes = Bit(given, PcFloppyDriver.ReadOnlyKey, attributes, 0x01);
            attributes = Bit(given, PcFloppyDriver.HiddenKey, attributes, 0x02);
            attributes = Bit(given, PcFloppyDriver.SystemKey, attributes, 0x04);
            return (byte)Bit(given, PcFloppyDriver.ArchiveKey, attributes, 0x20);
        }

        // One attribute bit: set or cleared when its key is given, kept when not.
        private static int Bit(IDictionary<string, object> given, string key, int attributes, int mask)
        {
            if (!ExtendedAttributeValues.TryGetBool(given, key, out bool on))
            {
                return attributes;
            }

            return on ? attributes | mask : attributes & ~mask;
        }
    }
}
