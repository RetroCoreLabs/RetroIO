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
using FluentFTP;
using FluentFTP.Exceptions;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;

namespace RetroIO.Storage.Providers.FileSources
{
    /// <summary>
    /// One FTP or FTPS connection (RFC 959; FTPS with explicit TLS, RFC 4217) as an
    /// <see cref="IFileSource"/>.
    /// </summary>
    /// <remarks>
    /// The connection opens on the first operation and again after the server drops it. Paths are
    /// below the folder given when it was opened. FTP has no file properties.
    /// </remarks>
    public sealed class FtpFileSource : FileSourceBase, IFileSource
    {
        private readonly AsyncFtpClient _client;
        private readonly string _root;
        private readonly bool _readOnly;
        private readonly string _kind;
        private readonly string _name;
        private bool _disposed;

        /// <summary>
        /// Initializes a new instance of the <see cref="FtpFileSource"/> class. Nothing is sent
        /// until the first operation.
        /// </summary>
        /// <param name="host">
        /// The server.
        /// </param>
        /// <param name="port">
        /// The TCP port.
        /// </param>
        /// <param name="user">
        /// The user name; empty for <c>anonymous</c>.
        /// </param>
        /// <param name="password">
        /// The password.
        /// </param>
        /// <param name="root">
        /// The folder on the server shown as the top.
        /// </param>
        /// <param name="useFtps">
        /// True for FTPS with explicit TLS.
        /// </param>
        /// <param name="allowInvalidCertificate">
        /// True to accept a server certificate that does not check (a self-signed one); for FTPS
        /// only, and only for this connection.
        /// </param>
        /// <param name="readOnly">
        /// True to refuse every change.
        /// </param>
        public FtpFileSource(string host, int port, string user, string password, string root, bool useFtps, bool allowInvalidCertificate, bool readOnly)
        {
            string login = string.IsNullOrEmpty(user) ? "anonymous" : user;
            _client = new AsyncFtpClient(host, login, password ?? string.Empty, port);
            if (useFtps)
            {
                _client.Config.EncryptionMode = FtpEncryptionMode.Explicit;
                _client.Config.ValidateAnyCertificate = allowInvalidCertificate;
            }

            _client.Config.ConnectTimeout = 30000;
            _client.Config.DataConnectionType = FtpDataConnectionType.AutoPassive;
            _root = NormalizePath(root);
            _readOnly = readOnly;
            _kind = useFtps ? "ftps" : "ftp";
            _name = host + ":" + port.ToString(CultureInfo.InvariantCulture)
                + (useFtps && allowInvalidCertificate ? " (certificate not checked)" : string.Empty);
        }

        /// <summary>
        /// Gets the folder on the server the source starts at.
        /// </summary>
        public string Root => _root;

        /// <summary>
        /// Gets a value indicating whether the source refuses changes.
        /// </summary>
        public bool IsReadOnly => _readOnly;

        /// <summary>
        /// Connects and logs in now, instead of on the first operation.
        /// </summary>
        /// <param name="cancellationToken">
        /// Stops the operation.
        /// </param>
        /// <returns>
        /// A task that ends when logged in.
        /// </returns>
        /// <exception cref="FileSourceException">
        /// Thrown with the reason the connection or the login failed.
        /// </exception>
        public async Task ConnectNowAsync(CancellationToken cancellationToken = default)
        {
            try
            {
                await ConnectAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                throw TranslateFtp(e, "/");
            }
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

            return new FileSourceDescription { Kind = _kind, Name = _name, IsReadOnly = _readOnly, Abilities = abilities };
        }

        /// <inheritdoc/>
        public async Task<IReadOnlyList<FileMetadata>> ListAsync(string path, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            try
            {
                await ConnectAsync(cancellationToken).ConfigureAwait(false);
                FtpListItem[] items = await _client.GetListing(Full(p), cancellationToken).ConfigureAwait(false);
                FileMetadata[] list = new FileMetadata[items.Length];
                for (int i = 0; i < items.Length; i++)
                {
                    list[i] = ToMetadata(items[i]);
                }

                return list;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                throw TranslateFtp(e, p);
            }
        }

        /// <inheritdoc/>
        public async Task<FileMetadata?> GetEntryAsync(string path, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            try
            {
                await ConnectAsync(cancellationToken).ConfigureAwait(false);
                FtpListItem? item = await _client.GetObjectInfo(Full(p), token: cancellationToken).ConfigureAwait(false);
                return item == null ? null : ToMetadata(item);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                throw TranslateFtp(e, p);
            }
        }

        /// <inheritdoc/>
        public Task<IReadOnlyDictionary<string, string>> GetPropertiesAsync(string path, CancellationToken cancellationToken = default)
        {
            // FTP has no file properties.
            return Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());
        }

        /// <inheritdoc/>
        public async Task<Stream> OpenReadAsync(string path, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            try
            {
                await ConnectAsync(cancellationToken).ConfigureAwait(false);
                return await _client.OpenRead(Full(p), FtpDataType.Binary, token: cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                throw TranslateFtp(e, p);
            }
        }

        /// <inheritdoc/>
        public async Task WriteAsync(string path, Stream content, IReadOnlyDictionary<string, string>? properties = null, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            CheckWritable(p);
            if (properties != null && properties.Count > 0)
            {
                throw new FileSourceException(FileSourceError.NotSupported, p, "FTP has no file properties.");
            }

            try
            {
                await ConnectAsync(cancellationToken).ConfigureAwait(false);
                await _client.UploadStream(content, Full(p), FtpRemoteExists.Overwrite, createRemoteDir: true, token: cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                throw TranslateFtp(e, p);
            }
        }

        /// <inheritdoc/>
        public async Task DeleteAsync(string path, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            CheckWritable(p);
            try
            {
                await ConnectAsync(cancellationToken).ConfigureAwait(false);
                await _client.DeleteFile(Full(p), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                throw TranslateFtp(e, p);
            }
        }

        /// <inheritdoc/>
        public async Task RenameAsync(string fromPath, string toPath, CancellationToken cancellationToken = default)
        {
            string from = NormalizePath(fromPath);
            string to = NormalizePath(toPath);
            CheckWritable(from);
            try
            {
                await ConnectAsync(cancellationToken).ConfigureAwait(false);

                // RNFR and RNTO (RFC 959 section 4.1.3).
                await _client.Rename(Full(from), Full(to), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                throw TranslateFtp(e, from);
            }
        }

        /// <inheritdoc/>
        public async Task CreateFolderAsync(string path, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            CheckWritable(p);
            try
            {
                await ConnectAsync(cancellationToken).ConfigureAwait(false);
                await _client.CreateDirectory(Full(p), false, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                throw TranslateFtp(e, p);
            }
        }

        /// <inheritdoc/>
        public async Task DeleteFolderAsync(string path, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            CheckWritable(p);
            try
            {
                await ConnectAsync(cancellationToken).ConfigureAwait(false);

                // RMD (RFC 959); the server refuses a folder that is not empty.
                // Not the client's DeleteDirectory, which deletes everything inside first.
                FtpReply reply = await _client.Execute("RMD " + Full(p), cancellationToken).ConfigureAwait(false);
                if (!reply.Success)
                {
                    throw new FileSourceException(FileSourceError.Other, p, "The server refused to delete the folder: " + reply.Code + " " + reply.Message, ReplyCode(reply.Code));
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                throw TranslateFtp(e, p);
            }
        }

        /// <inheritdoc/>
        public Task SetPropertiesAsync(string path, IReadOnlyDictionary<string, string> changes, CancellationToken cancellationToken = default)
        {
            return Task.FromException(new FileSourceException(FileSourceError.NotSupported, NormalizePath(path), "FTP has no file properties."));
        }

        /// <summary>
        /// Closes the connection.
        /// </summary>
        public void Dispose()
        {
            if (!_disposed)
            {
                _disposed = true;
                _client.Dispose();
            }
        }

        private static FileMetadata ToMetadata(FtpListItem item)
        {
            return new FileMetadata
            {
                Name = item.Name,
                Size = item.Size,
                IsDirectory = item.Type == FtpObjectType.Directory,
                ModifiedTime = item.Modified,
            };
        }

        // The three-digit FTP reply code as a number, or null.
        private static int? ReplyCode(string code)
        {
            return int.TryParse(code, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : null;
        }

        // A refused FTP command keeps its reply code. 550 means "file unavailable", which RFC 959
        // gives for both "not found" and "no access", so it is not taken to mean either.
        private FileSourceException TranslateFtp(Exception error, string path)
        {
            // A refused login first: the library's login error is a kind of command error, so
            // tested after that it was never reached and a wrong password came back as Other
            // (measured on vsftpd 3.0.5, reply 530).
            if (error is FtpAuthenticationException login)
            {
                return new FileSourceException(FileSourceError.LoginRefused, path, error.Message, ReplyCode(login.CompletionCode), error);
            }

            if (error is FtpCommandException command)
            {
                return new FileSourceException(FileSourceError.Other, path, error.Message, ReplyCode(command.CompletionCode), error);
            }

            if (error is FtpException || error is IOException || error is System.Net.Sockets.SocketException || error is TimeoutException)
            {
                return new FileSourceException(FileSourceError.Protocol, path, error.Message, null, error);
            }

            return Translate(error, path, _readOnly);
        }

        private void CheckWritable(string path)
        {
            if (_readOnly)
            {
                throw new FileSourceException(FileSourceError.ReadOnly, path, "The source is open read-only.");
            }
        }

        // The server path of a path inside the source.
        private string Full(string path)
        {
            if (path == "/")
            {
                return _root;
            }

            return _root == "/" ? path : _root + path;
        }

        private async Task ConnectAsync(CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_client.IsConnected)
            {
                await _client.Connect(cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
