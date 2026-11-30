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
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;

namespace RetroIO.Storage.Providers.FileSources
{
    /// <summary>
    /// A folder on this computer as an <see cref="IFileSource"/>; nothing outside it can be reached.
    /// </summary>
    public sealed class LocalFolderFileSource : FileSourceBase, IFileSource
    {
        private readonly string _root;
        private readonly bool _readOnly;

        /// <summary>
        /// Initializes a new instance of the <see cref="LocalFolderFileSource"/> class.
        /// </summary>
        /// <param name="folder">
        /// The folder that is the source's root.
        /// </param>
        /// <param name="readOnly">
        /// True to refuse every change.
        /// </param>
        /// <exception cref="FileSourceException">
        /// Thrown with <see cref="FileSourceError.NotFound"/> when the folder is not there.
        /// </exception>
        public LocalFolderFileSource(string folder, bool readOnly)
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            {
                throw new FileSourceException(FileSourceError.NotFound, "/", "The folder " + folder + " is not there.");
            }

            _root = Path.GetFullPath(folder);
            _readOnly = readOnly;
        }

        /// <inheritdoc/>
        public FileSourceDescription Describe()
        {
            DriverCapabilities abilities = DriverCapabilities.Read | DriverCapabilities.ListDirectory
                | DriverCapabilities.Subdirectories | DriverCapabilities.Timestamps;
            if (!_readOnly)
            {
                abilities |= DriverCapabilities.Write | DriverCapabilities.Delete | DriverCapabilities.Rename
                    | DriverCapabilities.CreateDirectory | DriverCapabilities.DeleteDirectory | DriverCapabilities.RenameDirectory;
            }

            long? total = null;
            long? free = null;
            try
            {
                DriveInfo drive = new DriveInfo(Path.GetPathRoot(_root)!);
                total = drive.TotalSize;
                free = drive.AvailableFreeSpace;
            }
            catch (Exception e) when (e is IOException || e is ArgumentException || e is UnauthorizedAccessException)
            {
                // A network share may not tell its size; the sizes are then unknown.
            }

            return new FileSourceDescription { Kind = "local", Name = _root, IsReadOnly = _readOnly, Abilities = abilities, TotalBytes = total, FreeBytes = free };
        }

        /// <inheritdoc/>
        public Task<IReadOnlyList<FileMetadata>> ListAsync(string path, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            return Run(
                p,
                false,
                () =>
                {
                    DirectoryInfo dir = new DirectoryInfo(Full(p));
                    if (!dir.Exists)
                    {
                        throw new FileSourceException(File.Exists(dir.FullName) ? FileSourceError.InvalidValue : FileSourceError.NotFound, p, "No folder " + p + ".");
                    }

                    FileSystemInfo[] items = dir.GetFileSystemInfos();
                    List<FileMetadata> list = new List<FileMetadata>(items.Length);
                    for (int i = 0; i < items.Length; i++)
                    {
                        list.Add(ToMetadata(items[i], p == "/" ? "/" + items[i].Name : p + "/" + items[i].Name));
                    }

                    return (IReadOnlyList<FileMetadata>)list;
                });
        }

        /// <inheritdoc/>
        public Task<FileMetadata?> GetEntryAsync(string path, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            return Run(
                p,
                false,
                () =>
                {
                    // A path whose real place is outside the folder is not there.
                    if (!TryFull(p, out string full))
                    {
                        return null;
                    }

                    if (Directory.Exists(full))
                    {
                        return (FileMetadata?)ToMetadata(new DirectoryInfo(full), p);
                    }

                    return File.Exists(full) ? ToMetadata(new FileInfo(full), p) : null;
                });
        }

        /// <inheritdoc/>
        public Task<IReadOnlyDictionary<string, string>> GetPropertiesAsync(string path, CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());
        }

        /// <inheritdoc/>
        public Task<Stream> OpenReadAsync(string path, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            return Run(p, false, () => (Stream)new FileStream(Full(p), FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true));
        }

        /// <inheritdoc/>
        public async Task WriteAsync(string path, Stream content, IReadOnlyDictionary<string, string>? properties = null, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            if (properties != null && properties.Count > 0)
            {
                throw new FileSourceException(FileSourceError.NotSupported, p, "A local folder takes no file properties.");
            }

            FileStream target = await Run(p, true, () => new FileStream(Full(p), FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true)).ConfigureAwait(false);
            await using (target.ConfigureAwait(false))
            {
                try
                {
                    await content.CopyToAsync(target, cancellationToken).ConfigureAwait(false);
                }
                catch (IOException e)
                {
                    throw Translate(e, p, _readOnly);
                }
            }
        }

        /// <inheritdoc/>
        public Task DeleteAsync(string path, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            return Run(
                p,
                true,
                () =>
                {
                    // File.Delete says nothing when the file is not there.
                    string full = Full(p);
                    if (!File.Exists(full))
                    {
                        throw new FileSourceException(FileSourceError.NotFound, p, "No file " + p + ".");
                    }

                    File.Delete(full);
                    return true;
                });
        }

        /// <inheritdoc/>
        public Task RenameAsync(string fromPath, string toPath, CancellationToken cancellationToken = default)
        {
            string from = NormalizePath(fromPath);
            string to = NormalizePath(toPath);
            return Run(
                from,
                true,
                () =>
                {
                    string a = Full(from);
                    string b = Full(to);
                    if (File.Exists(b) || Directory.Exists(b))
                    {
                        throw new FileSourceException(FileSourceError.AlreadyExists, to, to + " is already there.");
                    }

                    if (Directory.Exists(a))
                    {
                        Directory.Move(a, b);
                    }
                    else
                    {
                        File.Move(a, b);
                    }

                    return true;
                });
        }

        /// <inheritdoc/>
        public Task CreateFolderAsync(string path, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            return Run(
                p,
                true,
                () =>
                {
                    string full = Full(p);
                    if (File.Exists(full) || Directory.Exists(full))
                    {
                        throw new FileSourceException(FileSourceError.AlreadyExists, p, p + " is already there.");
                    }

                    Directory.CreateDirectory(full);
                    return true;
                });
        }

        /// <inheritdoc/>
        public Task DeleteFolderAsync(string path, CancellationToken cancellationToken = default)
        {
            // Not recursive: a folder that is not empty is refused, as on every other source.
            string p = NormalizePath(path);
            return Run(p, true, () => { Directory.Delete(Full(p), recursive: false); return true; });
        }

        /// <inheritdoc/>
        public Task SetPropertiesAsync(string path, IReadOnlyDictionary<string, string> changes, CancellationToken cancellationToken = default)
        {
            return Task.FromException(new FileSourceException(FileSourceError.NotSupported, NormalizePath(path), "A local folder has no changeable file properties."));
        }

        /// <summary>
        /// Nothing to release.
        /// </summary>
        public void Dispose()
        {
        }

        private static FileMetadata ToMetadata(FileSystemInfo info, string path)
        {
            bool folder = info is DirectoryInfo;
            return new FileMetadata
            {
                Name = info.Name,
                Path = path,
                Size = folder ? 0 : ((FileInfo)info).Length,
                IsDirectory = folder,
                CreatedTime = info.CreationTime,
                ModifiedTime = info.LastWriteTime,
                AccessedTime = info.LastAccessTime,
            };
        }

        // NormalizePath already refused . and .., so the text stays under the root. A link inside
        // the folder can still point outside it, so the real place is checked too; a path whose
        // real place is outside is "not found", as if it were not there.
        private string Full(string path)
        {
            if (!TryFull(path, out string full))
            {
                throw new FileSourceException(FileSourceError.NotFound, path, "No " + path + " in the folder.");
            }

            return full;
        }

        private bool TryFull(string path, out string full)
        {
            if (path == "/")
            {
                full = _root;
                return true;
            }

            full = Path.Combine(_root, path.Substring(1).Replace('/', Path.DirectorySeparatorChar));
            return HostPathContainment.IsInside(_root, full);
        }

        private Task<T> Run<T>(string path, bool changes, Func<T> work)
        {
            if (changes && _readOnly)
            {
                return Task.FromException<T>(new FileSourceException(FileSourceError.ReadOnly, path, "The source is open read-only."));
            }

            try
            {
                return Task.FromResult(work());
            }
            catch (FileSourceException e)
            {
                return Task.FromException<T>(e);
            }
            catch (Exception e)
            {
                return Task.FromException<T>(Translate(e, path, _readOnly));
            }
        }
    }
}
