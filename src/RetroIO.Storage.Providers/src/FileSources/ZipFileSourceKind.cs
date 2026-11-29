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
    /// The zip kind: the files inside a ZIP file on this computer, read-only (<see cref="ZipFileSource"/>).
    /// </summary>
    public sealed class ZipFileSourceKind : IFileSourceKind
    {
        private static readonly OptionDescription[] s_options =
        {
            new OptionDescription
            {
                Id = ConnectionSettings.PathId,
                Label = "ZIP file",
                Description = "The ZIP file on this computer to open. It is read-only: files can be copied out, not in.",
                Kind = OptionKind.Text,
                Default = string.Empty,
            },
        };

        /// <inheritdoc/>
        public string Id => "zip";

        /// <inheritdoc/>
        public string Name => "ZIP file";

        /// <inheritdoc/>
        public string Description => "The files inside a ZIP file on this computer, read-only.";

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
                return Task.FromResult<IFileSource>(new ZipFileSource(v[ConnectionSettings.PathId]));
            }
            catch (FileSourceException e)
            {
                return Task.FromException<IFileSource>(e);
            }
        }
    }
}
