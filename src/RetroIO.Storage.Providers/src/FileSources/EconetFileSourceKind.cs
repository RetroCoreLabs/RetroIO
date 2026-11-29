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
using RetroIO.Protocols.Econet.Client;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;

namespace RetroIO.Storage.Providers.FileSources
{
    /// <summary>
    /// The Econet kind: an Acorn Econet file server reached over AUN (Econet over UDP). Read-only
    /// for now (see <see cref="EconetFileSource"/>).
    /// </summary>
    public sealed class EconetFileSourceKind : IFileSourceKind
    {
        private static readonly OptionDescription[] s_options =
        {
            ConnectionSettings.Host(),
            ConnectionSettings.Port(EconetClientConstants.DefaultAunUdpPort),
            ConnectionSettings.User(string.Empty),
            ConnectionSettings.Password(),
        };

        /// <inheritdoc/>
        public string Id => "econet";

        /// <inheritdoc/>
        public string Name => "Econet (AUN)";

        /// <inheritdoc/>
        public string Description => "An Acorn Econet file server reached over the network (AUN). Files can be listed and read, not yet saved. Nothing is encrypted.";

        /// <inheritdoc/>
        public FileSourceGroup Group => FileSourceGroup.Server;

        /// <inheritdoc/>
        public bool OfferInFileManager => true;

        /// <inheritdoc/>
        public IReadOnlyList<OptionDescription> ConnectionOptions => s_options;

        /// <inheritdoc/>
        public async Task<IFileSource> OpenAsync(IReadOnlyDictionary<string, string> options, CancellationToken cancellationToken = default)
        {
            Dictionary<string, string> v = ConnectionSettings.Resolve(s_options, options);
            return await EconetFileSource.OpenAsync(
                v[ConnectionSettings.HostId],
                int.Parse(v[ConnectionSettings.PortId], CultureInfo.InvariantCulture),
                v[ConnectionSettings.UserId],
                v[ConnectionSettings.PasswordId],
                cancellationToken).ConfigureAwait(false);
        }
    }
}
