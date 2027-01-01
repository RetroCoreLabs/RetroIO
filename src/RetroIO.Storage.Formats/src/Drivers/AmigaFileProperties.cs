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
    /// The properties of files on an Amiga disk, the same for floppies and hard disks.
    /// </summary>
    internal static class AmigaFileProperties
    {
        // The flags in the order of bits 0 to 7 of the protection long. The first four are stored the other way
        // round: the bit is set when the action is not allowed (ADF FAQ 4.3).
        private static readonly string[] FlagKeys = { AmigaFloppyDriver.DeleteKey, AmigaFloppyDriver.ExecuteKey, AmigaFloppyDriver.WriteKey, AmigaFloppyDriver.ReadKey, AmigaFloppyDriver.ArchiveKey, AmigaFloppyDriver.PureKey, AmigaFloppyDriver.ScriptKey, AmigaFloppyDriver.HoldKey };
        private const int InvertedFlags = 4;

        /// <summary>
        /// The names under which a listing carries the protection bits and the note of a file.
        /// </summary>
        internal const string ProtectionEntry = "Protection";
        internal const string CommentEntry = "Comment";

        private static readonly OptionDescription[] PropertyDescriptionList =
        {
            new OptionDescription { Id = AmigaFloppyDriver.CommentKey, Label = "Comment", Description = "The note the FileNote command puts on a file.", Kind = OptionKind.Text, MaxLength = AmigaDosFileSystem.LongestComment },
            new OptionDescription { Id = AmigaFloppyDriver.DateKey, Label = "Changed", Description = "When the file was last changed, by the clock of the Amiga.", Kind = OptionKind.Date },
            Flag(AmigaFloppyDriver.ReadKey, "Can be read", "The r bit.", "true"),
            Flag(AmigaFloppyDriver.WriteKey, "Can be written", "The w bit.", "true"),
            Flag(AmigaFloppyDriver.ExecuteKey, "Can be run", "The e bit.", "true"),
            Flag(AmigaFloppyDriver.DeleteKey, "Can be deleted", "The d bit.", "true"),
            Flag(AmigaFloppyDriver.ArchiveKey, "Backed up", "The a bit: set by a backup program, and cleared when the file is changed.", "false"),
            Flag(AmigaFloppyDriver.PureKey, "Pure", "The p bit: the program can be kept in memory and used by several tasks at once.", "false"),
            Flag(AmigaFloppyDriver.ScriptKey, "Script", "The s bit: the file is a list of commands that can be run by its name.", "false"),
            Flag(AmigaFloppyDriver.HoldKey, "Hold", "The h bit: a pure program stays in memory after it was run.", "false"),
            new OptionDescription { Id = AmigaFloppyDriver.OtherProtectionKey, Label = "Other protection bits", Description = "Bits 8 to 31 of the protection as one number: what the group and other users may do. 0 on a normal Amiga.", Kind = OptionKind.Number, Minimum = 0, Maximum = 0xFFFFFF, Default = "0" },
            new OptionDescription { Id = AmigaFloppyDriver.UserKey, Label = "User number", Description = "The owner of the file on a multi-user system. 0 on a normal Amiga.", Kind = OptionKind.Number, Minimum = 0, Maximum = 0xFFFF, Default = "0" },
            new OptionDescription { Id = AmigaFloppyDriver.GroupKey, Label = "Group number", Description = "The group of the file on a multi-user system. 0 on a normal Amiga.", Kind = OptionKind.Number, Minimum = 0, Maximum = 0xFFFF, Default = "0" },
        };

        private static OptionDescription Flag(string id, string label, string description, string normal)
        {
            return new OptionDescription { Id = id, Label = label, Description = description, Kind = OptionKind.Flag, Default = normal };
        }

        internal static FileSystemCapabilities Capabilities()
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

                // AmigaDOS refuses only / and : in a name (AmigaDosFileSystem.CheckName does the same).
                BackslashInNames = true,
            };
        }

        // An archive has no user and group and only the first eight protection bits. It is not changed, so nothing is writable.
        internal static FileSystemCapabilities ArchiveCapabilities()
        {
            List<string> keys = new List<string>();
            List<OptionDescription> descriptions = new List<OptionDescription>();
            for (int i = 0; i < PropertyDescriptionList.Length; i++)
            {
                if (IsInArchive(PropertyDescriptionList[i].Id))
                {
                    keys.Add(PropertyDescriptionList[i].Id);
                    descriptions.Add(PropertyDescriptionList[i]);
                }
            }

            FileSystemCapabilities capabilities = ExtendedAttributeValues.ReadOnly(keys.ToArray(), descriptions.ToArray());
            capabilities.BackslashInNames = true;
            return capabilities;
        }

        private static bool IsInArchive(string key) => key is not (AmigaFloppyDriver.OtherProtectionKey or AmigaFloppyDriver.UserKey or AmigaFloppyDriver.GroupKey);

        internal static IDictionary<string, object>? ReadFromArchive(FileMetadata? metadata)
        {
            IDictionary<string, object>? properties = Read(metadata);
            if (properties == null)
            {
                return null;
            }

            for (int i = 0; i < PropertyDescriptionList.Length; i++)
            {
                if (!IsInArchive(PropertyDescriptionList[i].Id))
                {
                    properties.Remove(PropertyDescriptionList[i].Id);
                }
            }

            // A file that was not packed on an Amiga has no such bits.
            for (int i = 0; i < FlagKeys.Length && !metadata!.Properties.ContainsKey(ProtectionEntry); i++)
            {
                properties.Remove(FlagKeys[i]);
            }

            return properties;
        }

        internal static IDictionary<string, object>? Read(FileMetadata? metadata)
        {
            if (metadata == null)
            {
                return null;
            }

            uint protection = metadata.GetProperty<uint>(ProtectionEntry);
            uint owner = metadata.GetProperty<uint>("Owner");
            Dictionary<string, object> properties = new Dictionary<string, object>
            {
                { AmigaFloppyDriver.CommentKey, metadata.GetProperty<string>(CommentEntry) ?? string.Empty },
                { AmigaFloppyDriver.DateKey, metadata.ModifiedTime.HasValue ? metadata.ModifiedTime.Value : string.Empty },
                { AmigaFloppyDriver.OtherProtectionKey, (long)(protection >> 8) },
                { AmigaFloppyDriver.UserKey, (long)(owner >> 16) },
                { AmigaFloppyDriver.GroupKey, (long)(owner & 0xFFFF) },
            };
            for (int i = 0; i < FlagKeys.Length; i++)
            {
                properties[FlagKeys[i]] = ((protection & (1u << i)) != 0) != (i < InvertedFlags);
            }

            return properties;
        }

        internal static void Change(AmigaDosFileSystem files, string path, IReadOnlyDictionary<string, object> changes)
        {
            ExtendedAttributeValues.CheckChanges(Capabilities(), changes);
            Apply(files, path, new Dictionary<string, object>(changes, StringComparer.Ordinal), justWritten: false);
        }

        // Stores the properties that are given; the others stay. A file that was just written has the time of writing as its date.
        // Nobody was shown that one, so the date that is given is always stored, in the same second too.
        internal static void Apply(AmigaDosFileSystem files, string path, IDictionary<string, object> given, bool justWritten)
        {
            FileMetadata metadata = files.GetMetadata(path) ?? throw new FileNotFoundException("There is no such file: " + path);
            uint protection = metadata.GetProperty<uint>(ProtectionEntry);
            uint owner = metadata.GetProperty<uint>("Owner");
            for (int i = 0; i < FlagKeys.Length; i++)
            {
                if (ExtendedAttributeValues.TryGetBool(given, FlagKeys[i], out bool on))
                {
                    protection = on != (i < InvertedFlags) ? protection | (1u << i) : protection & ~(1u << i);
                }
            }

            protection = (protection & 0xFF) | (Number(given, AmigaFloppyDriver.OtherProtectionKey, protection >> 8, 0xFFFFFF) << 8);
            owner = (Number(given, AmigaFloppyDriver.UserKey, owner >> 16, 0xFFFF) << 16) | Number(given, AmigaFloppyDriver.GroupKey, owner & 0xFFFF, 0xFFFF);
            string? comment = ExtendedAttributeValues.TryGetString(given, AmigaFloppyDriver.CommentKey, out string text) ? text : null;
            files.SetAttributes(path, protection, owner, comment, DateIn(given, justWritten ? null : metadata.ModifiedTime));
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
            if (!given.TryGetValue(AmigaFloppyDriver.DateKey, out object? value) || value is null or "")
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
                throw new ArgumentException($"{AmigaFloppyDriver.DateKey} is not a date: {value}", nameof(given));
            }

            bool sameSecond = current.HasValue && date.Ticks == current.Value.Ticks - current.Value.Ticks % TimeSpan.TicksPerSecond;
            return sameSecond ? null : date;
        }
    }
}
