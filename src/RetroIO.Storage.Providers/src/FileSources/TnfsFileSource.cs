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
using RetroIO.Protocols.Tnfs.Client;
using RetroIO.Protocols.Tnfs.Protocol;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;

namespace RetroIO.Storage.Providers.FileSources
{
    /// <summary>
    /// One mounted TNFS session (the Trivial Network File System of the FujiNet and Spectranet) as
    /// an <see cref="IFileSource"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The TNFS client is synchronous and holds one session, so every call runs on a worker thread,
    /// one at a time; a read stream takes its turn for each read. A read stream holds a server file
    /// handle until it is disposed.
    /// </para>
    /// <para>
    /// Delete, rename and the folder calls are sent as UNLINK, RENAME, MKDIR and RMDIR; a server
    /// that does not take them answers with its error, which comes back as the reason. TNFS has no
    /// file properties.
    /// </para>
    /// </remarks>
    public sealed class TnfsFileSource : FileSourceBase, IFileSource
    {
        private readonly TnfsClient _client;
        private readonly SemaphoreSlim _one = new SemaphoreSlim(1, 1);
        private readonly string _name;
        private readonly bool _readOnly;
        private bool _disposed;

        private TnfsFileSource(TnfsClient client, string name, bool readOnly)
        {
            _client = client;
            _name = name;
            _readOnly = readOnly;
        }

        /// <summary>
        /// Connects to a TNFS server and mounts its root.
        /// </summary>
        /// <param name="host">
        /// The server.
        /// </param>
        /// <param name="port">
        /// The port (TNFS uses 16384).
        /// </param>
        /// <param name="useTcp">
        /// True for TCP, false for UDP.
        /// </param>
        /// <param name="user">
        /// The user name, or empty for none.
        /// </param>
        /// <param name="password">
        /// The password, or empty for none.
        /// </param>
        /// <param name="readOnly">
        /// True to refuse every change.
        /// </param>
        /// <param name="cancellationToken">
        /// Stops the operation.
        /// </param>
        /// <returns>
        /// The mounted source.
        /// </returns>
        /// <exception cref="FileSourceException">
        /// Thrown with the server's reason when the mount is refused or the server does not answer.
        /// </exception>
        public static Task<TnfsFileSource> OpenAsync(string host, int port, bool useTcp, string user, string password, bool readOnly, CancellationToken cancellationToken = default)
        {
            return Task.Run(
                () =>
                {
                    TnfsClient client;
                    try
                    {
                        client = new TnfsClient(host, port, useTcp);
                    }
                    catch (Exception e)
                    {
                        throw new FileSourceException(FileSourceError.Protocol, "/", "Cannot reach the TNFS server " + host + ": " + e.Message, null, e);
                    }

                    TnfsResult<bool> mounted;
                    try
                    {
                        mounted = client.Mount("/", Empty(user), Empty(password));
                    }
                    catch (Exception e)
                    {
                        client.Dispose();
                        throw new FileSourceException(FileSourceError.Protocol, "/", "The TNFS server " + host + " did not answer the mount: " + e.Message, null, e);
                    }

                    if (!mounted.Success)
                    {
                        client.Dispose();
                        throw Failure(mounted.ReturnCode, "/", "The TNFS server refused the mount: " + mounted.ErrorMessage);
                    }

                    return new TnfsFileSource(client, host + ":" + port.ToString(CultureInfo.InvariantCulture), readOnly);
                },
                cancellationToken);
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

            return new FileSourceDescription { Kind = "tnfs", Name = _name, IsReadOnly = _readOnly, Abilities = abilities };
        }

        /// <inheritdoc/>
        public Task<IReadOnlyList<FileMetadata>> ListAsync(string path, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            return RunAsync(
                p,
                () =>
                {
                    // OPENDIRX + READDIRX: one reply carries as many entries as fit, each with its size and
                    // times, so a listing is a few round trips instead of one READDIR plus one STAT per entry.
                    // The server's defaults leave hidden and special entries out (TNFS protocol text,
                    // OPENDIRX; tnfsd src/directory.c _load_directory); both are asked for, so the listing
                    // shows everything the folder holds. The server's sort order is kept.
                    const byte options = TnfsConstants.TNFS_DIROPT_NO_SKIPHIDDEN | TnfsConstants.TNFS_DIROPT_NO_SKIPSPECIAL;
                    TnfsResult<TnfsOpenDirXResult> openX = _client.OpenDirX(p, options, 0, 0, null);
                    if (openX.ReturnCode == TnfsReturnCode.ENOSYS)
                    {
                        // A server that does not know OPENDIRX answers ENOSYS, as tnfsd does for any command
                        // it does not have (src/datagram.c tnfs_badcommand). Such a server is read with
                        // OPENDIR + READDIR, one entry per round trip.
                        return ListWithReadDir(p);
                    }

                    if (!openX.Success)
                    {
                        throw Failure(openX.ReturnCode, p, openX.ErrorMessage);
                    }

                    byte handle = openX.Data!.DirHandle;
                    List<FileMetadata> list = new List<FileMetadata>(openX.Data.EntryCount);
                    try
                    {
                        while (true)
                        {
                            TnfsResult<TnfsReadDirXResult> read = _client.ReadDirX(handle, 0);
                            if (!read.Success)
                            {
                                throw Failure(read.ReturnCode, p, read.ErrorMessage);
                            }

                            TnfsDirEntryExtended[] entries = read.Data!.Entries;
                            for (int i = 0; i < entries.Length; i++)
                            {
                                TnfsDirEntryExtended entry = entries[i];

                                // The folder's own and its parent's entries are not files of the folder.
                                if (entry.Name == "." || entry.Name == "..")
                                {
                                    continue;
                                }

                                list.Add(new FileMetadata
                                {
                                    Name = entry.Name,
                                    Path = Join(p, entry.Name),
                                    Size = entry.Size,
                                    IsDirectory = entry.IsDirectory,
                                    // Seconds from 1970 UTC (TNFS protocol text, READDIRX); kept as UTC (Kind Utc).
                                    ModifiedTime = DateTimeOffset.FromUnixTimeSeconds(entry.ModifiedTime).UtcDateTime,
                                    Attributes = entry.IsHidden ? "H" : null,
                                });
                            }

                            // A reply with no entries that is not marked as the end would ask the same
                            // question again for ever; it is reported instead.
                            if (read.Data.IsEndOfDirectory)
                            {
                                break;
                            }

                            if (entries.Length == 0)
                            {
                                throw new IOException($"TNFS: READDIRX on '{p}' gave no entries and no end of folder");
                            }
                        }
                    }
                    finally
                    {
                        _client.CloseDir(handle);
                    }

                    return (IReadOnlyList<FileMetadata>)list;
                },
                cancellationToken);
        }

        /// <summary>
        /// Lists a folder with OPENDIR + READDIR, for a server that does not have OPENDIRX. READDIR gives only
        /// the name; size, time and folder flag come from one STAT per entry (TnfsDirectoryEntry loads them when
        /// first read).
        /// </summary>
        private IReadOnlyList<FileMetadata> ListWithReadDir(string p)
        {
            TnfsResult<byte> open = _client.OpenDir(p);
            if (!open.Success)
            {
                throw Failure(open.ReturnCode, p, open.ErrorMessage);
            }

            List<FileMetadata> list = new List<FileMetadata>();
            try
            {
                while (true)
                {
                    TnfsResult<TnfsDirectoryEntry?> read = _client.ReadDir(open.Data);
                    if (!read.Success)
                    {
                        // Only end of folder (EOF) ends a listing, and the client turns EOF into success with no
                        // entry; any other answer is a failure, so a folder never comes back silently shorter.
                        throw Failure(read.ReturnCode, p, read.ErrorMessage);
                    }

                    if (read.Data == null)
                    {
                        // End of folder.
                        break;
                    }

                    TnfsDirectoryEntry entry = read.Data;

                    // The folder's own and its parent's entries are not files of the folder.
                    if (entry.Name == "." || entry.Name == "..")
                    {
                        continue;
                    }

                    DateTime modified = entry.GetModifiedDateTime();
                    list.Add(new FileMetadata
                    {
                        Name = entry.Name,
                        Path = Join(p, entry.Name),
                        Size = entry.Size,
                        IsDirectory = entry.IsDirectory,
                        ModifiedTime = modified,
                        Attributes = entry.IsHidden ? "H" : null,
                    });
                }
            }
            finally
            {
                _client.CloseDir(open.Data);
            }

            return list;
        }

        /// <inheritdoc/>
        public Task<FileMetadata?> GetEntryAsync(string path, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            return RunAsync(
                p,
                () =>
                {
                    TnfsResult<TnfsFileStat> stat = _client.Stat(p);
                    if (!stat.Success)
                    {
                        if (stat.ReturnCode == TnfsReturnCode.ENOENT)
                        {
                            return (FileMetadata?)null;
                        }

                        throw Failure(stat.ReturnCode, p, stat.ErrorMessage);
                    }

                    TnfsFileStat s = stat.Data!;
                    return new FileMetadata
                    {
                        Name = p == "/" ? "/" : p.Substring(p.LastIndexOf('/') + 1),
                        Path = p,
                        Size = s.Size,
                        IsDirectory = s.IsDirectory,
                        CreatedTime = DateTimeOffset.FromUnixTimeSeconds(s.CreationTime).UtcDateTime,
                        ModifiedTime = DateTimeOffset.FromUnixTimeSeconds(s.ModifiedTime).UtcDateTime,
                        AccessedTime = DateTimeOffset.FromUnixTimeSeconds(s.AccessTime).UtcDateTime,
                    };
                },
                cancellationToken);
        }

        /// <inheritdoc/>
        public Task<IReadOnlyDictionary<string, string>> GetPropertiesAsync(string path, CancellationToken cancellationToken = default)
        {
            // TNFS has no file properties.
            return Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());
        }

        /// <inheritdoc/>
        public Task<Stream> OpenReadAsync(string path, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            return RunAsync(
                p,
                () =>
                {
                    TnfsResult<ushort> open = _client.Open(p, TnfsOpenFlags.O_RDONLY);
                    if (!open.Success)
                    {
                        throw Failure(open.ReturnCode, p, open.ErrorMessage);
                    }

                    return (Stream)new TnfsReadStream(_client, open.Data, _one);
                },
                cancellationToken);
        }

        /// <inheritdoc/>
        public Task WriteAsync(string path, Stream content, IReadOnlyDictionary<string, string>? properties = null, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            return RunAsync(
                p,
                () =>
                {
                    CheckWritable(p);
                    if (properties != null && properties.Count > 0)
                    {
                        throw new FileSourceException(FileSourceError.NotSupported, p, "TNFS has no file properties.");
                    }

                    // Create or truncate (the TNFS open flags, as tnfsd takes them).
                    TnfsResult<ushort> open = _client.Open(p, TnfsOpenFlags.O_WRONLY | TnfsOpenFlags.O_CREAT | TnfsOpenFlags.O_TRUNC);
                    if (!open.Success)
                    {
                        throw Failure(open.ReturnCode, p, open.ErrorMessage);
                    }

                    try
                    {
                        // One TNFS WRITE carries at most MaxIOSize bytes (tnfsd MAX_IOSZ).
                        byte[] buffer = new byte[TnfsConstants.MaxIOSize];
                        while (true)
                        {
                            int read = content.Read(buffer, 0, buffer.Length);
                            if (read <= 0)
                            {
                                break;
                            }

                            byte[] chunk = read == buffer.Length ? buffer : buffer.AsSpan(0, read).ToArray();
                            TnfsResult<ushort> written = _client.Write(open.Data, chunk);
                            if (!written.Success)
                            {
                                throw Failure(written.ReturnCode, p, written.ErrorMessage);
                            }
                        }
                    }
                    finally
                    {
                        _client.Close(open.Data);
                    }

                    return true;
                },
                cancellationToken);
        }

        /// <inheritdoc/>
        public Task DeleteAsync(string path, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            return Simple(p, () => _client.Unlink(p), cancellationToken);
        }

        /// <inheritdoc/>
        public Task RenameAsync(string fromPath, string toPath, CancellationToken cancellationToken = default)
        {
            string from = NormalizePath(fromPath);
            string to = NormalizePath(toPath);
            return Simple(from, () => _client.Rename(from, to), cancellationToken);
        }

        /// <inheritdoc/>
        public Task CreateFolderAsync(string path, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            return Simple(p, () => _client.MkDir(p), cancellationToken);
        }

        /// <inheritdoc/>
        public Task DeleteFolderAsync(string path, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            return Simple(p, () => _client.RmDir(p), cancellationToken);
        }

        /// <inheritdoc/>
        public Task SetPropertiesAsync(string path, IReadOnlyDictionary<string, string> changes, CancellationToken cancellationToken = default)
        {
            return Task.FromException(new FileSourceException(FileSourceError.NotSupported, NormalizePath(path), "TNFS has no file properties."));
        }

        /// <summary>
        /// Ends the session (UMOUNT) and closes the connection.
        /// </summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _one.Wait();
            try
            {
                if (_client.IsMounted)
                {
                    _client.Unmount();
                }
            }
            finally
            {
                _client.Dispose();
                _one.Release();
                _one.Dispose();
            }
        }

        // The reason for a TNFS return code (the TNFS protocol's error list, from errno).
        private static FileSourceException Failure(TnfsReturnCode code, string path, string message)
        {
            FileSourceError error = code switch
            {
                TnfsReturnCode.ENOENT => FileSourceError.NotFound,
                TnfsReturnCode.ENOTDIR => FileSourceError.NotFound,
                TnfsReturnCode.EEXIST => FileSourceError.AlreadyExists,
                TnfsReturnCode.EACCES => FileSourceError.AccessDenied,
                TnfsReturnCode.EPERM => FileSourceError.AccessDenied,
                TnfsReturnCode.EROFS => FileSourceError.ReadOnly,
                TnfsReturnCode.ENOSPC => FileSourceError.Full,
                TnfsReturnCode.ENOSYS => FileSourceError.NotSupported,
                TnfsReturnCode.EINVAL => FileSourceError.InvalidValue,
                TnfsReturnCode.ENAMETOOLONG => FileSourceError.InvalidValue,
                _ => FileSourceError.Other,
            };
            string text = string.IsNullOrEmpty(message) ? code.ToString() : message;
            return new FileSourceException(error, path, text + " (" + code + ")", (int)code);
        }

        private static string? Empty(string value) => string.IsNullOrEmpty(value) ? null : value;

        private static string Join(string folder, string name) => folder == "/" ? "/" + name : folder + "/" + name;

        private void CheckWritable(string path)
        {
            if (_readOnly)
            {
                throw new FileSourceException(FileSourceError.ReadOnly, path, "The source is open read-only.");
            }
        }

        private Task Simple(string path, Func<TnfsResult<bool>> call, CancellationToken cancellationToken)
        {
            return RunAsync(
                path,
                () =>
                {
                    CheckWritable(path);
                    TnfsResult<bool> result = call();
                    if (!result.Success)
                    {
                        throw Failure(result.ReturnCode, path, result.ErrorMessage);
                    }

                    return true;
                },
                cancellationToken);
        }

        // Runs one client call on a worker thread, one at a time, every failure as a FileSourceException.
        private Task<T> RunAsync<T>(string path, Func<T> work, CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return Task.Run(
                async () =>
                {
                    await _one.WaitAsync(cancellationToken).ConfigureAwait(false);
                    try
                    {
                        return work();
                    }
                    catch (Exception e) when (e is not OperationCanceledException)
                    {
                        if (e is IOException || e is System.Net.Sockets.SocketException || e is TimeoutException)
                        {
                            throw new FileSourceException(FileSourceError.Protocol, path, e.Message, null, e);
                        }

                        throw Translate(e, path, _readOnly);
                    }
                    finally
                    {
                        _one.Release();
                    }
                },
                cancellationToken);
        }

        /// <summary>
        /// Reads an open TNFS file handle, at most <see cref="TnfsConstants.MaxIOSize"/> bytes a
        /// request; closes the handle when disposed.
        /// </summary>
        private sealed class TnfsReadStream : Stream
        {
            private readonly TnfsClient _client;
            private readonly ushort _handle;
            private readonly SemaphoreSlim _one;
            private long _position;
            private bool _disposed;

            public TnfsReadStream(TnfsClient client, ushort handle, SemaphoreSlim one)
            {
                _client = client;
                _handle = handle;
                _one = one;
            }

            public override bool CanRead => true;

            public override bool CanSeek => false;

            public override bool CanWrite => false;

            // TNFS gives no length for an open handle; GetEntryAsync gives the size.
            public override long Length => throw new NotSupportedException("TNFS gives no length for an open file; use the file's entry.");

            public override long Position
            {
                get => _position;
                set => throw new NotSupportedException("This TNFS stream reads forward only.");
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (count <= 0)
                {
                    return 0;
                }

                // A caller may ask for far more than one TNFS READ carries (CopyTo asks for 81920),
                // which would overflow the 16-bit length field; a short read is allowed by Stream.
                int ask = Math.Min(count, TnfsConstants.MaxIOSize);
                TnfsResult<byte[]> result;
                _one.Wait();
                try
                {
                    result = _client.Read(_handle, (ushort)ask);
                }
                finally
                {
                    _one.Release();
                }

                if (!result.Success)
                {
                    if (result.ReturnCode == TnfsReturnCode.EOF)
                    {
                        return 0;
                    }

                    throw new IOException("TNFS read failed: " + result.ErrorMessage + " (" + result.ReturnCode + ")");
                }

                if (result.Data == null || result.Data.Length == 0)
                {
                    return 0;
                }

                int n = Math.Min(result.Data.Length, count);
                Array.Copy(result.Data, 0, buffer, offset, n);
                _position += n;
                return n;
            }

            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException("This TNFS stream reads forward only.");

            public override void Flush()
            {
            }

            public override void SetLength(long value) => throw new NotSupportedException("This TNFS stream is read-only.");

            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException("This TNFS stream is read-only.");

            protected override void Dispose(bool disposing)
            {
                if (!_disposed && disposing)
                {
                    _disposed = true;

                    // A close that fails leaves only a server handle that the session's end frees.
                    _one.Wait();
                    try
                    {
                        _client.Close(_handle);
                    }
                    finally
                    {
                        _one.Release();
                    }
                }

                base.Dispose(disposing);
            }
        }
    }
}
