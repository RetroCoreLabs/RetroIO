//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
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

        /// <summary>
        /// Reads a TNFS address into this kind's settings.
        /// </summary>
        /// <param name="address">
        /// The address: <c>tnfs://user:password@host:port/</c>, where only the host is needed; the
        /// <c>tnfs://</c> start may be left out. A path after the host is ignored, because a TNFS
        /// mount is always the server's top folder.
        /// </param>
        /// <param name="user">
        /// The user name to use when the address names none, or null.
        /// </param>
        /// <param name="password">
        /// The password to use when the address names none, or null.
        /// </param>
        /// <returns>
        /// The settings, by the ids in <see cref="ConnectionOptions"/>; the port is left out when the
        /// address names none, so the kind's own default applies.
        /// </returns>
        /// <exception cref="ArgumentException">
        /// Thrown when the address is empty, has no host, or its port is not a number.
        /// </exception>
        public static Dictionary<string, string> SettingsFromAddress(string address, string? user = null, string? password = null)
        {
            if (string.IsNullOrWhiteSpace(address))
            {
                throw new ArgumentException("A TNFS address is needed.", nameof(address));
            }

            string working = address.Trim();
            if (working.StartsWith("tnfs://", StringComparison.OrdinalIgnoreCase))
            {
                working = working.Substring("tnfs://".Length);
            }

            int at = working.LastIndexOf('@');
            if (at >= 0)
            {
                string userInfo = working.Substring(0, at);
                working = working.Substring(at + 1);
                int colon = userInfo.IndexOf(':');
                user = colon < 0 ? userInfo : userInfo.Substring(0, colon);
                password = colon < 0 ? password : userInfo.Substring(colon + 1);
            }

            int slash = working.IndexOf('/');
            if (slash >= 0)
            {
                working = working.Substring(0, slash);
            }

            Dictionary<string, string> settings = new Dictionary<string, string>(StringComparer.Ordinal);
            int portAt = working.IndexOf(':');
            string host = portAt < 0 ? working : working.Substring(0, portAt);
            if (host.Length == 0)
            {
                throw new ArgumentException("The TNFS address " + address + " names no host.", nameof(address));
            }

            settings[ConnectionSettings.HostId] = host;
            if (portAt >= 0)
            {
                string port = working.Substring(portAt + 1);
                if (!int.TryParse(port, NumberStyles.None, CultureInfo.InvariantCulture, out _))
                {
                    throw new ArgumentException("The port in the TNFS address " + address + " is not a number: " + port, nameof(address));
                }

                settings[ConnectionSettings.PortId] = port;
            }

            if (!string.IsNullOrEmpty(user))
            {
                settings[ConnectionSettings.UserId] = user;
            }

            if (!string.IsNullOrEmpty(password))
            {
                settings[ConnectionSettings.PasswordId] = password;
            }

            return settings;
        }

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
