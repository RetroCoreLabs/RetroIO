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
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;

namespace RetroIO.Storage.Providers.FileSources
{
    /// <summary>
    /// The SFTP kind: a server reached over SSH, with a password or a key, and its host key checked.
    /// </summary>
    public sealed class SftpFileSourceKind : IFileSourceKind
    {
        /// <summary>
        /// The id of the key file setting.
        /// </summary>
        public const string KeyFileId = "key_file";

        /// <summary>
        /// The id of the key passphrase setting.
        /// </summary>
        public const string KeyPassphraseId = "key_passphrase";

        /// <summary>
        /// The id of the host key check setting: <c>strict</c>, <c>accept-new</c> or <c>off</c>.
        /// </summary>
        public const string HostKeyCheckId = "host_key_check";

        /// <summary>
        /// The id of the pinned host key setting: SHA-256 fingerprints, comma separated.
        /// </summary>
        public const string HostKeyId = "host_key";

        private static readonly OptionDescription[] s_options =
        {
            ConnectionSettings.Host(),
            ConnectionSettings.Port(22),
            ConnectionSettings.User(Environment.UserName),
            ConnectionSettings.Password(),
            new OptionDescription
            {
                Id = KeyFileId,
                Label = "Key file",
                Description = "The private key to log in with when no password is given. Empty uses the first of id_ed25519, id_rsa, id_ecdsa and id_dsa in the user's .ssh folder.",
                Kind = OptionKind.Text,
                Default = string.Empty,
            },
            new OptionDescription
            {
                Id = KeyPassphraseId,
                Label = "Key passphrase",
                Description = "The passphrase of the key file, if it has one.",
                Kind = OptionKind.Text,
                Default = string.Empty,
                Secret = true,
            },
            new OptionDescription
            {
                Id = HostKeyCheckId,
                Label = "Host key check",
                Description = "How the server's identity is checked. Strict connects only to a server whose key is already known or given below. Trust the first time remembers a new server's key and refuses it if it later changes. Off trusts any server, so anyone in between could pose as it.",
                Kind = OptionKind.Choice,
                Default = "strict",
                Choices = new[] { "strict", "accept-new", "off" },
                ChoiceLabels = new[] { "Strict", "Trust the first time", "Off" },
            },
            new OptionDescription
            {
                Id = HostKeyId,
                Label = "Host key",
                Description = "The server key's SHA-256 fingerprint, as ssh prints it (SHA256:...). Several can be given, comma separated. When given, only these are accepted.",
                Kind = OptionKind.Text,
                Default = string.Empty,
            },
            ConnectionSettings.Path(),
            ConnectionSettings.ReadOnly(),
        };

        /// <inheritdoc/>
        public string Id => "sftp";

        /// <inheritdoc/>
        public string Name => "SFTP";

        /// <inheritdoc/>
        public string Description => "A server reached over SSH. Everything is encrypted, and the server's identity is checked by its host key.";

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
            SftpHostKeyMode mode = v[HostKeyCheckId] switch
            {
                "accept-new" => SftpHostKeyMode.AcceptNew,
                "off" => SftpHostKeyMode.Off,
                _ => SftpHostKeyMode.Strict,
            };
            string[] pins = v[HostKeyId].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            SftpHostKeyPolicy policy;
            try
            {
                // The user set these in the kind's settings, so the messages name those settings.
                policy = new SftpHostKeyPolicy(mode, pins, null, namedBySettings: true);
            }
            catch (ArgumentException e)
            {
                throw new FileSourceException(FileSourceError.InvalidValue, "/", e.Message, null, e);
            }

            return await SftpFileSource.OpenAsync(
                v[ConnectionSettings.HostId],
                int.Parse(v[ConnectionSettings.PortId], CultureInfo.InvariantCulture),
                v[ConnectionSettings.UserId],
                v[ConnectionSettings.PasswordId],
                v[KeyFileId],
                v[KeyPassphraseId],
                policy,
                v[ConnectionSettings.PathId],
                v[ConnectionSettings.ReadOnlyId] == "true",
                cancellationToken).ConfigureAwait(false);
        }
    }
}
