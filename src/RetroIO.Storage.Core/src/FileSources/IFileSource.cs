//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace RetroIO.Storage.Core.FileSources
{
    /// <summary>
    /// One open thing with files in it: a disk image, a local folder or a file server.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The one shape a program uses for all of them (see FILE-SOURCES.md in this package). It is one
    /// open image or connection, not a list of mounts; disposing it closes the image or the
    /// connection.
    /// </para>
    /// <para>
    /// Paths are separated by <c>/</c> inside the source, and <c>/</c> is its root. A source maps its
    /// own name rules (a SINTRAN <c>(USER)NAME:TYPE</c>, a CP/M user area) onto such paths.
    /// </para>
    /// <para>
    /// Every failure is a <see cref="FileSourceException"/>. What the source can do at all is in
    /// <see cref="Describe"/>; an operation it cannot do fails with
    /// <see cref="FileSourceError.NotSupported"/>.
    /// </para>
    /// </remarks>
    public interface IFileSource : IDisposable
    {
        /// <summary>
        /// Describes the source: its kind and name, what it can do, its sizes, its file properties
        /// and information about it.
        /// </summary>
        /// <returns>
        /// The description, as it is now (free space changes as files are written).
        /// </returns>
        FileSourceDescription Describe();

        /// <summary>
        /// Lists a folder.
        /// </summary>
        /// <param name="path">
        /// The folder.
        /// </param>
        /// <param name="cancellationToken">
        /// Stops the operation.
        /// </param>
        /// <returns>
        /// Its files and folders.
        /// </returns>
        Task<IReadOnlyList<FileMetadata>> ListAsync(string path, CancellationToken cancellationToken = default);

        /// <summary>
        /// Gets one file or folder.
        /// </summary>
        /// <param name="path">
        /// The file or folder.
        /// </param>
        /// <param name="cancellationToken">
        /// Stops the operation.
        /// </param>
        /// <returns>
        /// Its details, or null when it is not there. The top folder "/" is always there.
        /// </returns>
        Task<FileMetadata?> GetEntryAsync(string path, CancellationToken cancellationToken = default);

        /// <summary>
        /// Gets the properties of a file, by the keys in
        /// <see cref="FileSourceDescription.Properties"/>, as text.
        /// </summary>
        /// <param name="path">
        /// The file.
        /// </param>
        /// <param name="cancellationToken">
        /// Stops the operation.
        /// </param>
        /// <returns>
        /// The values in the form <see cref="OptionDescription.ToText"/> gives; empty for a source
        /// without properties.
        /// </returns>
        Task<IReadOnlyDictionary<string, string>> GetPropertiesAsync(string path, CancellationToken cancellationToken = default);

        /// <summary>
        /// Opens a file to read.
        /// </summary>
        /// <param name="path">
        /// The file.
        /// </param>
        /// <param name="cancellationToken">
        /// Stops the operation.
        /// </param>
        /// <returns>
        /// A stream the caller disposes.
        /// </returns>
        Task<Stream> OpenReadAsync(string path, CancellationToken cancellationToken = default);

        /// <summary>
        /// Creates or replaces a file.
        /// </summary>
        /// <param name="path">
        /// The file.
        /// </param>
        /// <param name="content">
        /// Its contents, read to the end.
        /// </param>
        /// <param name="properties">
        /// Properties to give it, by key and in text form, or null for none.
        /// </param>
        /// <param name="cancellationToken">
        /// Stops the operation.
        /// </param>
        /// <returns>
        /// A task that ends when the file is written.
        /// </returns>
        Task WriteAsync(string path, Stream content, IReadOnlyDictionary<string, string>? properties = null, CancellationToken cancellationToken = default);

        /// <summary>
        /// Deletes a file.
        /// </summary>
        /// <param name="path">
        /// The file.
        /// </param>
        /// <param name="cancellationToken">
        /// Stops the operation.
        /// </param>
        /// <returns>
        /// A task that ends when the file is deleted.
        /// </returns>
        Task DeleteAsync(string path, CancellationToken cancellationToken = default);

        /// <summary>
        /// Renames or moves a file inside the source.
        /// </summary>
        /// <param name="fromPath">
        /// The file.
        /// </param>
        /// <param name="toPath">
        /// Its new path.
        /// </param>
        /// <param name="cancellationToken">
        /// Stops the operation.
        /// </param>
        /// <returns>
        /// A task that ends when it is renamed.
        /// </returns>
        Task RenameAsync(string fromPath, string toPath, CancellationToken cancellationToken = default);

        /// <summary>
        /// Creates a folder.
        /// </summary>
        /// <param name="path">
        /// The folder.
        /// </param>
        /// <param name="cancellationToken">
        /// Stops the operation.
        /// </param>
        /// <returns>
        /// A task that ends when it is created.
        /// </returns>
        Task CreateFolderAsync(string path, CancellationToken cancellationToken = default);

        /// <summary>
        /// Deletes an empty folder.
        /// </summary>
        /// <param name="path">
        /// The folder.
        /// </param>
        /// <param name="cancellationToken">
        /// Stops the operation.
        /// </param>
        /// <returns>
        /// A task that ends when it is deleted.
        /// </returns>
        Task DeleteFolderAsync(string path, CancellationToken cancellationToken = default);

        /// <summary>
        /// Changes properties of a file in place, without writing its contents again: the one
        /// general way to change a property.
        /// </summary>
        /// <param name="path">
        /// The file.
        /// </param>
        /// <param name="changes">
        /// The new values by key, in text form; only keys described as changeable are taken.
        /// </param>
        /// <param name="cancellationToken">
        /// Stops the operation.
        /// </param>
        /// <returns>
        /// A task that ends when they are changed. Nothing is changed when any key or value is
        /// refused.
        /// </returns>
        Task SetPropertiesAsync(string path, IReadOnlyDictionary<string, string> changes, CancellationToken cancellationToken = default);
    }
}
