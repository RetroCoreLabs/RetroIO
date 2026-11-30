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
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;

namespace RetroIO.Storage.Azure
{
    /// <summary>
    /// One Azure Blob Storage container as an <see cref="IFileSource"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A blob container has no real folders: a "folder" is the part of blob names before a slash,
    /// and it is there while a blob inside it is. So making or deleting a folder is refused
    /// (<see cref="FileSourceError.NotSupported"/>); a folder appears when a file is written into it.
    /// </para>
    /// <para>
    /// Rename is refused too: Blob Storage has no rename, only copy then delete, which is not one
    /// step and can leave both names behind.
    /// </para>
    /// </remarks>
    public sealed class AzureBlobFileSource : FileSourceBase, IFileSource
    {
        /// <summary>
        /// The name of the empty blob that keeps an empty folder.
        /// </summary>
        public const string FolderMarker = ".keep";

        private readonly BlobContainerClient _container;
        private readonly bool _readOnly;

        /// <summary>
        /// Initializes a new instance of the <see cref="AzureBlobFileSource"/> class.
        /// </summary>
        /// <param name="container">
        /// The container.
        /// </param>
        /// <param name="readOnly">
        /// True to refuse every change.
        /// </param>
        public AzureBlobFileSource(BlobContainerClient container, bool readOnly)
        {
            _container = container ?? throw new ArgumentNullException(nameof(container));
            _readOnly = readOnly;
        }

        /// <summary>
        /// Opens a container and checks that it is there.
        /// </summary>
        /// <param name="connectionString">
        /// The storage account's connection string.
        /// </param>
        /// <param name="containerName">
        /// The container.
        /// </param>
        /// <param name="readOnly">
        /// True to refuse every change.
        /// </param>
        /// <param name="cancellationToken">
        /// Stops the operation.
        /// </param>
        /// <returns>
        /// The source.
        /// </returns>
        /// <exception cref="FileSourceException">
        /// Thrown when the connection string is not valid, the container is not there, or the
        /// account refuses access.
        /// </exception>
        public static async Task<AzureBlobFileSource> OpenAsync(string connectionString, string containerName, bool readOnly, CancellationToken cancellationToken = default)
        {
            BlobContainerClient container;
            try
            {
                container = new BlobContainerClient(connectionString, containerName);
            }
            catch (Exception e) when (e is FormatException || e is ArgumentException)
            {
                throw new FileSourceException(FileSourceError.InvalidValue, "/", "The connection string is not valid: " + e.Message, null, e);
            }

            bool there;
            try
            {
                there = (await container.ExistsAsync(cancellationToken).ConfigureAwait(false)).Value;
            }
            catch (RequestFailedException e)
            {
                throw Failure(e, "/");
            }

            if (!there)
            {
                throw new FileSourceException(FileSourceError.NotFound, "/", "The container " + containerName + " is not there.");
            }

            return new AzureBlobFileSource(container, readOnly);
        }

        /// <inheritdoc/>
        public FileSourceDescription Describe()
        {
            DriverCapabilities abilities = DriverCapabilities.Read | DriverCapabilities.ListDirectory | DriverCapabilities.Subdirectories;
            if (!_readOnly)
            {
                abilities |= DriverCapabilities.Write | DriverCapabilities.Delete
                    | DriverCapabilities.CreateDirectory | DriverCapabilities.DeleteDirectory;
            }

            return new FileSourceDescription { Kind = "azure", Name = _container.Name, IsReadOnly = _readOnly, Abilities = abilities };
        }

        /// <inheritdoc/>
        public async Task<IReadOnlyList<FileMetadata>> ListAsync(string path, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            string prefix = p == "/" ? string.Empty : p.Substring(1) + "/";
            List<FileMetadata> list = new List<FileMetadata>();
            bool marker = false;
            try
            {
                IAsyncEnumerator<BlobHierarchyItem> items = _container.GetBlobsByHierarchyAsync(delimiter: "/", prefix: prefix, cancellationToken: cancellationToken).GetAsyncEnumerator(cancellationToken);
                try
                {
                    while (await items.MoveNextAsync().ConfigureAwait(false))
                    {
                        BlobHierarchyItem item = items.Current;
                        if (item.IsPrefix)
                        {
                            string name = item.Prefix.Substring(prefix.Length).TrimEnd('/');
                            list.Add(new FileMetadata { Name = name, Path = "/" + prefix + name, IsDirectory = true });
                        }
                        else
                        {
                            string name = item.Blob.Name.Substring(prefix.Length);

                            // The marker of a folder made empty is never shown; it only says the folder is there.
                            if (name == FolderMarker)
                            {
                                marker = true;
                                continue;
                            }

                            list.Add(new FileMetadata
                            {
                                Name = name,
                                Path = "/" + item.Blob.Name,
                                Size = item.Blob.Properties.ContentLength ?? 0,
                                CreatedTime = item.Blob.Properties.CreatedOn?.LocalDateTime,
                                ModifiedTime = item.Blob.Properties.LastModified?.LocalDateTime,
                            });
                        }
                    }
                }
                finally
                {
                    await items.DisposeAsync().ConfigureAwait(false);
                }
            }
            catch (RequestFailedException e)
            {
                throw Failure(e, p);
            }

            // A folder exists only while a blob is in it (its marker counts); an empty answer for a deeper path means it is not there.
            if (list.Count == 0 && !marker && p != "/")
            {
                throw new FileSourceException(FileSourceError.NotFound, p, "No folder " + p + ".");
            }

            return list;
        }

        /// <inheritdoc/>
        public async Task<FileMetadata?> GetEntryAsync(string path, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            if (p == "/")
            {
                return new FileMetadata { Name = "/", Path = "/", IsDirectory = true };
            }

            string name = p.Substring(p.LastIndexOf('/') + 1);
            try
            {
                BlobClient blob = _container.GetBlobClient(p.Substring(1));
                if ((await blob.ExistsAsync(cancellationToken).ConfigureAwait(false)).Value)
                {
                    BlobProperties props = (await blob.GetPropertiesAsync(cancellationToken: cancellationToken).ConfigureAwait(false)).Value;
                    return new FileMetadata
                    {
                        Name = name,
                        Path = p,
                        Size = props.ContentLength,
                        CreatedTime = props.CreatedOn.LocalDateTime,
                        ModifiedTime = props.LastModified.LocalDateTime,
                    };
                }

                // A folder: any blob whose name starts with this path and a slash.
                IAsyncEnumerator<BlobItem> any = _container.GetBlobsAsync(prefix: p.Substring(1) + "/", cancellationToken: cancellationToken).GetAsyncEnumerator(cancellationToken);
                try
                {
                    if (await any.MoveNextAsync().ConfigureAwait(false))
                    {
                        return new FileMetadata { Name = name, Path = p, IsDirectory = true };
                    }
                }
                finally
                {
                    await any.DisposeAsync().ConfigureAwait(false);
                }

                return null;
            }
            catch (RequestFailedException e)
            {
                throw Failure(e, p);
            }
        }

        /// <inheritdoc/>
        public Task<IReadOnlyDictionary<string, string>> GetPropertiesAsync(string path, CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());
        }

        /// <inheritdoc/>
        public async Task<Stream> OpenReadAsync(string path, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            try
            {
                return await _container.GetBlobClient(p.Substring(1)).OpenReadAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            catch (RequestFailedException e)
            {
                throw Failure(e, p);
            }
        }

        /// <inheritdoc/>
        public async Task WriteAsync(string path, Stream content, IReadOnlyDictionary<string, string>? properties = null, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            CheckWritable(p);
            if (properties != null && properties.Count > 0)
            {
                throw new FileSourceException(FileSourceError.NotSupported, p, "This Azure source takes no file properties.");
            }

            try
            {
                await _container.GetBlobClient(p.Substring(1)).UploadAsync(content, overwrite: true, cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            catch (RequestFailedException e)
            {
                throw Failure(e, p);
            }
        }

        /// <inheritdoc/>
        public async Task DeleteAsync(string path, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            CheckWritable(p);
            bool deleted;
            try
            {
                deleted = (await _container.GetBlobClient(p.Substring(1)).DeleteIfExistsAsync(cancellationToken: cancellationToken).ConfigureAwait(false)).Value;
            }
            catch (RequestFailedException e)
            {
                throw Failure(e, p);
            }

            if (!deleted)
            {
                throw new FileSourceException(FileSourceError.NotFound, p, "No file " + p + ".");
            }
        }

        /// <inheritdoc/>
        public Task RenameAsync(string fromPath, string toPath, CancellationToken cancellationToken = default)
        {
            return Task.FromException(new FileSourceException(FileSourceError.NotSupported, NormalizePath(fromPath), "Azure Blob Storage has no rename."));
        }

        /// <inheritdoc/>
        /// <remarks>
        /// A container has no folders of its own: a folder is there while any blob name starts with it.
        /// An empty folder is kept by an empty marker blob <c>.keep</c> inside it, the rule the older
        /// Azure storage of the servers used, so folders made by either are the same blobs.
        /// </remarks>
        public async Task CreateFolderAsync(string path, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            CheckWritable(p);
            if (p == "/" || await GetEntryAsync(p, cancellationToken).ConfigureAwait(false) != null)
            {
                throw new FileSourceException(FileSourceError.AlreadyExists, p, p + " is already there.");
            }

            try
            {
                using MemoryStream empty = new MemoryStream(Array.Empty<byte>());
                await _container.GetBlobClient(p.Substring(1) + "/" + FolderMarker).UploadAsync(empty, overwrite: true, cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            catch (RequestFailedException e)
            {
                throw Failure(e, p);
            }
        }

        /// <inheritdoc/>
        /// <remarks>
        /// Removes the folder's <c>.keep</c> marker. A folder that holds any other blob is refused, as
        /// a folder that is not empty is on every source.
        /// </remarks>
        public async Task DeleteFolderAsync(string path, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            CheckWritable(p);
            string prefix = p.Substring(1) + "/";
            bool any = false;
            bool other = false;
            try
            {
                IAsyncEnumerator<BlobItem> items = _container.GetBlobsAsync(prefix: prefix, cancellationToken: cancellationToken).GetAsyncEnumerator(cancellationToken);
                try
                {
                    while (!other && await items.MoveNextAsync().ConfigureAwait(false))
                    {
                        any = true;
                        other = items.Current.Name != prefix + FolderMarker;
                    }
                }
                finally
                {
                    await items.DisposeAsync().ConfigureAwait(false);
                }

                if (!any)
                {
                    throw new FileSourceException(FileSourceError.NotFound, p, "No folder " + p + ".");
                }

                if (other)
                {
                    throw new FileSourceException(FileSourceError.Other, p, "The directory is not empty: " + p);
                }

                await _container.GetBlobClient(prefix + FolderMarker).DeleteIfExistsAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            catch (RequestFailedException e)
            {
                throw Failure(e, p);
            }
        }

        /// <inheritdoc/>
        public Task SetPropertiesAsync(string path, IReadOnlyDictionary<string, string> changes, CancellationToken cancellationToken = default)
        {
            return Task.FromException(new FileSourceException(FileSourceError.NotSupported, NormalizePath(path), "This Azure source has no changeable file properties."));
        }

        /// <summary>
        /// Nothing to release; the container client holds no connection of its own.
        /// </summary>
        public void Dispose()
        {
        }

        private static FileSourceException Failure(RequestFailedException e, string path)
        {
            FileSourceError error = e.Status switch
            {
                404 => FileSourceError.NotFound,
                409 => FileSourceError.AlreadyExists,
                401 => FileSourceError.AccessDenied,
                403 => FileSourceError.AccessDenied,
                _ => FileSourceError.Other,
            };
            return new FileSourceException(error, path, e.Message, e.Status, e);
        }

        private void CheckWritable(string path)
        {
            if (_readOnly)
            {
                throw new FileSourceException(FileSourceError.ReadOnly, path, "The source is open read-only.");
            }
        }
    }
}
