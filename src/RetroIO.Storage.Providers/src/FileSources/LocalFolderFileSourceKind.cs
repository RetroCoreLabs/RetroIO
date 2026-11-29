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

namespace RetroIO.Storage.Providers.FileSources
{
    /// <summary>
    /// The local kind: a folder on this computer.
    /// </summary>
    public sealed class LocalFolderFileSourceKind : IFileSourceKind
    {
        private static readonly OptionDescription[] s_options =
        {
            new OptionDescription
            {
                Id = ConnectionSettings.PathId,
                Label = "Folder",
                Description = "The folder on this computer to open. Nothing outside it can be reached.",
                Kind = OptionKind.Text,
                Default = string.Empty,
            },
            ConnectionSettings.ReadOnly(),
        };

        /// <inheritdoc/>
        public string Id => "local";

        /// <inheritdoc/>
        public string Name => "Folder on this computer";

        /// <inheritdoc/>
        public string Description => "A folder on this computer's own disks or a mapped network drive.";

        /// <inheritdoc/>
        public FileSourceGroup Group => FileSourceGroup.Local;

        /// <inheritdoc/>
        public bool OfferInFileManager => true;

        /// <inheritdoc/>
        public IReadOnlyList<OptionDescription> ConnectionOptions => s_options;

        /// <inheritdoc/>
        public Task<IFileSource> OpenAsync(IReadOnlyDictionary<string, string> options, CancellationToken cancellationToken = default)
        {
            Dictionary<string, string> v = ConnectionSettings.Resolve(s_options, options);
            try
            {
                return Task.FromResult<IFileSource>(new LocalFolderFileSource(v[ConnectionSettings.PathId], v[ConnectionSettings.ReadOnlyId] == "true"));
            }
            catch (FileSourceException e)
            {
                return Task.FromException<IFileSource>(e);
            }
        }
    }
}
