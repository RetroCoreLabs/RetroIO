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
using RetroIO.Protocols.Tnfs.Protocol;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;

namespace RetroIO.Storage.Providers.FileSources
{
    /// <summary>
    /// The TNFS kind: a TNFS server, such as one a FujiNet or Spectranet reads from.
    /// </summary>
    public sealed class TnfsFileSourceKind : IFileSourceKind
    {
        /// <summary>
        /// The id of the transport setting: <c>tcp</c> or <c>udp</c>.
        /// </summary>
        public const string TransportId = "transport";

        private static readonly OptionDescription[] s_options =
        {
            ConnectionSettings.Host(),
            ConnectionSettings.Port(TnfsConstants.DEFAULT_PORT),
            new OptionDescription
            {
                Id = TransportId,
                Label = "Transport",
                Description = "TNFS runs over UDP or TCP on the same port; most servers take both.",
                Kind = OptionKind.Choice,
                Default = "tcp",
                Choices = new[] { "tcp", "udp" },
                ChoiceLabels = new[] { "TCP", "UDP" },
            },
            ConnectionSettings.User(string.Empty),
            ConnectionSettings.Password(),
            ConnectionSettings.ReadOnly(),
        };

        /// <inheritdoc/>
        public string Id => "tnfs";

        /// <inheritdoc/>
        public string Name => "TNFS";

        /// <inheritdoc/>
        public string Description => "A TNFS server, the small file server FujiNet and Spectranet machines read from. Nothing is encrypted.";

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
            return await TnfsFileSource.OpenAsync(
                v[ConnectionSettings.HostId],
                int.Parse(v[ConnectionSettings.PortId], CultureInfo.InvariantCulture),
                v[TransportId] == "tcp",
                v[ConnectionSettings.UserId],
                v[ConnectionSettings.PasswordId],
                v[ConnectionSettings.ReadOnlyId] == "true",
                cancellationToken).ConfigureAwait(false);
        }
    }
}
