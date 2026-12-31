//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Collections.Generic;
using RetroIO.Storage.Core;
using RetroIO.Storage.Formats.FileSystems;

namespace RetroIO.Storage.Formats.Drivers
{
    /// <summary>
    /// Recognises .lha and .lzh archives.
    /// </summary>
    public sealed class LhaDriverProvider : FileSystemDriverProviderBase
    {
        private static readonly string[] MachineList = { "Commodore Amiga" };
        private static readonly string[] KnownExtensions = { ".lha", ".lzh" };

        /// <summary>
        /// Gets the text LHA.
        /// </summary>
        public override string FileSystemType => "LHA";

        /// <inheritdoc/>
        public override IReadOnlyList<string> FileExtensions => KnownExtensions;

        /// <inheritdoc/>
        public override string Description => "LhA archive (also WHDLoad installs)";

        /// <inheritdoc/>
        public override IReadOnlyList<string> Machines => MachineList;

        /// <inheritdoc/>
        public override int RequiredHeaderBytes => LhaArchive.HeaderBytes;

        /// <summary>
        /// Looks for a good header.
        /// </summary>
        /// <param name="hints">
        /// The start of the file.
        /// </param>
        /// <returns>
        /// 0.95 when there is one, otherwise 0. The name of the file does not count.
        /// </returns>
        public override float DetectConfidence(DetectionHints hints) => LhaArchive.IsArchive(hints.HeaderBytes) ? 0.95f : 0.0f;

        /// <inheritdoc/>
        public override IFileSystemDriver CreateDriver() => new LhaDriver();
    }
}
