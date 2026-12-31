//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using RetroIO.Storage.Core;
using RetroIO.Storage.Formats.FileSystems;

namespace RetroIO.Storage.Formats.Drivers
{
    /// <summary>
    /// Recognises .zip archives.
    /// </summary>
    public sealed class ZipDriverProvider : FileSystemDriverProviderBase
    {
        private static readonly string[] KnownExtensions = { ".zip" };

        /// <summary>
        /// Gets the text ZIP.
        /// </summary>
        public override string FileSystemType => "ZIP";

        /// <inheritdoc/>
        public override IReadOnlyList<string> FileExtensions => KnownExtensions;

        /// <inheritdoc/>
        public override string Description => "ZIP archive";

        /// <inheritdoc/>
        public override int RequiredHeaderBytes => ZipTree.HeaderBytes;

        /// <summary>
        /// Looks for the mark at the start.
        /// </summary>
        /// <param name="hints">
        /// The start of the file and its name.
        /// </param>
        /// <returns>
        /// 0.95 for a .zip file with the mark, 0.7 for a file with the mark and another name, otherwise 0. Documents of Word and
        /// programs of Java are such archives too, and a person who opens one seldom wants to see the parts.
        /// </returns>
        public override float DetectConfidence(DetectionHints hints)
        {
            if (!ZipTree.IsArchive(hints.HeaderBytes))
            {
                return 0.0f;
            }

            return string.Equals(hints.FileExtension, KnownExtensions[0], StringComparison.OrdinalIgnoreCase) ? 0.95f : 0.7f;
        }

        /// <inheritdoc/>
        public override IFileSystemDriver CreateDriver() => new ZipDriver();
    }
}
