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
            AddressNumber(
                LocalNetId,
                "Our net number",
                "The Econet net number this computer uses. AUN does not send it: the other end works out who we are from our IP address and UDP port. Set it to the net given to this computer on a real Acorn network, or in BeebEm's AUNMap (0 for a local net). Empty uses 1.",
                0,
                255),
            AddressNumber(
                LocalStationId,
                "Our station number",
                "The Econet station number this computer uses (1 to 254). AUN does not send it: the other end works out who we are from our IP address and UDP port. Set it to the station given to this computer on a real Acorn network, or in BeebEm's AUNMap (for example 101 for the line 0.101 127.0.0.1:10101). Empty uses 1.",
                1,
                254),
            AddressNumber(
                LocalPortId,
                "Our UDP port",
                "The local UDP port this computer sends from and listens on. A real Acorn network and BeebEm answer only a station they know by its IP address and UDP port, so this must be the port given to this computer there (for example 10101 for BeebEm's AUNMap line 0.101 127.0.0.1:10101). Empty uses 50000.",
                1,
                65535),
        };

        /// <summary>
        /// The id of our own Econet net number.
        /// </summary>
        public const string LocalNetId = "local_net";

        /// <summary>
        /// The id of our own Econet station number.
        /// </summary>
        public const string LocalStationId = "local_station";

        /// <summary>
        /// The id of the local UDP port the client sends from.
        /// </summary>
        public const string LocalPortId = "local_port";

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
            ReadLocalAddress(v, out byte localNet, out byte localStation, out int localPort);
            return await EconetFileSource.OpenAsync(
                v[ConnectionSettings.HostId],
                int.Parse(v[ConnectionSettings.PortId], CultureInfo.InvariantCulture),
                v[ConnectionSettings.UserId],
                v[ConnectionSettings.PasswordId],
                localNet,
                localStation,
                localPort,
                cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Reads our own net, station and local UDP port from resolved settings. An empty or missing
        /// setting gives what the client used before these settings existed.
        /// </summary>
        /// <param name="values">
        /// The settings, as <see cref="ConnectionSettings.Resolve"/> returns them.
        /// </param>
        /// <param name="localNet">
        /// Our net number; 1 when empty.
        /// </param>
        /// <param name="localStation">
        /// Our station number; 1 when empty.
        /// </param>
        /// <param name="localPort">
        /// The local UDP port; <see cref="EconetClientConstants.DefaultClientPort"/> when empty.
        /// </param>
        public static void ReadLocalAddress(IReadOnlyDictionary<string, string> values, out byte localNet, out byte localStation, out int localPort)
        {
            ArgumentNullException.ThrowIfNull(values);
            localNet = (byte)ReadNumber(values, LocalNetId, 1);
            localStation = (byte)ReadNumber(values, LocalStationId, 1);
            localPort = ReadNumber(values, LocalPortId, EconetClientConstants.DefaultClientPort);
        }

        private static int ReadNumber(IReadOnlyDictionary<string, string> values, string id, int whenEmpty)
        {
            if (!values.TryGetValue(id, out string? text) || string.IsNullOrEmpty(text))
            {
                return whenEmpty;
            }

            return int.Parse(text, NumberStyles.None, CultureInfo.InvariantCulture);
        }

        // A number setting that may also be left empty. The Number kind refuses an empty value, so
        // these are text with their own check.
        private static OptionDescription AddressNumber(string id, string label, string description, int minimum, int maximum)
        {
            return new OptionDescription
            {
                Id = id,
                Label = label,
                Description = description,
                Kind = OptionKind.Text,
                Default = string.Empty,
                MaxLength = 5,
                FormCheck = value =>
                {
                    if (value.Length == 0)
                    {
                        return null;
                    }

                    if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int number) || number < minimum || number > maximum)
                    {
                        return "must be empty or a whole number from " + minimum.ToString(CultureInfo.InvariantCulture) + " to " + maximum.ToString(CultureInfo.InvariantCulture);
                    }

                    return null;
                },
            };
        }
    }
}
