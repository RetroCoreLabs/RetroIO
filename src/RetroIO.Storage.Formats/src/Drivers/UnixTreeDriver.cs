//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Collections.Generic;
using System.IO;
using System.Text;
using RetroIO.Storage.Core;
using RetroIO.Storage.Formats.FileSystems;

namespace RetroIO.Storage.Formats.Drivers
{
    /// <summary>
    /// What the read-only drivers for Unix disks and archives share: the Unix properties of the files.
    /// </summary>
    public abstract class UnixTreeDriver : ReadOnlyTreeDriver, IExtendedAttributeSupport, IPropertyTextForm
    {
        private protected UnixTreeDriver()
        {
        }

        /// <inheritdoc/>
        public override DriverCapabilities Capabilities =>
            DriverCapabilities.Read
            | DriverCapabilities.ListDirectory
            | DriverCapabilities.Subdirectories
            | DriverCapabilities.Permissions
            | DriverCapabilities.Timestamps
            | DriverCapabilities.ExtendedAttributes
            | DriverCapabilities.CaseSensitive
            | DriverCapabilities.SymbolicLinks
            | DriverCapabilities.HardLinks;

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
        private protected override FileMetadata Describe(TreeNode node, string name, string path)
        {
            FileMetadata metadata = base.Describe(node, name, path);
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

        // A damaged link is shown without the place it points to, so the rest of its folder can be seen.
        private static string? TargetOf(TreeNode link)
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
    }
}
