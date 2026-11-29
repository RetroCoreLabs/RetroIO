//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Collections.Generic;

namespace RetroIO.Storage.Core
{
    /// <summary>
    /// Optional interface for filesystem drivers that support extended attributes/metadata.
    /// Only filesystems with advanced metadata (like NDFS) need to implement this.
    /// Standard filesystems (D64, T64, FAT, etc.) do not need to implement this interface.
    /// </summary>
    /// <remarks>
    /// This interface enables .xat (Extended Attribute) sidecar file support for preserving
    /// metadata when copying files between different filesystem types.
    ///
    /// Usage pattern:
    ///   if (driver is IExtendedAttributeSupport xatDriver)
    ///   {
    ///       var props = xatDriver.GetFileProperties(path);
    ///   }
    /// </remarks>
    public interface IExtendedAttributeSupport
    {
        /// <summary>
        /// Gets the filesystem capabilities (extended attribute support, property keys).
        /// </summary>
        /// <returns>
        /// Filesystem capabilities
        /// </returns>
        FileSystemCapabilities GetCapabilities();

        /// <summary>
        /// Gets file properties/metadata without reading file contents.
        /// Returns null if file doesn't exist.
        /// </summary>
        /// <param name="path">
        /// Filesystem path
        /// </param>
        /// <returns>
        /// Property bag containing file metadata, or null
        /// </returns>
        IDictionary<string, object>? GetFileProperties(string path);

        /// <summary>
        /// Writes a file with extended properties/metadata.
        /// </summary>
        /// <param name="path">
        /// Filesystem path
        /// </param>
        /// <param name="data">
        /// File data
        /// </param>
        /// <param name="propertyBag">
        /// Extended properties to apply
        /// </param>
        /// <exception cref="System.UnauthorizedAccessException">
        /// Thrown when filesystem is read-only
        /// </exception>
        void WriteFileWithProperties(string path, byte[] data, IDictionary<string, object> propertyBag);

        /// <summary>
        /// Reads a file with its extended properties/metadata.
        /// </summary>
        /// <param name="path">
        /// Filesystem path
        /// </param>
        /// <param name="propertyBag">
        /// Output parameter to receive file properties
        /// </param>
        /// <returns>
        /// File contents as byte array
        /// </returns>
        /// <exception cref="System.IO.FileNotFoundException">
        /// Thrown when file does not exist
        /// </exception>
        byte[] ReadFileWithProperties(string path, IDictionary<string, object> propertyBag);

        /// <summary>
        /// Changes properties of a file in place, without writing its contents again.
        /// </summary>
        /// <remarks>
        /// The one general way to change a property, for every driver. Only keys whose description
        /// says <see cref="OptionDescription.CanChange"/> are taken; a value may be given as text,
        /// in the form <see cref="OptionDescription.ToText"/> gives. Keys not given are left as they
        /// are. Nothing is changed when any key or value is refused.
        /// </remarks>
        /// <param name="path">
        /// Filesystem path.
        /// </param>
        /// <param name="changes">
        /// The new values by property key.
        /// </param>
        /// <exception cref="System.IO.FileNotFoundException">
        /// Thrown when the file does not exist.
        /// </exception>
        /// <exception cref="System.NotSupportedException">
        /// Thrown when a key cannot be changed in place, naming the key.
        /// </exception>
        /// <exception cref="System.ArgumentException">
        /// Thrown when a value is not allowed, with the message its description's check gives.
        /// </exception>
        /// <exception cref="System.UnauthorizedAccessException">
        /// Thrown when the filesystem is mounted read-only.
        /// </exception>
        void SetFileProperties(string path, IReadOnlyDictionary<string, object> changes);
    }
}
