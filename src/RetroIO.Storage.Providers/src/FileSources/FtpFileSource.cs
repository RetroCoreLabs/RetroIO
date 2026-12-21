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
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FluentFTP;
using FluentFTP.Client.BaseClient;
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
        // How long, in milliseconds, to wait for the server: to connect, for a reply on the
        // command connection, to open a data connection, and for data on it.
        private const int TimeoutMilliseconds = 30000;

        private readonly AsyncFtpClient _client;

        // One command at a time on the shared connection: FTP is one conversation, and two calls
        // at once would read each other's replies.
        private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);
        private readonly string _host;
        private readonly int _port;
        private readonly string _login;
        private readonly string _password;
        private readonly bool _useFtps;
        private readonly bool _allowInvalidCertificate;
        private readonly List<string> _pinnedCertificates = new List<string>();
        private volatile string? _certificateRefusal;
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
            : this(host, port, user, password, root, useFtps, allowInvalidCertificate, null, readOnly)
        {
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="FtpFileSource"/> class that trusts the server certificates
        /// with the given fingerprints. Nothing is sent until the first operation.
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
        /// <param name="certificateFingerprints">
        /// SHA-256 fingerprints of the server certificates to trust (64 hex digits, with or without colons, as
        /// <c>openssl x509 -fingerprint -sha256</c> prints them), or null or empty for none. When given, a
        /// certificate is accepted only if its fingerprint is one of them, whether or not it checks otherwise; a
        /// self-signed certificate can be trusted this way without trusting every certificate.
        /// </param>
        /// <param name="readOnly">
        /// True to refuse every change.
        /// </param>
        /// <exception cref="ArgumentException">
        /// Thrown when a fingerprint is not 64 hex digits, or when fingerprints are given together with
        /// <paramref name="allowInvalidCertificate"/>, which would make them mean nothing.
        /// </exception>
        public FtpFileSource(string host, int port, string user, string password, string root, bool useFtps, bool allowInvalidCertificate, IReadOnlyList<string>? certificateFingerprints, bool readOnly)
        {
            for (int i = 0; certificateFingerprints != null && i < certificateFingerprints.Count; i++)
            {
                _pinnedCertificates.Add(NormalizeFingerprint(certificateFingerprints[i]));
            }

            if (_pinnedCertificates.Count > 0 && allowInvalidCertificate)
            {
                throw new ArgumentException("A Certificate (certificate) cannot be combined with Accept any certificate (allow_invalid_certificate): the fingerprint would be ignored.", nameof(certificateFingerprints));
            }

            _host = host;
            _port = port;
            _login = string.IsNullOrEmpty(user) ? "anonymous" : user;
            _password = password ?? string.Empty;
            _useFtps = useFtps;
            _allowInvalidCertificate = allowInvalidCertificate;
            _client = CreateClient();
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
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await ConnectAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                throw TranslateFtp(e, "/");
            }
            finally
            {
                _gate.Release();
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
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await ConnectAsync(cancellationToken).ConfigureAwait(false);
                FtpListItem[] items = await _client.GetListing(Full(p), cancellationToken).ConfigureAwait(false);
                FileMetadata[] list = new FileMetadata[items.Length];
                for (int i = 0; i < items.Length; i++)
                {
                    list[i] = ToMetadata(items[i], ChildPath(p, items[i].Name));
                }

                return list;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                throw TranslateFtp(e, p);
            }
            finally
            {
                _gate.Release();
            }
        }

        /// <inheritdoc/>
        public async Task<FileMetadata?> GetEntryAsync(string path, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await ConnectAsync(cancellationToken).ConfigureAwait(false);
                FtpListItem? item = await _client.GetObjectInfo(Full(p), token: cancellationToken).ConfigureAwait(false);
                return item == null ? null : ToMetadata(item, p);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                throw TranslateFtp(e, p);
            }
            finally
            {
                _gate.Release();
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
            ObjectDisposedException.ThrowIf(_disposed, this);

            // A file being read keeps its connection busy until the stream is closed, so it gets a
            // connection of its own. On the shared one every other call would wait for the reader,
            // and a copy from this source to itself would never end.
            AsyncFtpClient reader = CreateClient();
            try
            {
                await reader.Connect(cancellationToken).ConfigureAwait(false);
                Stream data = await reader.OpenRead(Full(p), FtpDataType.Binary, token: cancellationToken).ConfigureAwait(false);
                return new OwnedConnectionStream(data, reader);
            }
            catch (Exception e)
            {
                reader.Dispose();
                if (e is OperationCanceledException)
                {
                    throw;
                }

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

            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await ConnectAsync(cancellationToken).ConfigureAwait(false);
                await _client.UploadStream(content, Full(p), FtpRemoteExists.Overwrite, createRemoteDir: true, token: cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                throw TranslateFtp(e, p);
            }
            finally
            {
                _gate.Release();
            }
        }

        /// <inheritdoc/>
        public async Task DeleteAsync(string path, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            CheckWritable(p);
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await ConnectAsync(cancellationToken).ConfigureAwait(false);
                await _client.DeleteFile(Full(p), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                throw TranslateFtp(e, p);
            }
            finally
            {
                _gate.Release();
            }
        }

        /// <inheritdoc/>
        public async Task RenameAsync(string fromPath, string toPath, CancellationToken cancellationToken = default)
        {
            string from = NormalizePath(fromPath);
            string to = NormalizePath(toPath);
            CheckWritable(from);
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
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
            finally
            {
                _gate.Release();
            }
        }

        /// <inheritdoc/>
        public async Task CreateFolderAsync(string path, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            CheckWritable(p);
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await ConnectAsync(cancellationToken).ConfigureAwait(false);
                // MKD (RFC 959), with the server's reply checked. The client's CreateDirectory gave no
                // error when vsftpd 3.0.5 refused it (a folder whose parent was not writable): the
                // call came back as if the folder was made, and only the next write failed.
                FtpReply reply = await _client.Execute("MKD " + Full(p), cancellationToken).ConfigureAwait(false);
                if (!reply.Success)
                {
                    throw new FileSourceException(FileSourceError.Other, p, "The server refused to make the folder: " + reply.Code + " " + reply.Message, ReplyCode(reply.Code));
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                throw TranslateFtp(e, p);
            }
            finally
            {
                _gate.Release();
            }
        }

        /// <inheritdoc/>
        public async Task DeleteFolderAsync(string path, CancellationToken cancellationToken = default)
        {
            string p = NormalizePath(path);
            CheckWritable(p);
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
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
            finally
            {
                _gate.Release();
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
                _gate.Dispose();
            }
        }

        /// <summary>
        /// The path inside the source of an entry in a folder.
        /// </summary>
        /// <param name="folder">
        /// The folder, as a path inside the source.
        /// </param>
        /// <param name="name">
        /// The entry's name.
        /// </param>
        /// <returns>
        /// "/name" at the top, otherwise "folder/name".
        /// </returns>
        internal static string ChildPath(string folder, string name)
        {
            return folder == "/" ? "/" + name : folder + "/" + name;
        }

        /// <summary>
        /// An entry the server listed, as file metadata.
        /// </summary>
        /// <param name="item">
        /// The entry.
        /// </param>
        /// <param name="path">
        /// Its path inside the source; a listing shows only names, so the caller supplies it.
        /// </param>
        /// <returns>
        /// The metadata, with the path set.
        /// </returns>
        internal static FileMetadata ToMetadata(FtpListItem item, string path)
        {
            return new FileMetadata
            {
                Name = item.Name,
                Path = path,
                Size = item.Size,
                IsDirectory = item.Type == FtpObjectType.Directory,
                ModifiedTime = item.Modified,
            };
        }

        /// <summary>
        /// Gives the SHA-256 fingerprint of a certificate as <c>openssl x509 -fingerprint -sha256</c> prints it:
        /// upper-case hex pairs with colons between them.
        /// </summary>
        /// <param name="certificate">
        /// The certificate.
        /// </param>
        /// <returns>
        /// The fingerprint.
        /// </returns>
        public static string Fingerprint(X509Certificate certificate)
        {
            byte[] hash = SHA256.HashData(certificate.GetRawCertData());
            StringBuilder text = new StringBuilder(hash.Length * 3);
            for (int i = 0; i < hash.Length; i++)
            {
                if (i > 0)
                {
                    text.Append(':');
                }

                text.Append(hash[i].ToString("X2", CultureInfo.InvariantCulture));
            }

            return text.ToString();
        }

        // A fingerprint as 64 upper-case hex digits: colons, spaces and an optional "SHA256:" or "sha256 Fingerprint="
        // in front are dropped, so the forms people copy from openssl and from browsers compare equal.
        private static string NormalizeFingerprint(string fingerprint)
        {
            string text = fingerprint.Trim();
            int equals = text.IndexOf('=');
            if (equals >= 0)
            {
                text = text.Substring(equals + 1);
            }

            if (text.StartsWith("SHA256:", StringComparison.OrdinalIgnoreCase))
            {
                text = text.Substring(7);
            }

            StringBuilder hex = new StringBuilder(64);
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == ':' || c == ' ')
                {
                    continue;
                }

                if (!Uri.IsHexDigit(c))
                {
                    throw new ArgumentException("A certificate fingerprint is 64 hex digits (SHA-256), not '" + fingerprint + "'.", nameof(fingerprint));
                }

                hex.Append(char.ToUpperInvariant(c));
            }

            if (hex.Length != 64)
            {
                throw new ArgumentException("A certificate fingerprint is 64 hex digits (SHA-256), not '" + fingerprint + "'.", nameof(fingerprint));
            }

            return hex.ToString();
        }

        // Decides one TLS handshake. With fingerprints given, the certificate must be one of them; without, it must
        // check (chain and name). A refusal is kept, so the error the connection then fails with can say why and
        // give the fingerprint to trust.
        private void OnValidateCertificate(BaseFtpClient control, FtpSslValidationEventArgs e)
        {
            string seen = Fingerprint(e.Certificate);
            string where = _host + ":" + _port.ToString(CultureInfo.InvariantCulture);
            if (_pinnedCertificates.Count > 0)
            {
                e.Accept = _pinnedCertificates.Contains(NormalizeFingerprint(seen));
                if (!e.Accept)
                {
                    _certificateRefusal = "the server presented a certificate with the fingerprint " + seen
                        + ", which is not the one in the Certificate setting (certificate). If the server's certificate was"
                        + " replaced on purpose, put the new fingerprint there.";
                }

                return;
            }

            e.Accept = e.PolicyErrors == SslPolicyErrors.None;
            if (!e.Accept)
            {
                _certificateRefusal = "its certificate does not check (" + e.PolicyErrors + "). Check that this is the"
                    + " certificate of " + where + ", then put its fingerprint " + seen + " in the Certificate setting"
                    + " (certificate), or tick Accept any certificate (allow_invalid_certificate) to skip the check for this"
                    + " connection.";
            }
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
            // A certificate this source refused: the library's error only says it was rejected, so the reason
            // kept by OnValidateCertificate is given instead (as SFTP does for a refused host key).
            string? refusal = _certificateRefusal;
            if (refusal != null)
            {
                _certificateRefusal = null;
                return new FileSourceException(FileSourceError.AccessDenied, path,
                    "The certificate of " + _host + ":" + _port.ToString(CultureInfo.InvariantCulture) + " is refused: " + refusal, null, error);
            }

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

        // A client for this server, not yet connected. Every wait has the same limit.
        // TLS session reuse: the library has no setting for it. On Windows the .NET TLS stream
        // uses the system's TLS, which keeps sessions per server name inside the process and
        // offers them again on the next connection; whether a data connection resumes the
        // command connection's session is decided there, not by anything set here.
        private AsyncFtpClient CreateClient()
        {
            AsyncFtpClient client = new AsyncFtpClient(_host, _login, _password, _port);
            if (_useFtps)
            {
                client.Config.EncryptionMode = FtpEncryptionMode.Explicit;
                client.Config.ValidateAnyCertificate = _allowInvalidCertificate;
                if (!_allowInvalidCertificate)
                {
                    // FluentFTP fires this for each TLS handshake (the command connection and every data
                    // connection), and not at all when ValidateAnyCertificate is set.
                    client.ValidateCertificate += OnValidateCertificate;
                }
            }

            client.Config.ConnectTimeout = TimeoutMilliseconds;
            client.Config.ReadTimeout = TimeoutMilliseconds;
            client.Config.DataConnectionConnectTimeout = TimeoutMilliseconds;
            client.Config.DataConnectionReadTimeout = TimeoutMilliseconds;
            client.Config.DataConnectionType = FtpDataConnectionType.AutoPassive;
            return client;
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

    /// <summary>
    /// A file being read over FTP, together with the connection only it uses. Closing the stream
    /// closes that connection.
    /// </summary>
    internal sealed class OwnedConnectionStream : Stream
    {
        private readonly Stream _inner;
        private readonly AsyncFtpClient _client;
        private bool _closed;

        /// <summary>
        /// Initializes a new instance of the <see cref="OwnedConnectionStream"/> class.
        /// </summary>
        /// <param name="inner">
        /// The file's data.
        /// </param>
        /// <param name="client">
        /// The connection the data comes over.
        /// </param>
        public OwnedConnectionStream(Stream inner, AsyncFtpClient client)
        {
            _inner = inner;
            _client = client;
        }

        /// <inheritdoc/>
        public override bool CanRead => _inner.CanRead;

        /// <inheritdoc/>
        public override bool CanSeek => _inner.CanSeek;

        /// <inheritdoc/>
        public override bool CanWrite => false;

        /// <inheritdoc/>
        public override long Length => _inner.Length;

        /// <inheritdoc/>
        public override long Position
        {
            get => _inner.Position;
            set => _inner.Position = value;
        }

        /// <inheritdoc/>
        public override void Flush()
        {
            // Nothing is written, so there is nothing to send.
        }

        /// <inheritdoc/>
        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);

        /// <inheritdoc/>
        public override int Read(Span<byte> buffer) => _inner.Read(buffer);

        /// <inheritdoc/>
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => _inner.ReadAsync(buffer, offset, count, cancellationToken);

        /// <inheritdoc/>
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => _inner.ReadAsync(buffer, cancellationToken);

        /// <inheritdoc/>
        public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);

        /// <inheritdoc/>
        public override void SetLength(long value) => throw new NotSupportedException();

        /// <inheritdoc/>
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        /// <inheritdoc/>
        protected override void Dispose(bool disposing)
        {
            if (disposing && !_closed)
            {
                _closed = true;

                // The data stream first: closing it reads the server's end-of-transfer reply on
                // the command connection, which must still be open.
                _inner.Dispose();
                _client.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
