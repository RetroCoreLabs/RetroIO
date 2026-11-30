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

namespace RetroIO.Tests.TNFS;

/// <summary>
/// An in-memory file source for the server tests: files and folders kept by path, nothing on disk.
/// </summary>
/// <remarks>
/// Paths are kept as they are given, with backslashes made into slashes and a trailing slash
/// dropped, so a test seeds the same paths the server is set to serve (for example a root of
/// <c>/tmp/tnfs</c>). The top folder <c>/</c> is always there. Folders keep no times, the way a
/// disk image keeps none; the times of a file are chosen by <see cref="FileTimesMode"/>.
/// </remarks>
public sealed class MockFileSource : IFileSource
{
    private readonly Dictionary<string, MockEntry> _entries = new Dictionary<string, MockEntry>(StringComparer.Ordinal);
    private readonly object _lock = new object();

    /// <summary>
    /// What a file entry reports for the three file times.
    /// </summary>
    public enum MockFileTimes
    {
        /// <summary>
        /// The time of the call, for all three.
        /// </summary>
        Now,

        /// <summary>
        /// The FixedCreationTime, FixedWriteTime and FixedAccessTime values.
        /// </summary>
        Fixed,

        /// <summary>
        /// Null for all three, as a source that does not keep file times reports.
        /// </summary>
        Unknown
    }

    /// <summary>
    /// Gets or sets what a file entry reports for the file times. The default is Now.
    /// </summary>
    public MockFileTimes FileTimesMode { get; set; } = MockFileTimes.Now;

    /// <summary>
    /// Gets or sets the creation time reported when FileTimesMode is Fixed.
    /// </summary>
    public DateTime FixedCreationTime { get; set; }

    /// <summary>
    /// Gets or sets the last write time reported when FileTimesMode is Fixed.
    /// </summary>
    public DateTime FixedWriteTime { get; set; }

    /// <summary>
    /// Gets or sets the last access time reported when FileTimesMode is Fixed.
    /// </summary>
    public DateTime FixedAccessTime { get; set; }

    /// <summary>
    /// Adds a folder. Its parents are not made.
    /// </summary>
    /// <param name="path">
    /// The folder.
    /// </param>
    public void AddDirectory(string path)
    {
        lock (_lock)
        {
            _entries[Normalize(path)] = new MockEntry { IsDirectory = true };
        }
    }

    /// <summary>
    /// Adds a file, or replaces one.
    /// </summary>
    /// <param name="path">
    /// The file.
    /// </param>
    /// <param name="content">
    /// Its contents, or null for an empty file.
    /// </param>
    public void AddFile(string path, byte[]? content = null)
    {
        lock (_lock)
        {
            _entries[Normalize(path)] = new MockEntry { IsDirectory = false, Content = content ?? Array.Empty<byte>() };
        }
    }

    /// <summary>
    /// Says whether a file is there.
    /// </summary>
    /// <param name="path">
    /// The file.
    /// </param>
    /// <returns>
    /// True when it is a file.
    /// </returns>
    public bool FileExists(string path)
    {
        lock (_lock)
        {
            return _entries.TryGetValue(Normalize(path), out MockEntry? entry) && !entry.IsDirectory;
        }
    }

    /// <summary>
    /// Says whether a folder is there.
    /// </summary>
    /// <param name="path">
    /// The folder.
    /// </param>
    /// <returns>
    /// True when it is a folder.
    /// </returns>
    public bool DirectoryExists(string path)
    {
        string p = Normalize(path);
        if (p == "/")
        {
            return true;
        }

        lock (_lock)
        {
            return _entries.TryGetValue(p, out MockEntry? entry) && entry.IsDirectory;
        }
    }

    /// <summary>
    /// Gets the contents of a file.
    /// </summary>
    /// <param name="path">
    /// The file.
    /// </param>
    /// <returns>
    /// A copy of its contents, or null when there is no such file.
    /// </returns>
    public byte[]? ReadContent(string path)
    {
        lock (_lock)
        {
            if (_entries.TryGetValue(Normalize(path), out MockEntry? entry) && !entry.IsDirectory)
            {
                return (byte[])entry.Content.Clone();
            }

            return null;
        }
    }

    /// <inheritdoc/>
    public FileSourceDescription Describe()
    {
        DriverCapabilities abilities = DriverCapabilities.Read | DriverCapabilities.ListDirectory | DriverCapabilities.Subdirectories
            | DriverCapabilities.Write | DriverCapabilities.Delete | DriverCapabilities.Rename
            | DriverCapabilities.CreateDirectory | DriverCapabilities.DeleteDirectory | DriverCapabilities.RenameDirectory;
        return new FileSourceDescription { Kind = "mock", Name = "mock", IsReadOnly = false, Abilities = abilities };
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<FileMetadata>> ListAsync(string path, CancellationToken cancellationToken = default)
    {
        string p = Normalize(path);
        if (!DirectoryExists(p))
        {
            return Task.FromException<IReadOnlyList<FileMetadata>>(new FileSourceException(FileSourceError.NotFound, p, "No folder " + p + "."));
        }

        string prefix = p == "/" ? "/" : p + "/";
        List<FileMetadata> list = new List<FileMetadata>();
        lock (_lock)
        {
            using Dictionary<string, MockEntry>.Enumerator e = _entries.GetEnumerator();
            while (e.MoveNext())
            {
                string key = e.Current.Key;
                if (key.Length > prefix.Length && key.StartsWith(prefix, StringComparison.Ordinal)
                    && key.IndexOf('/', prefix.Length) < 0)
                {
                    list.Add(ToMetadata(key, e.Current.Value));
                }
            }
        }

        return Task.FromResult<IReadOnlyList<FileMetadata>>(list);
    }

    /// <inheritdoc/>
    public Task<FileMetadata?> GetEntryAsync(string path, CancellationToken cancellationToken = default)
    {
        string p = Normalize(path);
        if (p == "/")
        {
            return Task.FromResult<FileMetadata?>(new FileMetadata { Name = string.Empty, Path = "/", IsDirectory = true });
        }

        lock (_lock)
        {
            return Task.FromResult<FileMetadata?>(_entries.TryGetValue(p, out MockEntry? entry) ? ToMetadata(p, entry) : null);
        }
    }

    /// <inheritdoc/>
    public Task<IReadOnlyDictionary<string, string>> GetPropertiesAsync(string path, CancellationToken cancellationToken = default)
    {
        return Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());
    }

    /// <inheritdoc/>
    public Task<Stream> OpenReadAsync(string path, CancellationToken cancellationToken = default)
    {
        byte[]? content = ReadContent(path);
        if (content == null)
        {
            return Task.FromException<Stream>(new FileSourceException(FileSourceError.NotFound, Normalize(path), "No file " + path + "."));
        }

        return Task.FromResult<Stream>(new MemoryStream(content, writable: false));
    }

    /// <inheritdoc/>
    public Task WriteAsync(string path, Stream content, IReadOnlyDictionary<string, string>? properties = null, CancellationToken cancellationToken = default)
    {
        string p = Normalize(path);
        using MemoryStream copy = new MemoryStream();
        content.CopyTo(copy);
        lock (_lock)
        {
            if (_entries.TryGetValue(p, out MockEntry? existing) && existing.IsDirectory)
            {
                return Task.FromException(new FileSourceException(FileSourceError.AlreadyExists, p, "A folder " + p + " is there."));
            }

            _entries[p] = new MockEntry { IsDirectory = false, Content = copy.ToArray() };
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task DeleteAsync(string path, CancellationToken cancellationToken = default)
    {
        string p = Normalize(path);
        lock (_lock)
        {
            if (!_entries.TryGetValue(p, out MockEntry? entry) || entry.IsDirectory)
            {
                return Task.FromException(new FileSourceException(FileSourceError.NotFound, p, "File not found."));
            }

            _entries.Remove(p);
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task RenameAsync(string fromPath, string toPath, CancellationToken cancellationToken = default)
    {
        string from = Normalize(fromPath);
        string to = Normalize(toPath);
        lock (_lock)
        {
            if (!_entries.TryGetValue(from, out MockEntry? entry))
            {
                return Task.FromException(new FileSourceException(FileSourceError.NotFound, from, "Not found: " + from));
            }

            if (_entries.ContainsKey(to))
            {
                return Task.FromException(new FileSourceException(FileSourceError.AlreadyExists, to, "Cannot create a file when that file already exists: " + to));
            }

            // A folder moves with everything under it.
            List<KeyValuePair<string, MockEntry>> moved = new List<KeyValuePair<string, MockEntry>>();
            using (Dictionary<string, MockEntry>.Enumerator e = _entries.GetEnumerator())
            {
                while (e.MoveNext())
                {
                    if (e.Current.Key == from || (entry.IsDirectory && e.Current.Key.StartsWith(from + "/", StringComparison.Ordinal)))
                    {
                        moved.Add(e.Current);
                    }
                }
            }

            for (int i = 0; i < moved.Count; i++)
            {
                _entries.Remove(moved[i].Key);
            }

            for (int i = 0; i < moved.Count; i++)
            {
                _entries[to + moved[i].Key.Substring(from.Length)] = moved[i].Value;
            }
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task CreateFolderAsync(string path, CancellationToken cancellationToken = default)
    {
        string p = Normalize(path);
        lock (_lock)
        {
            if (p == "/" || _entries.ContainsKey(p))
            {
                return Task.FromException(new FileSourceException(FileSourceError.AlreadyExists, p, p + " already exists."));
            }

            int slash = p.LastIndexOf('/');
            string parent = slash <= 0 ? "/" : p.Substring(0, slash);
            if (parent != "/" && !(_entries.TryGetValue(parent, out MockEntry? up) && up.IsDirectory))
            {
                return Task.FromException(new FileSourceException(FileSourceError.NotFound, parent, "No folder " + parent + "."));
            }

            _entries[p] = new MockEntry { IsDirectory = true };
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task DeleteFolderAsync(string path, CancellationToken cancellationToken = default)
    {
        string p = Normalize(path);
        lock (_lock)
        {
            if (!_entries.TryGetValue(p, out MockEntry? entry) || !entry.IsDirectory)
            {
                return Task.FromException(new FileSourceException(FileSourceError.NotFound, p, "Directory not found: " + p));
            }

            using (Dictionary<string, MockEntry>.Enumerator e = _entries.GetEnumerator())
            {
                while (e.MoveNext())
                {
                    if (e.Current.Key.StartsWith(p + "/", StringComparison.Ordinal))
                    {
                        return Task.FromException(new FileSourceException(FileSourceError.Other, p, "The directory is not empty: " + p));
                    }
                }
            }

            _entries.Remove(p);
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task SetPropertiesAsync(string path, IReadOnlyDictionary<string, string> changes, CancellationToken cancellationToken = default)
    {
        return Task.FromException(new FileSourceException(FileSourceError.NotSupported, Normalize(path), "The test source has no file properties."));
    }

    /// <summary>
    /// Nothing to release.
    /// </summary>
    public void Dispose()
    {
    }

    private static string Normalize(string path)
    {
        string p = (path ?? string.Empty).Replace('\\', '/');
        if (p.Length > 1 && p.EndsWith('/'))
        {
            p = p.TrimEnd('/');
        }

        if (p.Length == 0 || p[0] != '/')
        {
            p = "/" + p;
        }

        return p;
    }

    private FileMetadata ToMetadata(string path, MockEntry entry)
    {
        FileMetadata m = new FileMetadata
        {
            Name = path.Substring(path.LastIndexOf('/') + 1),
            Path = path,
            IsDirectory = entry.IsDirectory,
            Size = entry.IsDirectory ? 0 : entry.Content.Length,
        };

        if (entry.IsDirectory || FileTimesMode == MockFileTimes.Unknown)
        {
            return m;
        }

        if (FileTimesMode == MockFileTimes.Fixed)
        {
            m.CreatedTime = FixedCreationTime;
            m.ModifiedTime = FixedWriteTime;
            m.AccessedTime = FixedAccessTime;
            return m;
        }

        DateTime now = DateTime.UtcNow;
        m.CreatedTime = now;
        m.ModifiedTime = now;
        m.AccessedTime = now;
        return m;
    }

    private sealed class MockEntry
    {
        public bool IsDirectory { get; set; }

        public byte[] Content { get; set; } = Array.Empty<byte>();
    }
}
