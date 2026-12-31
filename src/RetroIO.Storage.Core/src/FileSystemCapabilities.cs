//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

namespace RetroIO.Storage.Core
{
    /// <summary>
    /// Describes the capabilities of a filesystem implementation.
    /// Used to determine if extended attributes (.xat files) are needed during cross-filesystem operations.
    /// </summary>
    public class FileSystemCapabilities
    {
        /// <summary>
        /// Indicates if this filesystem supports extended attributes beyond basic file properties.
        /// Basic properties: FileName, FileSize, CreatedDate, ModifiedDate
        /// Extended properties: User permissions, quotas, file types, custom metadata
        /// </summary>
        public bool SupportsExtendedAttributes { get; set; }

        /// <summary>
        /// Gets or sets the keys <see cref="IExtendedAttributeSupport.GetFileProperties"/> gives for a
        /// file (for example <c>ndfs.access_bits</c>, <c>cbm.file_type</c>). Empty if
        /// <see cref="SupportsExtendedAttributes"/> is false.
        /// </summary>
        /// <remarks>
        /// These are the exact keys of the property bag, nothing else. A rule test checks that every
        /// key a driver's files carry is listed here and every key listed here occurs.
        /// </remarks>
        public string[] SupportedPropertyKeys { get; set; } = System.Array.Empty<string>();

        /// <summary>
        /// Gets or sets the keys <see cref="IExtendedAttributeSupport.WriteFileWithProperties"/>
        /// puts back on the disk; a subset of <see cref="SupportedPropertyKeys"/>.
        /// </summary>
        /// <remarks>
        /// A key that is read but not written back is a fact the disk decides itself (where the
        /// file starts, how many blocks it uses) or one the path already holds. A rule test writes a
        /// file with these keys and checks that each one reads back the same.
        /// </remarks>
        public string[] WritablePropertyKeys { get; set; } = System.Array.Empty<string>();

        /// <summary>
        /// Gets or sets the description of every key in <see cref="SupportedPropertyKeys"/>: label,
        /// meaning, kind, allowed values, limits, and whether
        /// <see cref="IExtendedAttributeSupport.SetFileProperties"/> can change it in place.
        /// </summary>
        /// <remarks>
        /// A program builds its property view and editor from these alone. A rule test checks that
        /// every supported key has exactly one description, and that every key described as
        /// changeable really changes in place.
        /// </remarks>
        public System.Collections.Generic.IReadOnlyList<OptionDescription> PropertyDescriptions { get; set; } = System.Array.Empty<OptionDescription>();

        /// <summary>
        /// Gets or sets the side-file key that says a file is kept on this source with even parity
        /// in bit 7 of every byte, and on a host without it; empty when the source has no such
        /// rule.
        /// </summary>
        /// <remarks>
        /// <para>
        /// For NDFS (SINTRAN III) this is <c>ndfs.parity</c>: SINTRAN stores text with even parity
        /// in bit 7. <see cref="FileSources.FileCopy"/> uses it: a copy off this source with
        /// <see cref="FileSources.FileCopyOptions.StripTextParity"/> takes the bit off a file whose
        /// every byte has even parity and writes this key as <c>true</c> in the side file; a copy
        /// onto this source of a file whose side file holds this key as <c>true</c> puts the bit
        /// back.
        /// </para>
        /// <para>
        /// It is not one of <see cref="SupportedPropertyKeys"/>: the disk keeps no such flag, the
        /// parity is in the bytes. No format is named in the copy code; the source declares it here.
        /// </para>
        /// </remarks>
        public string TextParityKey { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets a value indicating whether the keys are the host's own (flags and dates of a
        /// folder on this computer), while the properties of every other source are still kept in a
        /// side file (.xat) beside the file.
        /// </summary>
        /// <remarks>
        /// <para>
        /// A local folder shows and changes its own read-only and hidden flags and its dates, but it
        /// has no place for the properties of an NDFS or Commodore file, so a copy from such a source
        /// writes them into a side file and a copy back reads them from there, as before the host keys
        /// existed. <see cref="HoldsForeignProperties"/> is false for such a source.
        /// </para>
        /// </remarks>
        public bool HostPropertiesOnly { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether a backslash is an ordinary letter in the names of
        /// this file system, as on AmigaDOS, Unix and CP/M. False means it can only be a folder sign.
        /// </summary>
        /// <remarks>
        /// A program that cleans a path for a disk asks this before it turns <c>\</c> into <c>/</c>:
        /// <see cref="FileSources.FileSourceBase.NormalizePath(string?, bool)"/> takes the answer.
        /// </remarks>
        public bool BackslashInNames { get; set; }

        /// <summary>
        /// Gets a value indicating whether the source keeps the properties of other sources on its
        /// files itself, so no side file is needed: it has property keys and they are not
        /// <see cref="HostPropertiesOnly"/>.
        /// </summary>
        public bool HoldsForeignProperties => SupportsExtendedAttributes && SupportedPropertyKeys.Length > 0 && !HostPropertiesOnly;

        /// <summary>
        /// Gives the description of one property key.
        /// </summary>
        /// <param name="propertyKey">
        /// The key.
        /// </param>
        /// <returns>
        /// The description, or null when the key has none.
        /// </returns>
        public OptionDescription? Describe(string propertyKey)
        {
            for (int i = 0; i < PropertyDescriptions.Count; i++)
            {
                if (PropertyDescriptions[i].Id == propertyKey)
                {
                    return PropertyDescriptions[i];
                }
            }

            return null;
        }

        /// <summary>
        /// Gets a default capabilities instance for filesystems without extended attributes.
        /// </summary>
        public static FileSystemCapabilities Basic => new FileSystemCapabilities
        {
            SupportsExtendedAttributes = false,
            SupportedPropertyKeys = System.Array.Empty<string>()
        };

        /// <summary>
        /// Checks if a specific property key is supported by this filesystem.
        /// </summary>
        public bool SupportsProperty(string propertyKey)
        {
            if (!SupportsExtendedAttributes)
                return false;

            for (int i = 0; i < SupportedPropertyKeys.Length; i++)
            {
                if (string.Equals(SupportedPropertyKeys[i], propertyKey, System.StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }
    }
}
