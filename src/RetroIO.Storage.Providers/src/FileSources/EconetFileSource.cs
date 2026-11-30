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
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using RetroIO.Protocols.Econet.Client;
using RetroIO.Protocols.Econet.Protocol.FileServer;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;

namespace RetroIO.Storage.Providers.FileSources
{
    /// <summary>
    /// An Acorn Econet file server, reached over AUN (Econet over UDP), as an
    /// <see cref="IFileSource"/>.
    /// </summary>
    /// <remarks>
    /// The AUN client logs in, examines a folder, loads and saves a file, deletes, renames and makes
    /// folders. A file is saved with load and execute address 0. Changing attributes is not in the
    /// client yet (PLAN.md), so it is refused with <see cref="FileSourceError.NotSupported"/>.
    /// </remarks>
    public sealed class EconetFileSource : FileSourceBase, IFileSource
    {
        private readonly AunFileServerClient _client;
        private readonly SemaphoreSlim _one = new SemaphoreSlim(1, 1);
        private readonly string _name;
        private bool _disposed;

        private EconetFileSource(AunFileServerClient client, string name)
        {
            _client = client;
            _name = name;
        }

        /// <summary>
        /// Connects to an Econet file server over AUN and logs in.
        /// </summary>
        /// <param name="host">
        /// The server.
        /// </param>
        /// <param name="port">
        /// The AUN UDP port.
        /// </param>
        /// <param name="user">
        /// The user name.
        /// </param>
        /// <param name="password">
        /// The password, or empty.
        /// </param>
        /// <param name="cancellationToken">
        /// Stops the operation.
        /// </param>
        /// <returns>
        /// The logged-in source.
        /// </returns>
        /// <exception cref="FileSourceException">
        /// Thrown when the server cannot be reached or the login is refused.
        /// </exception>
        public static Task<EconetFileSource> OpenAsync(string host, int port, string user, string password, CancellationToken cancellationToken = default)
        {
            return OpenAsync(host, port, user, password, 1, 1, EconetClientConstants.DefaultClientPort, cancellationToken);
        }

        /// <summary>
        /// Connects to an Econet file server over AUN from a given station and local UDP port, and
        /// logs in.
        /// </summary>
        /// <param name="host">
        /// The server.
        /// </param>
        /// <param name="port">
        /// The AUN UDP port.
        /// </param>
        /// <param name="user">
        /// The user name.
        /// </param>
        /// <param name="password">
        /// The password, or empty.
        /// </param>
        /// <param name="localNet">
        /// Our own net number. AUN does not send it; the server knows us by IP address and UDP port.
        /// </param>
        /// <param name="localStation">
        /// Our own station number. AUN does not send it; the server knows us by IP address and UDP port.
        /// </param>
        /// <param name="localPort">
        /// The local UDP port to send from and listen on.
        /// </param>
        /// <param name="cancellationToken">
        /// Stops the operation.
        /// </param>
        /// <returns>
        /// The logged-in source.
        /// </returns>
        /// <exception cref="FileSourceException">
        /// Thrown when the server cannot be reached, the local port cannot be taken, or the login is refused.
        /// </exception>
        public static Task<EconetFileSource> OpenAsync(string host, int port, string user, string password, byte localNet, byte localStation, int localPort, CancellationToken cancellationToken = default)
        {
            return Task.Run(
                () =>
                {
                    AunFileServerClient client;
                    try
                    {
                        client = new AunFileServerClient(host, port, localNet, localStation, localPort);
                    }
                    catch (Exception e) when (e is SocketException || e is ArgumentException)
                    {
                        throw new FileSourceException(FileSourceError.Protocol, "/", "Cannot reach the Econet server " + host + ": " + e.Message, null, e);
                    }

                    return LogIn(client, user, password, host + ":" + port.ToString(CultureInfo.InvariantCulture));
                },
                cancellationToken);
        }

        /// <summary>
        /// Logs in over a client that is already made (for example one on an in-memory transport).
        /// </summary>
        /// <param name="client">
        /// The client; the source owns it from now on.
        /// </param>
        /// <param name="user">
        /// The user name.
        /// </param>
        /// <param name="password">
        /// The password, or empty.
        /// </param>
        /// <param name="name">
        /// The name the source shows.
        /// </param>
        /// <returns>
        /// The logged-in source.
        /// </returns>
        /// <exception cref="FileSourceException">
        /// Thrown when the login is refused or the server does not answer.
        /// </exception>
        public static EconetFileSource LogIn(AunFileServerClient client, string user, string password, string name)
        {
            try
            {
                client.Login(user, string.IsNullOrEmpty(password) ? null : password);
            }
            catch (Exception e) when (e is IOException || e is SocketException)
            {
                client.Dispose();
                FileSourceError error = e is SocketException ? FileSourceError.Protocol : FileSourceError.AccessDenied;
                throw new FileSourceException(error, "/", "The Econet server refused the login: " + e.Message, null, e);
            }

            return new EconetFileSource(client, name);
        }

        /// <inheritdoc/>
        public FileSourceDescription Describe()
        {
            return new FileSourceDescription
            {
                Kind = "econet",
                Name = _name,
                IsReadOnly = false,
                Abilities = DriverCapabilities.Read | DriverCapabilities.ListDirectory | DriverCapabilities.Subdirectories
                    | DriverCapabilities.Write | DriverCapabilities.Delete | DriverCapabilities.Rename | DriverCapabilities.RenameDirectory
                    | DriverCapabilities.CreateDirectory | DriverCapabilities.DeleteDirectory,
            };
        }

        /// <inheritdoc/>
        public Task<IReadOnlyList<FileMetadata>> ListAsync(string path, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            return RunAsync(
                p,
                () =>
                {
                    AunDirectoryEntry[] entries = _client.ListDirectory(p);
                    List<FileMetadata> list = new List<FileMetadata>(entries.Length);
                    for (int i = 0; i < entries.Length; i++)
                    {
                        list.Add(new FileMetadata
                        {
                            Name = entries[i].Name,
                            Path = p == "/" ? "/" + entries[i].Name : p + "/" + entries[i].Name,
                            Size = entries[i].Size,
                            IsDirectory = entries[i].IsDirectory,
                        });
                    }

                    return (IReadOnlyList<FileMetadata>)list;
                },
                cancellationToken);
        }

        /// <inheritdoc/>
        public async Task<FileMetadata?> GetEntryAsync(string path, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            if (p == "/")
            {
                return new FileMetadata { Name = "/", Path = "/", IsDirectory = true };
            }

            // The client has no single-entry examine, so the entry is found in its folder's list.
            int cut = p.LastIndexOf('/');
            string folder = cut == 0 ? "/" : p.Substring(0, cut);
            string name = p.Substring(cut + 1);
            IReadOnlyList<FileMetadata> list;
            try
            {
                list = await ListAsync(folder, cancellationToken).ConfigureAwait(false);
            }
            catch (FileSourceException e) when (e.Error == FileSourceError.NotFound)
            {
                return null;
            }

            for (int i = 0; i < list.Count; i++)
            {
                // Acorn file names are matched without regard to case.
                if (string.Equals(list[i].Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    return list[i];
                }
            }

            return null;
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
            return RunAsync(p, () => (Stream)new MemoryStream(_client.ReadFile(p), writable: false), cancellationToken);
        }

        /// <inheritdoc/>
        public async Task WriteAsync(string path, Stream content, IReadOnlyDictionary<string, string>? properties = null, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(content);
            string p = NormalizePath(path);
            using MemoryStream all = new MemoryStream();
            await content.CopyToAsync(all, cancellationToken).ConfigureAwait(false);
            byte[] data = all.ToArray();
            await RunAsync(p, () => { _client.WriteFile(p, data); return true; }, cancellationToken).ConfigureAwait(false);
        }

        /// <inheritdoc/>
        public Task DeleteAsync(string path, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            return RunAsync(p, () => { _client.Delete(p); return true; }, cancellationToken);
        }

        /// <inheritdoc/>
        public Task RenameAsync(string fromPath, string toPath, CancellationToken cancellationToken = default)
        {
            string from = NormalizePath(fromPath);
            string to = NormalizePath(toPath);
            return RunAsync(from, () => { _client.Rename(from, to); return true; }, cancellationToken);
        }

        /// <inheritdoc/>
        public Task CreateFolderAsync(string path, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            return RunAsync(p, () => { _client.CreateDirectory(p); return true; }, cancellationToken);
        }

        /// <inheritdoc/>
        public Task DeleteFolderAsync(string path, CancellationToken cancellationToken = default)
        {
            // Delete object (function 20) takes a directory as well as a file.
            string p = NormalizePath(path);
            return RunAsync(p, () => { _client.Delete(p); return true; }, cancellationToken);
        }

        /// <inheritdoc/>
        public Task SetPropertiesAsync(string path, IReadOnlyDictionary<string, string> changes, CancellationToken cancellationToken = default) => Refuse(path);

        /// <summary>
        /// Logs out (BYE) and closes the connection.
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
                _client.Logout();
            }
            finally
            {
                _client.Dispose();
                _one.Release();
                _one.Dispose();
            }
        }

        private static Task Refuse(string path)
        {
            return Task.FromException(new FileSourceException(FileSourceError.NotSupported, path ?? string.Empty, "The AUN client cannot change attributes yet."));
        }

        // The server's return codes (FileServerErrors) as file source errors.
        private static FileSourceError FromServer(byte code)
        {
            switch (code)
            {
                case FileServerErrors.NotFound:
                    return FileSourceError.NotFound;
                case FileServerErrors.InsufficientAccess:
                case FileServerErrors.Locked:
                case FileServerErrors.WrongPassword:
                case FileServerErrors.WhoAreYou:
                    return FileSourceError.AccessDenied;
                case FileServerErrors.BadPath:
                case FileServerErrors.BadAttribute:
                    return FileSourceError.InvalidValue;
                default:
                    return FileSourceError.Other;
            }
        }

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
                    catch (Exception e) when (e is SocketException || e is TimeoutException)
                    {
                        throw new FileSourceException(FileSourceError.Protocol, path, e.Message, null, e);
                    }
                    catch (AunFileServerException e)
                    {
                        throw new FileSourceException(FromServer(e.Code), path, e.Message, null, e);
                    }
                    catch (Exception e) when (e is not OperationCanceledException && e is not FileSourceException)
                    {
                        throw Translate(e, path, true);
                    }
                    finally
                    {
                        _one.Release();
                    }
                },
                cancellationToken);
        }
    }
}
