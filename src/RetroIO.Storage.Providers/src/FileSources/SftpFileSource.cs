//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Sftp;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;

namespace RetroIO.Storage.Providers.FileSources
{
    /// <summary>
    /// One SFTP server (file transfer over SSH) as an <see cref="IFileSource"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The server's host key is checked by <see cref="SftpHostKeyPolicy"/> before the login is
    /// sent; a refused key or password gives <see cref="FileSourceError.LoginRefused"/> with the reason.
    /// </para>
    /// <para>
    /// The SSH client is synchronous, so every call runs on a worker thread, one at a time.
    /// </para>
    /// </remarks>
    public sealed class SftpFileSource : FileSourceBase, IFileSource
    {
        private readonly SftpClient _client;
        private readonly SemaphoreSlim _one = new SemaphoreSlim(1, 1);
        private readonly string _root;
        private readonly string _name;
        private readonly bool _readOnly;
        private string? _hostKeyRefusal;
        private bool _disposed;

        private SftpFileSource(SftpClient client, string root, string name, bool readOnly)
        {
            _client = client;
            _root = string.IsNullOrEmpty(root) ? "/" : root;
            _name = name;
            _readOnly = readOnly;
        }

        /// <summary>
        /// Connects and logs in.
        /// </summary>
        /// <param name="host">
        /// The server.
        /// </param>
        /// <param name="port">
        /// The SSH port.
        /// </param>
        /// <param name="user">
        /// The user name.
        /// </param>
        /// <param name="password">
        /// The password, or empty to log in with a key.
        /// </param>
        /// <param name="keyFile">
        /// The private key file, or empty for the user's default key (id_ed25519, id_rsa,
        /// id_ecdsa, id_dsa under .ssh, the order ssh itself uses). Used only with no password.
        /// </param>
        /// <param name="keyPassphrase">
        /// The key's passphrase, or empty.
        /// </param>
        /// <param name="hostKeys">
        /// How the server's host key is checked.
        /// </param>
        /// <param name="root">
        /// The folder on the server that is the source's root.
        /// </param>
        /// <param name="readOnly">
        /// True to refuse every change.
        /// </param>
        /// <param name="cancellationToken">
        /// Stops the operation.
        /// </param>
        /// <returns>
        /// The connected source.
        /// </returns>
        /// <exception cref="FileSourceException">
        /// Thrown when no key is found, the host key is refused, the login is refused or the
        /// server cannot be reached.
        /// </exception>
        public static Task<SftpFileSource> OpenAsync(string host, int port, string user, string password, string keyFile, string keyPassphrase, SftpHostKeyPolicy hostKeys, string root, bool readOnly, CancellationToken cancellationToken = default)
        {
            return Task.Run(
                () =>
                {
                    SftpClient client;
                    if (!string.IsNullOrEmpty(password))
                    {
                        client = new SftpClient(host, port, user, password);
                    }
                    else
                    {
                        string? path = string.IsNullOrEmpty(keyFile) ? FindDefaultPrivateKey() : keyFile;
                        if (path == null)
                        {
                            throw new FileSourceException(FileSourceError.PasswordNeeded, "/", "Give a password or a key file: no key was found under .ssh (id_ed25519, id_rsa, id_ecdsa, id_dsa).");
                        }

                        PrivateKeyFile key;
                        try
                        {
                            key = string.IsNullOrEmpty(keyPassphrase) ? new PrivateKeyFile(path) : new PrivateKeyFile(path, keyPassphrase);
                        }
                        catch (Exception e) when (e is SshException || e is IOException || e is UnauthorizedAccessException)
                        {
                            throw new FileSourceException(FileSourceError.InvalidValue, "/", "The key file " + path + " cannot be read: " + e.Message, null, e);
                        }

                        client = new SftpClient(new ConnectionInfo(host, port, user, new PrivateKeyAuthenticationMethod(user, key)));
                    }

                    client.ConnectionInfo.Timeout = TimeSpan.FromSeconds(30);
                    SftpFileSource source = new SftpFileSource(client, root, host + ":" + port, readOnly);

                    // SSH.NET trusts every host key unless something answers HostKeyReceived.
                    client.HostKeyReceived += (sender, e) =>
                    {
                        SftpHostKeyDecision decision = hostKeys.Evaluate(host, port, e.FingerPrintSHA256);
                        e.CanTrust = decision.Trust;

                        // SSH.NET reports a refused key only as "key exchange failed", so keep the reason.
                        source._hostKeyRefusal = decision.Trust ? null : decision.Reason;
                    };

                    try
                    {
                        client.Connect();
                    }
                    catch (Exception e)
                    {
                        client.Dispose();
                        if (source._hostKeyRefusal != null)
                        {
                            throw new FileSourceException(FileSourceError.AccessDenied, "/", "The host key of " + host + ":" + port + " is refused: " + source._hostKeyRefusal, null, e);
                        }

                        if (e is SshAuthenticationException)
                        {
                            throw new FileSourceException(FileSourceError.LoginRefused, "/", "The server refused the login: " + e.Message, null, e);
                        }

                        throw new FileSourceException(FileSourceError.Protocol, "/", "Cannot connect to " + host + ":" + port + ": " + e.Message, null, e);
                    }

                    return source;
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

            return new FileSourceDescription { Kind = "sftp", Name = _name, IsReadOnly = _readOnly, Abilities = abilities };
        }

        /// <inheritdoc/>
        public Task<IReadOnlyList<FileMetadata>> ListAsync(string path, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            return RunAsync(
                p,
                false,
                () =>
                {
                    List<FileMetadata> list = new List<FileMetadata>();
                    using IEnumerator<ISftpFile> files = _client.ListDirectory(Full(p)).GetEnumerator();
                    while (files.MoveNext())
                    {
                        ISftpFile file = files.Current;
                        if (file.Name == "." || file.Name == "..")
                        {
                            continue;
                        }

                        list.Add(ToMetadata(file, p == "/" ? "/" + file.Name : p + "/" + file.Name));
                    }

                    return (IReadOnlyList<FileMetadata>)list;
                },
                cancellationToken);
        }

        /// <inheritdoc/>
        public Task<FileMetadata?> GetEntryAsync(string path, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            return RunAsync(
                p,
                false,
                () =>
                {
                    try
                    {
                        return (FileMetadata?)ToMetadata(_client.Get(Full(p)), p);
                    }
                    catch (SftpPathNotFoundException)
                    {
                        // Not there is an answer here, not a failure.
                        return null;
                    }
                },
                cancellationToken);
        }

        /// <inheritdoc/>
        public Task<IReadOnlyDictionary<string, string>> GetPropertiesAsync(string path, CancellationToken cancellationToken = default)
        {
            // SFTP gives Unix permissions, owner and group; none are offered as properties yet.
            return Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());
        }

        /// <inheritdoc/>
        public Task<Stream> OpenReadAsync(string path, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            return RunAsync(p, false, () => (Stream)_client.OpenRead(Full(p)), cancellationToken);
        }

        /// <inheritdoc/>
        public Task WriteAsync(string path, Stream content, IReadOnlyDictionary<string, string>? properties = null, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            return RunAsync(
                p,
                true,
                () =>
                {
                    if (properties != null && properties.Count > 0)
                    {
                        throw new FileSourceException(FileSourceError.NotSupported, p, "This SFTP source takes no file properties.");
                    }

                    // Create truncates; OpenWrite would leave the old tail of a longer file.
                    using (Stream target = _client.Create(Full(p)))
                    {
                        content.CopyTo(target);
                    }

                    return true;
                },
                cancellationToken);
        }

        /// <inheritdoc/>
        public Task DeleteAsync(string path, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            return RunAsync(p, true, () => { _client.DeleteFile(Full(p)); return true; }, cancellationToken);
        }

        /// <inheritdoc/>
        public Task RenameAsync(string fromPath, string toPath, CancellationToken cancellationToken = default)
        {
            string from = NormalizePath(fromPath);
            string to = NormalizePath(toPath);
            return RunAsync(from, true, () => { _client.RenameFile(Full(from), Full(to)); return true; }, cancellationToken);
        }

        /// <inheritdoc/>
        public Task CreateFolderAsync(string path, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            return RunAsync(p, true, () => { _client.CreateDirectory(Full(p)); return true; }, cancellationToken);
        }

        /// <inheritdoc/>
        public Task DeleteFolderAsync(string path, CancellationToken cancellationToken = default)
        {
            // RMDIR: the server refuses a folder that is not empty.
            string p = NormalizePath(path);
            return RunAsync(p, true, () => { _client.DeleteDirectory(Full(p)); return true; }, cancellationToken);
        }

        /// <inheritdoc/>
        public Task SetPropertiesAsync(string path, IReadOnlyDictionary<string, string> changes, CancellationToken cancellationToken = default)
        {
            return Task.FromException(new FileSourceException(FileSourceError.NotSupported, NormalizePath(path), "This SFTP source has no changeable file properties."));
        }

        /// <summary>
        /// Closes the connection.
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
                if (_client.IsConnected)
                {
                    _client.Disconnect();
                }
            }
            finally
            {
                _client.Dispose();
                _one.Release();
                _one.Dispose();
            }
        }

        private static FileMetadata ToMetadata(ISftpFile file, string path)
        {
            return new FileMetadata
            {
                Name = file.Name,
                Path = path,
                Size = file.IsDirectory ? 0 : file.Length,
                IsDirectory = file.IsDirectory,
                ModifiedTime = file.LastWriteTime,
                AccessedTime = file.LastAccessTime,
            };
        }

        private static string? FindDefaultPrivateKey()
        {
            string ssh = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh");
            string[] names = { "id_ed25519", "id_rsa", "id_ecdsa", "id_dsa" };
            for (int i = 0; i < names.Length; i++)
            {
                string candidate = System.IO.Path.Combine(ssh, names[i]);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }

            return null;
        }

        private string Full(string path)
        {
            if (path == "/")
            {
                return _root;
            }

            return _root.TrimEnd('/') + path;
        }

        // Runs one client call on a worker thread, one at a time, every failure as a FileSourceException.
        private Task<T> RunAsync<T>(string path, bool changes, Func<T> work, CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (changes && _readOnly)
            {
                return Task.FromException<T>(new FileSourceException(FileSourceError.ReadOnly, path, "The source is open read-only."));
            }

            return Task.Run(
                async () =>
                {
                    await _one.WaitAsync(cancellationToken).ConfigureAwait(false);
                    try
                    {
                        return work();
                    }
                    catch (SftpPathNotFoundException e)
                    {
                        throw new FileSourceException(FileSourceError.NotFound, path, e.Message, null, e);
                    }
                    catch (SftpPermissionDeniedException e)
                    {
                        throw new FileSourceException(FileSourceError.AccessDenied, path, e.Message, null, e);
                    }
                    catch (Exception e) when (e is SshConnectionException || e is SocketException || e is SshOperationTimeoutException)
                    {
                        throw new FileSourceException(FileSourceError.Protocol, path, e.Message, null, e);
                    }
                    catch (SshException e)
                    {
                        // SFTP's general failure (SSH_FX_FAILURE) says nothing more, so the reason is Other.
                        throw new FileSourceException(FileSourceError.Other, path, e.Message, null, e);
                    }
                    catch (Exception e) when (e is not OperationCanceledException && e is not FileSourceException)
                    {
                        throw Translate(e, path, _readOnly);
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
