//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Threading.Tasks;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;

namespace RetroIO.Storage.Providers.FileSources
{
    /// <summary>
    /// A ZIP file opened as a read-only file source: its folders and files, read straight out of it.
    /// </summary>
    /// <remarks>
    /// <para><b>Folders</b></para>
    /// A ZIP file holds a flat list of names such as <c>games/elite/ELITE</c>. A folder is there when
    /// it has its own entry (a name ending in a slash) or when any name lies under it, because many
    /// ZIP tools write no folder entries at all. A backslash in a name is read as a slash; some
    /// Windows tools write one.
    /// <para><b>Names</b></para>
    /// Names are matched with case, as the ZIP format stores them.
    /// <para><b>Read-only</b></para>
    /// Every change is refused with <see cref="FileSourceError.ReadOnly"/>; changing a ZIP file means
    /// writing all of it again, which belongs to a tool, not to a file source.
    /// <para><b>Threads</b></para>
    /// The archive is read by one call at a time, because a <see cref="ZipArchive"/> is not safe for
    /// several readers. A file is copied out whole, then handed over, so the caller's stream does not
    /// hold the archive.
    /// </remarks>
    public sealed class ZipFileSource : FileSourceBase, IFileSource
    {
        private readonly ZipArchive _archive;
        private readonly string _name;
        private readonly object _lock = new object();

        /// <summary>
        /// Opens a ZIP file.
        /// </summary>
        /// <param name="zipPath">
        /// The ZIP file on this computer.
        /// </param>
        /// <exception cref="FileSourceException">
        /// Thrown with <see cref="FileSourceError.NotFound"/> when the file is not there, and with
        /// <see cref="FileSourceError.InvalidValue"/> when it is not a ZIP file.
        /// </exception>
        public ZipFileSource(string zipPath)
        {
            if (string.IsNullOrWhiteSpace(zipPath) || !File.Exists(zipPath))
            {
                throw new FileSourceException(FileSourceError.NotFound, "/", "The ZIP file " + zipPath + " is not there.");
            }

            FileStream file = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            try
            {
                _archive = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: false);
            }
            catch (InvalidDataException e)
            {
                file.Dispose();
                throw new FileSourceException(FileSourceError.InvalidValue, "/", "The file " + zipPath + " is not a ZIP file: " + e.Message, null, e);
            }

            _name = Path.GetFileName(zipPath);
        }

        /// <inheritdoc/>
        public FileSourceDescription Describe()
        {
            return new FileSourceDescription
            {
                Kind = "zip",
                Name = _name,
                IsReadOnly = true,
                Abilities = DriverCapabilities.Read | DriverCapabilities.ListDirectory | DriverCapabilities.Subdirectories | DriverCapabilities.Timestamps,
            };
        }

        /// <inheritdoc/>
        public Task<IReadOnlyList<FileMetadata>> ListAsync(string path, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            lock (_lock)
            {
                string prefix = p == "/" ? string.Empty : p.Substring(1) + "/";
                List<FileMetadata> list = new List<FileMetadata>();
                HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
                bool folderSeen = p == "/";
                for (int i = 0; i < _archive.Entries.Count; i++)
                {
                    ZipArchiveEntry entry = _archive.Entries[i];
                    string name = NameOf(entry);
                    if (!name.StartsWith(prefix, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    folderSeen = true;
                    string rest = name.Substring(prefix.Length);
                    if (rest.Length == 0)
                    {
                        continue;
                    }

                    int slash = rest.IndexOf('/');
                    string first = slash < 0 ? rest : rest.Substring(0, slash);
                    if (!seen.Add(first))
                    {
                        continue;
                    }

                    string full = (p == "/" ? "/" : p + "/") + first;
                    list.Add(slash < 0 ? FileOf(entry, full) : FolderOf(full));
                }

                if (!folderSeen)
                {
                    throw new FileSourceException(FileSourceError.NotFound, p, "There is no folder " + p + " in " + _name + ".");
                }

                return Task.FromResult<IReadOnlyList<FileMetadata>>(list);
            }
        }

        /// <inheritdoc/>
        public Task<FileMetadata?> GetEntryAsync(string path, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            if (p == "/")
            {
                return Task.FromResult<FileMetadata?>(FolderOf("/"));
            }

            lock (_lock)
            {
                string name = p.Substring(1);
                string folderPrefix = name + "/";
                for (int i = 0; i < _archive.Entries.Count; i++)
                {
                    ZipArchiveEntry entry = _archive.Entries[i];
                    string entryName = NameOf(entry);
                    if (entryName == name)
                    {
                        return Task.FromResult<FileMetadata?>(FileOf(entry, p));
                    }

                    if (entryName.StartsWith(folderPrefix, StringComparison.Ordinal))
                    {
                        return Task.FromResult<FileMetadata?>(FolderOf(p));
                    }
                }

                return Task.FromResult<FileMetadata?>(null);
            }
        }

        /// <inheritdoc/>
        public Task<IReadOnlyDictionary<string, string>> GetPropertiesAsync(string path, CancellationToken cancellationToken = default)
        {
            // A ZIP file holds no properties a source describes; an empty set says so.
            return Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>(StringComparer.Ordinal));
        }

        /// <inheritdoc/>
        public Task<Stream> OpenReadAsync(string path, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            lock (_lock)
            {
                ZipArchiveEntry? entry = Find(p.Substring(1));
                if (entry == null)
                {
                    throw new FileSourceException(FileSourceError.NotFound, p, "There is no file " + p + " in " + _name + ".");
                }

                MemoryStream copy = new MemoryStream();
                try
                {
                    using Stream from = entry.Open();
                    from.CopyTo(copy, 81920);
                }
                catch (InvalidDataException e)
                {
                    throw new FileSourceException(FileSourceError.Other, p, "The file " + p + " in " + _name + " cannot be unpacked: " + e.Message, null, e);
                }

                copy.Position = 0;
                return Task.FromResult<Stream>(copy);
            }
        }

        /// <inheritdoc/>
        public Task WriteAsync(string path, Stream content, IReadOnlyDictionary<string, string>? properties = null, CancellationToken cancellationToken = default) => Refuse(path);

        /// <inheritdoc/>
        public Task DeleteAsync(string path, CancellationToken cancellationToken = default) => Refuse(path);

        /// <inheritdoc/>
        public Task RenameAsync(string fromPath, string toPath, CancellationToken cancellationToken = default) => Refuse(fromPath);

        /// <inheritdoc/>
        public Task CreateFolderAsync(string path, CancellationToken cancellationToken = default) => Refuse(path);

        /// <inheritdoc/>
        public Task DeleteFolderAsync(string path, CancellationToken cancellationToken = default) => Refuse(path);

        /// <inheritdoc/>
        public Task SetPropertiesAsync(string path, IReadOnlyDictionary<string, string> changes, CancellationToken cancellationToken = default) => Refuse(path);

        /// <summary>
        /// Closes the ZIP file.
        /// </summary>
        public void Dispose()
        {
            lock (_lock)
            {
                _archive.Dispose();
            }
        }

        private static string NameOf(ZipArchiveEntry entry) => entry.FullName.Replace('\\', '/');

        private static FileMetadata FolderOf(string path) => new FileMetadata
        {
            Name = path == "/" ? "/" : path.Substring(path.LastIndexOf('/') + 1),
            Path = path,
            IsDirectory = true,
        };

        private static FileMetadata FileOf(ZipArchiveEntry entry, string path)
        {
            // An entry whose name ends in a slash is a folder's own entry.
            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
            {
                return FolderOf(path.TrimEnd('/'));
            }

            return new FileMetadata
            {
                Name = path.Substring(path.LastIndexOf('/') + 1),
                Path = path,
                IsDirectory = false,
                Size = entry.Length,
                ModifiedTime = entry.LastWriteTime.UtcDateTime,
            };
        }

        private ZipArchiveEntry? Find(string name)
        {
            for (int i = 0; i < _archive.Entries.Count; i++)
            {
                ZipArchiveEntry entry = _archive.Entries[i];
                if (NameOf(entry) == name && !entry.FullName.EndsWith('/'))
                {
                    return entry;
                }
            }

            return null;
        }

        private Task Refuse(string path)
        {
            return Task.FromException(new FileSourceException(FileSourceError.ReadOnly, NormalizePath(path), _name + " is a ZIP file, opened read-only."));
        }
    }
}
