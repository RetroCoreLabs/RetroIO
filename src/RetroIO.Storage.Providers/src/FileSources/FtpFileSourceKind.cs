//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;

namespace RetroIO.Storage.Providers.FileSources
{
    /// <summary>
    /// The FTP kind, or the FTPS kind (FTP with explicit TLS, RFC 4217).
    /// </summary>
    public sealed class FtpFileSourceKind : IFileSourceKind
    {
        /// <summary>
        /// The id of the FTPS setting that accepts a server certificate that does not check.
        /// </summary>
        public const string AllowInvalidCertificateId = "allow_invalid_certificate";

        private readonly bool _ftps;
        private readonly OptionDescription[] _options;

        /// <summary>
        /// Initializes a new instance of the <see cref="FtpFileSourceKind"/> class.
        /// </summary>
        /// <param name="ftps">
        /// True for the FTPS kind.
        /// </param>
        public FtpFileSourceKind(bool ftps)
        {
            _ftps = ftps;
            List<OptionDescription> options = new List<OptionDescription>
            {
                ConnectionSettings.Host(),
                ConnectionSettings.Port(21),
                ConnectionSettings.User("anonymous"),
                ConnectionSettings.Password(),
                ConnectionSettings.Path(),
                ConnectionSettings.ReadOnly(),
            };
            if (ftps)
            {
                options.Add(new OptionDescription
                {
                    Id = AllowInvalidCertificateId,
                    Label = "Accept any certificate",
                    Description = "Connect even when the server's certificate does not check, such as a self-signed one. The connection is still encrypted, but anyone in between could pose as the server. For this connection only.",
                    Kind = OptionKind.Flag,
                    Default = "false",
                });
            }

            _options = options.ToArray();
        }

        /// <inheritdoc/>
        public string Id => _ftps ? "ftps" : "ftp";

        /// <inheritdoc/>
        public string Name => _ftps ? "FTPS (FTP with TLS)" : "FTP";

        /// <inheritdoc/>
        public string Description => _ftps
            ? "An FTP server that encrypts the connection with TLS (explicit, AUTH TLS)."
            : "An FTP server. Nothing is encrypted, the password included.";

        /// <inheritdoc/>
        public FileSourceGroup Group => FileSourceGroup.Server;

        /// <inheritdoc/>
        public bool OfferInFileManager => true;

        /// <inheritdoc/>
        public IReadOnlyList<OptionDescription> ConnectionOptions => _options;

        /// <inheritdoc/>
        public async Task<IFileSource> OpenAsync(IReadOnlyDictionary<string, string> options, CancellationToken cancellationToken = default)
        {
            Dictionary<string, string> v = ConnectionSettings.Resolve(_options, options);
            bool allowInvalid = _ftps && v[AllowInvalidCertificateId] == "true";
            FtpFileSource source = new FtpFileSource(
                v[ConnectionSettings.HostId],
                int.Parse(v[ConnectionSettings.PortId], CultureInfo.InvariantCulture),
                v[ConnectionSettings.UserId],
                v[ConnectionSettings.PasswordId],
                v[ConnectionSettings.PathId],
                _ftps,
                allowInvalid,
                v[ConnectionSettings.ReadOnlyId] == "true");

            try
            {
                // Connect now, so a wrong host or password shows when the user presses Connect.
                await source.ConnectNowAsync(cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                source.Dispose();
                throw;
            }

            return source;
        }
    }
}
