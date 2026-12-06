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
        /// The key of the read-only flag: the host refuses to change or delete the file.
        /// </summary>
        public const string ReadOnlyKey = "host.read_only";

        /// <summary>
        /// The key of the hidden flag: file lists of the host leave the file out.
        /// </summary>
        public const string HiddenKey = "host.hidden";

        /// <summary>
        /// The key of the date and time the host made the file, local time.
        /// </summary>
        public const string CreatedKey = "host.created";

        /// <summary>
        /// The key of the date and time the file was last written, local time.
        /// </summary>
        public const string LastWrittenKey = "host.last_written";

        /// <summary>
        /// The key of the date and time the file was last read, local time.
        /// </summary>
        public const string LastReadKey = "host.last_read";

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

            return new FileSourceDescription { Kind = "local", Name = _root, IsReadOnly = _readOnly, Abilities = abilities, TotalBytes = total, FreeBytes = free, Properties = HostProperties(_readOnly) };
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
            string p = NormalizePath(path);
            return Run(
                p,
                false,
                () =>
                {
                    FileSystemInfo info = Existing(p);
                    FileAttributes attributes = info.Attributes;
                    Dictionary<string, string> bag = new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        [ReadOnlyKey] = OptionDescription.ToText((attributes & FileAttributes.ReadOnly) != 0),
                        [HiddenKey] = OptionDescription.ToText((attributes & FileAttributes.Hidden) != 0),
                        [CreatedKey] = OptionDescription.ToText(info.CreationTime),
                        [LastWrittenKey] = OptionDescription.ToText(info.LastWriteTime),
                        [LastReadKey] = OptionDescription.ToText(info.LastAccessTime),
                    };
                    return (IReadOnlyDictionary<string, string>)bag;
                });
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
        /// <remarks>
        /// <para>
        /// Every value is checked before anything is changed, so a refused value changes nothing. The
        /// dates are written last and the read-only flag is cleared first and set last: on Windows a
        /// read-only file refuses a new date.
        /// </para>
        /// <para>
        /// The hidden flag cannot be changed off Windows: there a file is hidden when its name starts
        /// with a dot, so hiding it would be a rename.
        /// </para>
        /// </remarks>
        public Task SetPropertiesAsync(string path, IReadOnlyDictionary<string, string> changes, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(changes);
            string p = NormalizePath(path);
            return Run(
                p,
                true,
                () =>
                {
                    FileSystemInfo info = Existing(p);
                    FileSystemCapabilities described = HostProperties(false);
                    bool? readOnly = null;
                    bool? hidden = null;
                    DateTime? created = null;
                    DateTime? written = null;
                    DateTime? read = null;
                    using (IEnumerator<KeyValuePair<string, string>> e = changes.GetEnumerator())
                    {
                        while (e.MoveNext())
                        {
                            string key = e.Current.Key;
                            string value = e.Current.Value ?? string.Empty;
                            OptionDescription? d = described.Describe(key);
                            if (d == null)
                            {
                                throw new FileSourceException(FileSourceError.InvalidValue, p, "A local folder has no file property " + key + ".");
                            }

                            if (!d.CanChange)
                            {
                                throw new FileSourceException(FileSourceError.NotSupported, p, d.Label + " cannot be changed here.");
                            }

                            string? wrong = d.Check(value);
                            if (wrong != null || value.Length == 0)
                            {
                                throw new FileSourceException(FileSourceError.InvalidValue, p, wrong ?? d.Label + ": a value is needed.");
                            }

                            switch (key)
                            {
                                case ReadOnlyKey: readOnly = value == "true"; break;
                                case HiddenKey: hidden = value == "true"; break;
                                case CreatedKey: created = Date(value); break;
                                case LastWrittenKey: written = Date(value); break;
                                default: read = Date(value); break;
                            }
                        }
                    }

                    FileAttributes before = info.Attributes;
                    bool wasReadOnly = (before & FileAttributes.ReadOnly) != 0;
                    bool endReadOnly = readOnly ?? wasReadOnly;
                    FileAttributes work = before & ~FileAttributes.ReadOnly;
                    if (hidden.HasValue)
                    {
                        work = hidden.Value ? work | FileAttributes.Hidden : work & ~FileAttributes.Hidden;
                    }

                    if (work != before)
                    {
                        info.Attributes = work;
                    }

                    if (created.HasValue)
                    {
                        info.CreationTime = created.Value;
                    }

                    if (written.HasValue)
                    {
                        info.LastWriteTime = written.Value;
                    }

                    if (read.HasValue)
                    {
                        info.LastAccessTime = read.Value;
                    }

                    if (endReadOnly)
                    {
                        info.Refresh();
                        info.Attributes = info.Attributes | FileAttributes.ReadOnly;
                    }

                    return true;
                });
        }

        /// <summary>
        /// Nothing to release.
        /// </summary>
        public void Dispose()
        {
        }

        /// <summary>
        /// Describes the host's own file properties: two flags and three dates.
        /// </summary>
        /// <param name="readOnly">
        /// True when the source is open read-only, so nothing can be changed.
        /// </param>
        /// <returns>
        /// The keys and their descriptions, marked as the host's own so other sources' properties
        /// still go into side files.
        /// </returns>
        private static FileSystemCapabilities HostProperties(bool readOnly)
        {
            bool change = !readOnly;

            // Off Windows the hidden flag follows a leading dot in the name; it can be read, not set.
            bool hiddenChanges = change && OperatingSystem.IsWindows();
            OptionDescription[] descriptions = new OptionDescription[]
            {
                new OptionDescription { Id = ReadOnlyKey, Label = "Read-only", Kind = OptionKind.Flag, CanChange = change, Description = "The host refuses to change or delete the file." },
                new OptionDescription { Id = HiddenKey, Label = "Hidden", Kind = OptionKind.Flag, CanChange = hiddenChanges, Description = "File lists of the host leave the file out. Off Windows a name that starts with a dot is hidden, and this cannot be changed here." },
                new OptionDescription { Id = CreatedKey, Label = "Created", Kind = OptionKind.Date, CanChange = change, Description = "When the file was made on this computer, local time." },
                new OptionDescription { Id = LastWrittenKey, Label = "Last written", Kind = OptionKind.Date, CanChange = change, Description = "When the file was last written, local time." },
                new OptionDescription { Id = LastReadKey, Label = "Last read", Kind = OptionKind.Date, CanChange = change, Description = "When the file was last read, local time. Some computers do not keep it up to date." },
            };

            string[] keys = new string[descriptions.Length];
            int writable = 0;
            for (int i = 0; i < descriptions.Length; i++)
            {
                keys[i] = descriptions[i].Id;
                if (descriptions[i].CanChange)
                {
                    writable++;
                }
            }

            string[] writableKeys = new string[writable];
            int w = 0;
            for (int i = 0; i < descriptions.Length; i++)
            {
                if (descriptions[i].CanChange)
                {
                    writableKeys[w++] = descriptions[i].Id;
                }
            }

            return new FileSystemCapabilities
            {
                SupportsExtendedAttributes = true,
                SupportedPropertyKeys = keys,
                WritablePropertyKeys = writableKeys,
                PropertyDescriptions = descriptions,
                HostPropertiesOnly = true,
            };
        }

        /// <summary>
        /// Reads a date written in <see cref="OptionDescription.DateFormat"/> as local time.
        /// </summary>
        /// <param name="value">
        /// The text, already checked.
        /// </param>
        /// <returns>
        /// The date and time.
        /// </returns>
        private static DateTime Date(string value)
        {
            return DateTime.SpecifyKind(DateTime.ParseExact(value, OptionDescription.DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None), DateTimeKind.Local);
        }

        /// <summary>
        /// Gets the file or folder at a path, or refuses with not found.
        /// </summary>
        /// <param name="path">
        /// The source path, normalised.
        /// </param>
        /// <returns>
        /// The file or folder.
        /// </returns>
        private FileSystemInfo Existing(string path)
        {
            string full = Full(path);
            if (Directory.Exists(full))
            {
                return new DirectoryInfo(full);
            }

            if (File.Exists(full))
            {
                return new FileInfo(full);
            }

            throw new FileSourceException(FileSourceError.NotFound, path, "No " + path + ".");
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
