//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;

namespace RetroIO.Storage.Azure
{
    /// <summary>
    /// The Azure kind: one Azure Blob Storage container. Not offered by a file manager such as
    /// RetroCommander (Ronny); a server or tool can still open it.
    /// </summary>
    public sealed class AzureBlobFileSourceKind : IFileSourceKind
    {
        /// <summary>
        /// The id of the connection string setting.
        /// </summary>
        public const string ConnectionStringId = "connection_string";

        /// <summary>
        /// The id of the container setting.
        /// </summary>
        public const string ContainerId = "container";

        private static readonly OptionDescription[] s_options =
        {
            new OptionDescription
            {
                Id = ConnectionStringId,
                Label = "Connection string",
                Description = "The storage account's connection string, from the Azure portal (Access keys). It holds the account key.",
                Kind = OptionKind.Text,
                Default = string.Empty,
                Secret = true,
            },
            new OptionDescription
            {
                Id = ContainerId,
                Label = "Container",
                Description = "The blob container to open. It must already be there.",
                Kind = OptionKind.Text,
                Default = string.Empty,
            },
            ConnectionSettings.ReadOnly(),
        };

        /// <inheritdoc/>
        public string Id => "azure";

        /// <inheritdoc/>
        public string Name => "Azure Blob Storage";

        /// <inheritdoc/>
        public string Description => "A container in an Azure storage account. Folders are only the part of a name before a slash, so there is no making, removing or renaming them.";

        /// <inheritdoc/>
        public FileSourceGroup Group => FileSourceGroup.Server;

        /// <inheritdoc/>
        public bool OfferInFileManager => false;

        /// <inheritdoc/>
        public IReadOnlyList<OptionDescription> ConnectionOptions => s_options;

        /// <inheritdoc/>
        public async Task<IFileSource> OpenAsync(IReadOnlyDictionary<string, string> options, CancellationToken cancellationToken = default)
        {
            Dictionary<string, string> v = ConnectionSettings.Resolve(s_options, options);
            return await AzureBlobFileSource.OpenAsync(v[ConnectionStringId], v[ContainerId], v[ConnectionSettings.ReadOnlyId] == "true", cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Adds this kind to a registry.
        /// </summary>
        /// <param name="registry">
        /// The registry.
        /// </param>
        /// <returns>
        /// The same registry.
        /// </returns>
        public static FileSourceKindRegistry AddTo(FileSourceKindRegistry registry)
        {
            registry.Add(new AzureBlobFileSourceKind());
            return registry;
        }
    }
}
