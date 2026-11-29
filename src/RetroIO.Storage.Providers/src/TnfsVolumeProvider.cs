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
using RetroIO.Protocols.Tnfs.Client;
using RetroIO.Protocols.Tnfs.Protocol;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;
using RetroIO.Storage.Providers.FileSources;

namespace RetroIO.Storage.Providers
{
    /// <summary>
    /// TNFS volume provider implementing IVolumeProvider.
    /// Provides access to TNFS servers (Trivial Network File System for retro computers).
    /// </summary>
    /// <remarks>
    /// TNFS is a lightweight network filesystem protocol designed for 8-bit computers.
    /// It uses UDP for transport and provides basic file operations.
    ///
    /// Key Features:
    /// - UDP-based protocol optimized for low-overhead operation
    /// - Simple request/response pattern
    /// - Direct file access (no filesystem driver layer needed)
    /// - Read-only access typical for public servers (write support varies)
    ///
    /// Usage:
    ///   var provider = new TnfsVolumeProvider();
    ///   var mount = provider.Mount("fujinet.online", "fujinet-public", readOnly: true);
    ///   var files = provider.ListDirectory(context, "/ATARI");
    ///   var data = provider.ReadFile(context, "/ATARI/GAMES/PITFALL.ATR");
    /// </remarks>
    public sealed class TnfsVolumeProvider : IVolumeProvider
    {
        private readonly Dictionary<string, TnfsMount> _mounts;
        private bool _disposed;

        /// <summary>
        /// Initializes a new TNFS volume provider.
        /// </summary>
        public TnfsVolumeProvider()
        {
            _mounts = new Dictionary<string, TnfsMount>(StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Volume type identifier for TNFS.
        /// </summary>
        public string Type => "tnfs";

        // VFS Properties
        /// <summary>
        /// Gets the URI schemes this provider handles, tnfs.
        /// </summary>
        public string[] SupportedSchemes => new[] { "tnfs" };
        /// <summary>
        /// Gets whether the volumes are remote, which is true.
        /// </summary>
        public bool IsRemote => true;

        /// <summary>
        /// Validates whether a mount entry can be restored by this provider.
        /// TNFS is a network resource, so no local file validation is needed.
        /// </summary>
        /// <param name="entry">
        /// Mount configuration entry to validate
        /// </param>
        /// <param name="errorMessage">
        /// Error message if validation fails, or null if successful
        /// </param>
        /// <returns>
        /// True if mount can be restored, false otherwise
        /// </returns>
        public bool CanRestore(UnifiedMountEntry entry, out string? errorMessage)
        {
            errorMessage = null;
            return true;
        }

        /// <summary>
        /// Mounts a volume from a unified configuration entry.
        /// </summary>
        /// <param name="entry">
        /// Mount configuration entry containing all parameters
        /// </param>
        /// <returns>
        /// Information about the mounted volume
        /// </returns>
        public MountInfo MountFromConfig(UnifiedMountEntry entry)
        {
            string uri = entry.SourceUri;
            if (uri.StartsWith("tnfs://", StringComparison.OrdinalIgnoreCase))
            {
                uri = uri.Substring(7);
            }
            if (uri.EndsWith("/"))
            {
                uri = uri.Substring(0, uri.Length - 1);
            }

            ParseTnfsUri(uri, entry.Username, entry.Password, out string server, out int port, out string? username, out string? password);
            return Mount(server, port, entry.VolumeId, entry.IsReadOnly, username, password);
        }

        /// <summary>
        /// Mounts a TNFS server filesystem.
        /// </summary>
        /// <param name="uri">
        /// TNFS server address (hostname or hostname:port, optional user:pass@)
        /// </param>
        /// <param name="volumeId">
        /// Unique volume identifier
        /// </param>
        /// <param name="readOnly">
        /// Read-only flag (most public TNFS servers are read-only)
        /// </param>
        /// <returns>
        /// Mount information
        /// </returns>
        public MountInfo Mount(string uri, string volumeId, bool readOnly)
        {
            ParseTnfsUri(uri, null, null, out string server, out int port, out string? username, out string? password);
            return Mount(server, port, volumeId, readOnly, username, password);
        }

        /// <summary>
        /// Mounts a TNFS server with optional authentication credentials.
        /// </summary>
        public MountInfo Mount(
            string server,
            int port,
            string volumeId,
            bool readOnly,
            string? username,
            string? password)
        {
            if (string.IsNullOrEmpty(server))
            {
                throw new ArgumentException("Server cannot be null or empty.", nameof(server));
            }

            if (string.IsNullOrEmpty(volumeId))
            {
                throw new ArgumentException("Volume ID cannot be null or empty.", nameof(volumeId));
            }

            if (_mounts.ContainsKey(volumeId))
            {
                throw new ArgumentException($"Volume ID '{volumeId}' is already mounted.");
            }

            // The session itself is the one TnfsFileSource; this provider only keeps the mounts.
            TnfsFileSource source;
            try
            {
                source = TnfsFileSource.OpenAsync(server, port, true, username ?? string.Empty, password ?? string.Empty, readOnly).GetAwaiter().GetResult();
            }
            catch (FileSourceException e)
            {
                throw new IOException($"Failed to mount TNFS server '{server}': {e.Message}", e);
            }

            // Create mount entry
            TnfsMount mount = new TnfsMount
            {
                VolumeId = volumeId,
                Server = server,
                Port = port,
                Source = source,
                ReadOnly = readOnly,
                MountedAt = DateTime.UtcNow
            };

            _mounts[volumeId] = mount;

            // Return mount info
            return new MountInfo
            {
                VolumeId = volumeId,
                FileSystemType = "TNFS",
                VolumeLabel = server,
                IsReadOnly = readOnly,
                HasBlockAccess = false, // TNFS is file-based
                SourceUri = $"tnfs://{server}:{port}/",
                Type = Type,
                TotalSize = null, // TNFS doesn't always provide this
                FreeSpace = null
            };
        }

        /// <summary>
        /// Unmounts a TNFS volume.
        /// </summary>
        /// <param name="volumeId">
        /// Volume identifier
        /// </param>
        public void Unmount(string volumeId)
        {
            if (!_mounts.TryGetValue(volumeId, out TnfsMount? mount))
            {
                throw new ArgumentException($"Volume ID '{volumeId}' is not mounted.");
            }

            mount.Source.Dispose();
            _mounts.Remove(volumeId);
        }

        /// <summary>
        /// Gets mount information for a volume.
        /// </summary>
        /// <param name="volumeId">
        /// Volume identifier
        /// </param>
        /// <returns>
        /// Mount information or null if not found
        /// </returns>
        public MountInfo? GetMountInfo(string volumeId)
        {
            if (!_mounts.TryGetValue(volumeId, out TnfsMount? mount))
            {
                return null;
            }

            return new MountInfo
            {
                VolumeId = mount.VolumeId,
                FileSystemType = "TNFS",
                VolumeLabel = mount.Server,
                IsReadOnly = mount.ReadOnly,
                HasBlockAccess = false,
                SourceUri = $"tnfs://{mount.Server}:{mount.Port}/",
                Type = Type,
                TotalSize = null,
                FreeSpace = null
            };
        }

        /// <summary>
        /// Lists all mounted TNFS volumes.
        /// </summary>
        /// <returns>
        /// Array of mount information
        /// </returns>
        public MountInfo[] ListMounts()
        {
            MountInfo[] mounts = new MountInfo[_mounts.Count];
            int index = 0;

            Dictionary<string, TnfsMount>.Enumerator enumerator = _mounts.GetEnumerator();
            while (enumerator.MoveNext())
            {
                TnfsMount mount = enumerator.Current.Value;
                mounts[index++] = new MountInfo
                {
                    VolumeId = mount.VolumeId,
                    FileSystemType = "TNFS",
                    VolumeLabel = mount.Server,
                    IsReadOnly = mount.ReadOnly,
                    HasBlockAccess = false,
                    SourceUri = $"tnfs://{mount.Server}:{mount.Port}/",
                    Type = Type,
                    TotalSize = null,
                    FreeSpace = null
                };
            }
            enumerator.Dispose();

            return mounts;
        }

        /// <summary>
        /// Reads a whole file from the TNFS server.
        /// </summary>
        /// <param name="context">
        /// URN context
        /// </param>
        /// <param name="path">
        /// File path on TNFS server
        /// </param>
        /// <returns>
        /// File contents
        /// </returns>
        public byte[] ReadFile(UrnContext context, string path)
        {
            TnfsMount mount = GetMount(context.VolumeId);
            using Stream stream = LegacyCalls.Wait(() => mount.Source.OpenReadAsync(path));
            using MemoryStream ms = new MemoryStream();
            stream.CopyTo(ms);
            return ms.ToArray();
        }

        /// <summary>
        /// Writes a file to the TNFS server.
        /// </summary>
        /// <param name="context">
        /// URN context
        /// </param>
        /// <param name="path">
        /// File path
        /// </param>
        /// <param name="data">
        /// Data to write
        /// </param>
        public void WriteFile(UrnContext context, string path, byte[] data)
        {
            using MemoryStream ms = new MemoryStream(data ?? Array.Empty<byte>());
            WriteAsync(context, path, ms, CancellationToken.None).GetAwaiter().GetResult();
        }

        /// <summary>
        /// Deletes a file on the TNFS server (UNLINK).
        /// </summary>
        /// <param name="context">
        /// URN context
        /// </param>
        /// <param name="path">
        /// File path
        /// </param>
        /// <exception cref="UnauthorizedAccessException">
        /// Thrown when the volume or the context is read-only.
        /// </exception>
        public void DeleteFile(UrnContext context, string path)
        {
            TnfsMount mount = GetMount(context.VolumeId);
            if (mount.ReadOnly || context.ReadOnly)
            {
                throw new UnauthorizedAccessException("Volume is mounted read-only.");
            }

            LegacyCalls.Wait(() => mount.Source.DeleteAsync(path));
        }

        /// <summary>
        /// Lists a folder on the TNFS server; the folder's own . and .. entries are left out.
        /// </summary>
        /// <param name="context">
        /// URN context
        /// </param>
        /// <param name="path">
        /// Directory path
        /// </param>
        /// <returns>
        /// Array of directory entries
        /// </returns>
        public DirectoryEntry[] ListDirectory(UrnContext context, string path)
        {
            TnfsMount mount = GetMount(context.VolumeId);
            IReadOnlyList<FileMetadata> items = LegacyCalls.Wait(() => mount.Source.ListAsync(path));
            DirectoryEntry[] entries = new DirectoryEntry[items.Count];
            for (int i = 0; i < items.Count; i++)
            {
                entries[i] = new DirectoryEntry { Name = items[i].Name, Metadata = items[i] };
            }

            return entries;
        }

        /// <summary>
        /// Gets file or folder metadata.
        /// </summary>
        /// <param name="context">
        /// URN context
        /// </param>
        /// <param name="path">
        /// Path to file or directory
        /// </param>
        /// <returns>
        /// File metadata or null if not found
        /// </returns>
        public FileMetadata? GetMetadata(UrnContext context, string path)
        {
            TnfsMount mount = GetMount(context.VolumeId);
            FileMetadata? metadata = LegacyCalls.Wait(() => mount.Source.GetEntryAsync(path));
            if (metadata != null && mount.ReadOnly)
            {
                metadata.SetProperty("ReadOnly", true);
            }

            return metadata;
        }

        /// <summary>
        /// TNFS does not support block-level access.
        /// </summary>
        public int ReadBlock(UrnContext context, BlockAddress address, Span<byte> buffer)
        {
            throw new NotSupportedException("TNFS does not support block-level access. Use file-level operations.");
        }

        /// <summary>
        /// TNFS does not support block-level access.
        /// </summary>
        public void WriteBlock(UrnContext context, BlockAddress address, ReadOnlySpan<byte> data)
        {
            throw new NotSupportedException("TNFS does not support block-level access. Use file-level operations.");
        }

        /// <summary>
        /// TNFS does not provide block device information.
        /// </summary>
        public BlockDeviceInfo? GetBlockDeviceInfo(UrnContext context)
        {
            return null; // TNFS is file-based, not block-based
        }

        // ==================== VFS Async Methods ====================

        /// <summary>
        /// Opens a file on the TNFS server for reading and returns a stream over the open file.
        /// </summary>
        /// <param name="context">
        /// The context that names the volume.
        /// </param>
        /// <param name="path">
        /// The path of the file.
        /// </param>
        /// <param name="cancellationToken">
        /// A token that is not used.
        /// </param>
        /// <returns>
        /// A task with the stream.
        /// </returns>
        /// <exception cref="System.ArgumentException">
        /// Thrown when the volume is not found.
        /// </exception>
        /// <exception cref="System.IO.FileNotFoundException">
        /// Thrown when the server reports that the file does not exist.
        /// </exception>
        /// <exception cref="System.IO.IOException">
        /// Thrown when the server cannot open the file for another reason.
        /// </exception>
        public Task<Stream> OpenReadAsync(UrnContext context, string path, CancellationToken cancellationToken)
        {
            return LegacyCalls.Await(() => GetMount(context.VolumeId).Source.OpenReadAsync(path, cancellationToken));
        }

        /// <summary>
        /// Writes a stream to a file on the TNFS server.
        /// </summary>
        /// <param name="context">
        /// The context that names the volume.
        /// </param>
        /// <param name="path">
        /// The path of the file.
        /// </param>
        /// <param name="data">
        /// The stream with the content to write.
        /// </param>
        /// <param name="cancellationToken">
        /// Stops the operation.
        /// </param>
        /// <returns>
        /// A task that completes when the file is written.
        /// </returns>
        /// <exception cref="UnauthorizedAccessException">
        /// Thrown, through the task, when the volume or the context is read-only.
        /// </exception>
        public Task WriteAsync(UrnContext context, string path, Stream data, CancellationToken cancellationToken)
        {
            TnfsMount mount = GetMount(context.VolumeId);
            if (mount.ReadOnly || context.ReadOnly)
            {
                return Task.FromException(new UnauthorizedAccessException("Volume is mounted read-only."));
            }

            return LegacyCalls.Await(() => mount.Source.WriteAsync(path, data, null, cancellationToken));
        }

        /// <summary>
        /// Lists a directory.
        /// </summary>
        /// <param name="context">
        /// The context that names the volume.
        /// </param>
        /// <param name="path">
        /// The path of the directory.
        /// </param>
        /// <param name="cancellationToken">
        /// Not used.
        /// </param>
        /// <returns>
        /// A task with the directory entries.
        /// </returns>
        public Task<DirectoryEntry[]> ListDirectoryAsync(UrnContext context, string path, CancellationToken cancellationToken)
        {
            return Task.Run(() => ListDirectory(context, path), cancellationToken);
        }

        /// <summary>
        /// Gets metadata.
        /// </summary>
        /// <param name="context">
        /// The context that names the volume.
        /// </param>
        /// <param name="path">
        /// The path of the file or directory.
        /// </param>
        /// <param name="cancellationToken">
        /// Not used.
        /// </param>
        /// <returns>
        /// A task with the metadata, or null.
        /// </returns>
        public Task<FileMetadata?> GetMetadataAsync(UrnContext context, string path, CancellationToken cancellationToken)
        {
            return Task.Run(() => GetMetadata(context, path), cancellationToken);
        }

        // Helper methods

        private TnfsMount GetMount(string volumeId)
        {
            if (!_mounts.TryGetValue(volumeId, out TnfsMount? mount))
            {
                throw new ArgumentException($"Volume ID '{volumeId}' is not mounted.");
            }
            return mount;
        }

        private static void ParseTnfsUri(
            string uri,
            string? configUsername,
            string? configPassword,
            out string server,
            out int port,
            out string? username,
            out string? password)
        {
            if (string.IsNullOrEmpty(uri))
                throw new ArgumentException("URI cannot be null or empty.", nameof(uri));

            string working = uri;
            username = configUsername;
            password = configPassword;

            // Accept an optional "tnfs://" scheme so the natural URI form (tnfs://host:port/) works, not
            // just the bare "host[:port]". Stripped before the '@' auth split so credentials are still
            // parsed. The trailing "/path" is removed later (after the host is isolated) — the TNFS mount
            // is always the server root, so any path component is advisory.
            if (working.StartsWith("tnfs://", StringComparison.OrdinalIgnoreCase))
                working = working.Substring("tnfs://".Length);

            if (working.Contains('@'))
            {
                string[] authParts = working.Split('@', 2);
                string userInfo = authParts[0];
                working = authParts[1];

                if (userInfo.Contains(':'))
                {
                    string[] credentials = userInfo.Split(':', 2);
                    username = credentials[0];
                    password = credentials[1];
                }
                else
                {
                    username = userInfo;
                }
            }

            // Drop any trailing "/path" now that credentials are handled — leaves "host[:port]".
            int pathSlash = working.IndexOf('/');
            if (pathSlash >= 0)
                working = working.Substring(0, pathSlash);

            port = TnfsConstants.DEFAULT_PORT;
            if (working.Contains(':'))
            {
                string[] parts = working.Split(':');
                server = parts[0];
                if (parts.Length > 1 && int.TryParse(parts[1], out int parsedPort))
                    port = parsedPort;
            }
            else
            {
                server = working;
            }
        }

        /// <summary>
        /// Dispose resources and unmount all volumes.
        /// </summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            // Unmount all volumes
            string[] volumeIds = new string[_mounts.Count];
            int index = 0;
            Dictionary<string, TnfsMount>.Enumerator enumerator = _mounts.GetEnumerator();
            while (enumerator.MoveNext())
            {
                volumeIds[index++] = enumerator.Current.Key;
            }
            enumerator.Dispose();

            for (int i = 0; i < volumeIds.Length; i++)
            {
                Unmount(volumeIds[i]);
            }

            _disposed = true;
        }

        /// <summary>
        /// Internal mount tracking structure.
        /// </summary>
        private sealed class TnfsMount
        {
            public string VolumeId { get; set; } = string.Empty;
            public string Server { get; set; } = string.Empty;
            public int Port { get; set; }
            public TnfsFileSource Source { get; set; } = null!;
            public bool ReadOnly { get; set; }
            public DateTime MountedAt { get; set; }
        }
    }
}
