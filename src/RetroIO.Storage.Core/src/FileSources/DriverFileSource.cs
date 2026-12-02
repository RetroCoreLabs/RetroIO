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
    /// A mounted disk-image driver as an <see cref="IFileSource"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Written once here, for every driver, so no program needs an adapter of its own. Rename and
    /// folders reach the driver; properties go through <see cref="IExtendedAttributeSupport"/> when
    /// the driver has it, including the one general change call
    /// (<see cref="IExtendedAttributeSupport.SetFileProperties"/>). The information list is the one
    /// <see cref="VolumeInfoBuilder"/> builds for the driver.
    /// </para>
    /// <para>
    /// The drivers work on the image in memory or through a stream and are synchronous; the tasks
    /// returned here are already finished. A driver is not safe for two callers at once, and neither
    /// is this source.
    /// </para>
    /// </remarks>
    public sealed class DriverFileSource : FileSourceBase, IFileSource
    {
        private readonly IDisposable? _alsoClose;
        private readonly IFileSystemDriver _driver;
        private readonly string _name;
        private readonly string _imagePath;
        private readonly bool _readOnly;
        private bool _disposed;

        /// <summary>
        /// Initializes a new instance of the <see cref="DriverFileSource"/> class around a driver
        /// that is already mounted.
        /// </summary>
        /// <param name="driver">
        /// The mounted driver; disposing this source disposes it, which closes the image.
        /// </param>
        /// <param name="name">
        /// The name to show, such as the image file name.
        /// </param>
        /// <param name="imagePath">
        /// The image file's path for the information list, or empty when it came from a stream.
        /// </param>
        /// <param name="readOnly">
        /// Whether it was mounted read-only.
        /// </param>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="driver"/> is null.
        /// </exception>
        public DriverFileSource(IFileSystemDriver driver, string name, string imagePath, bool readOnly)
            : this(driver, name, imagePath, readOnly, null)
        {
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="DriverFileSource"/> class around a driver
        /// that is already mounted, and closes what it was mounted from as well.
        /// </summary>
        /// <param name="driver">
        /// The mounted driver; disposing this source disposes it.
        /// </param>
        /// <param name="name">
        /// The name to show, such as the image file name.
        /// </param>
        /// <param name="imagePath">
        /// The image file's path for the information list, or empty when it came from a stream.
        /// </param>
        /// <param name="readOnly">
        /// Whether it was mounted read-only.
        /// </param>
        /// <param name="alsoClose">
        /// Closed after the driver, or null. Not every driver closes the stream it was mounted on,
        /// so whoever opened the image file passes it here.
        /// </param>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="driver"/> is null.
        /// </exception>
        public DriverFileSource(IFileSystemDriver driver, string name, string imagePath, bool readOnly, IDisposable? alsoClose)
        {
            _alsoClose = alsoClose;
            _driver = driver ?? throw new ArgumentNullException(nameof(driver));
            _name = name ?? string.Empty;
            _imagePath = imagePath ?? string.Empty;
            _readOnly = readOnly || !driver.CanWrite;
        }

        /// <summary>
        /// Gets the driver underneath, for the few callers that need block access.
        /// </summary>
        public IFileSystemDriver Driver => _driver;

        /// <inheritdoc/>
        public FileSourceDescription Describe()
        {
            DriverCapabilities abilities = _driver.Capabilities;
            if (_readOnly)
            {
                abilities &= ~(DriverCapabilities.Write | DriverCapabilities.Delete | DriverCapabilities.Rename
                    | DriverCapabilities.Append | DriverCapabilities.Truncate | DriverCapabilities.CreateDirectory
                    | DriverCapabilities.DeleteDirectory | DriverCapabilities.RenameDirectory | DriverCapabilities.BlockWrite
                    | DriverCapabilities.Format);
            }

            // The space for files, from the disk's own table, when the driver can count it.
            long? free = null;
            long? total = null;
            if (_driver is ISpaceReport space && space.TryGetSpace(out long f, out long t))
            {
                free = f;
                total = t;
            }

            return new FileSourceDescription
            {
                FreeBytes = free,
                TotalBytes = total,
                Kind = _driver.FileSystemType,
                Name = _name.Length > 0 ? _name : _driver.VolumeLabel,
                IsReadOnly = _readOnly,
                KeepsSideFiles = false,
                Abilities = abilities,
                Properties = _driver is IExtendedAttributeSupport xat ? xat.GetCapabilities() : FileSystemCapabilities.Basic,
                Information = VolumeInfoBuilder.Build(_driver, _imagePath, _readOnly),
            };
        }

        /// <inheritdoc/>
        public Task<IReadOnlyList<FileMetadata>> ListAsync(string path, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            return Run(p, () =>
            {
                DirectoryEntry[] entries = _driver.ListDirectory(p);
                FileMetadata[] list = new FileMetadata[entries.Length];
                for (int i = 0; i < entries.Length; i++)
                {
                    list[i] = entries[i].Metadata;
                }

                return (IReadOnlyList<FileMetadata>)list;
            });
        }

        /// <inheritdoc/>
        public Task<FileMetadata?> GetEntryAsync(string path, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            // The top folder of a mounted disk is always there, and a driver need not describe it
            // (most give no entry for "/"): a server checks it before it serves anything.
            return Run(p, () => _driver.GetMetadata(p) ?? (p == "/" ? new FileMetadata { Name = "/", Path = "/", IsDirectory = true } : null));
        }

        /// <inheritdoc/>
        public Task<IReadOnlyDictionary<string, string>> GetPropertiesAsync(string path, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            return Run(p, () =>
            {
                Dictionary<string, string> text = new Dictionary<string, string>(StringComparer.Ordinal);
                if (_driver is IExtendedAttributeSupport xat)
                {
                    IDictionary<string, object>? bag = xat.GetFileProperties(p) ?? throw new FileNotFoundException("File not found: " + p);
                    IPropertyTextForm? form = _driver as IPropertyTextForm;
                    using IEnumerator<KeyValuePair<string, object>> e = bag.GetEnumerator();
                    while (e.MoveNext())
                    {
                        // The form a person reads, when the driver has one for this key (a date, access letters).
                        string? shown = form?.PropertyText(e.Current.Key, bag);
                        text[e.Current.Key] = shown ?? OptionDescription.ToText(e.Current.Value);
                    }
                }
                else if (_driver.GetMetadata(p) == null)
                {
                    throw new FileNotFoundException("File not found: " + p);
                }

                return (IReadOnlyDictionary<string, string>)text;
            });
        }

        /// <inheritdoc/>
        public Task<Stream> OpenReadAsync(string path, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            return Run(p, () => (Stream)new MemoryStream(_driver.ReadFile(p), writable: false));
        }

        /// <inheritdoc/>
        public Task WriteAsync(string path, Stream content, IReadOnlyDictionary<string, string>? properties = null, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            return Run(p, () =>
            {
                WritableCheck(p, DriverCapabilities.Write);
                using MemoryStream buffer = new MemoryStream();
                content.CopyTo(buffer);
                byte[] data = buffer.ToArray();
                if (properties != null && properties.Count > 0)
                {
                    if (_driver is not IExtendedAttributeSupport xat)
                    {
                        throw new FileSourceException(FileSourceError.NotSupported, p, "This source has no file properties.");
                    }

                    Dictionary<string, object> bag = new Dictionary<string, object>(StringComparer.Ordinal);
                    using IEnumerator<KeyValuePair<string, string>> e = properties.GetEnumerator();
                    while (e.MoveNext())
                    {
                        bag[e.Current.Key] = e.Current.Value;
                    }

                    xat.WriteFileWithProperties(p, data, bag);
                }
                else
                {
                    _driver.WriteFile(p, data);
                }

                return true;
            });
        }

        /// <inheritdoc/>
        public Task DeleteAsync(string path, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            return Run(p, () =>
            {
                WritableCheck(p, DriverCapabilities.Delete);
                _driver.DeleteFile(p);
                return true;
            });
        }

        /// <inheritdoc/>
        public Task RenameAsync(string fromPath, string toPath, CancellationToken cancellationToken = default)
        {
            string from = NormalizePath(fromPath);
            string to = NormalizePath(toPath);
            return Run(from, () =>
            {
                WritableCheck(from, DriverCapabilities.Rename);
                _driver.RenameFile(from, to);
                return true;
            });
        }

        /// <inheritdoc/>
        public Task CreateFolderAsync(string path, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            return Run(p, () =>
            {
                WritableCheck(p, DriverCapabilities.CreateDirectory);
                _driver.CreateDirectory(p);
                return true;
            });
        }

        /// <inheritdoc/>
        public Task DeleteFolderAsync(string path, CancellationToken cancellationToken = default)
        {
            // The driver contract has no folder delete; see BUGS.md (IFileSystemDriver has no
            // DeleteDirectory) for the file systems that have one underneath.
            string p = NormalizePath(path);
            return Task.FromException(new FileSourceException(FileSourceError.NotSupported, p, "Deleting a folder is not available through this driver."));
        }

        /// <inheritdoc/>
        public Task SetPropertiesAsync(string path, IReadOnlyDictionary<string, string> changes, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            return Run(p, () =>
            {
                if (_readOnly)
                {
                    throw new FileSourceException(FileSourceError.ReadOnly, p, "The source is open read-only.");
                }

                if (_driver is not IExtendedAttributeSupport xat)
                {
                    throw new FileSourceException(FileSourceError.NotSupported, p, "This source has no file properties.");
                }

                Dictionary<string, object> bag = new Dictionary<string, object>(StringComparer.Ordinal);
                using IEnumerator<KeyValuePair<string, string>> e = changes.GetEnumerator();
                while (e.MoveNext())
                {
                    bag[e.Current.Key] = e.Current.Value;
                }

                xat.SetFileProperties(p, bag);
                return true;
            });
        }

        /// <summary>
        /// Closes the image by disposing the driver.
        /// </summary>
        public void Dispose()
        {
            if (!_disposed)
            {
                _disposed = true;
                _driver.Dispose();
                _alsoClose?.Dispose();
            }
        }

        private void WritableCheck(string path, DriverCapabilities needed)
        {
            if (_readOnly)
            {
                throw new FileSourceException(FileSourceError.ReadOnly, path, "The source is open read-only.");
            }

            Require(_driver.Capabilities, needed, path);
        }

        // Runs a driver call and gives its result as a finished task, every failure as a
        // FileSourceException.
        private Task<T> Run<T>(string path, Func<T> work)
        {
            if (_disposed)
            {
                return Task.FromException<T>(new ObjectDisposedException(nameof(DriverFileSource)));
            }

            try
            {
                return Task.FromResult(work());
            }
            catch (Exception error)
            {
                return Task.FromException<T>(Translate(error, path, _readOnly));
            }
        }
    }
}
