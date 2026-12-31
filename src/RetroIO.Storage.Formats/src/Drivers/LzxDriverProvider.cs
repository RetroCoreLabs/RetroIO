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
    /// Recognises .lzx archives.
    /// </summary>
    public sealed class LzxDriverProvider : FileSystemDriverProviderBase
    {
        private static readonly string[] MachineList = { "Commodore Amiga" };
        private static readonly string[] KnownExtensions = { ".lzx" };

        /// <summary>
        /// Gets the text LZX.
        /// </summary>
        public override string FileSystemType => "LZX";

        /// <inheritdoc/>
        public override IReadOnlyList<string> FileExtensions => KnownExtensions;

        /// <inheritdoc/>
        public override string Description => "LZX archive";

        /// <inheritdoc/>
        public override IReadOnlyList<string> Machines => MachineList;

        /// <inheritdoc/>
        public override int RequiredHeaderBytes => LzxArchive.HeaderBytes;

        /// <summary>
        /// Looks for the text LZX and a good header of a file.
        /// </summary>
        /// <param name="hints">
        /// The start of the file.
        /// </param>
        /// <returns>
        /// 0.95 when they are there, otherwise 0. The name of the file does not count.
        /// </returns>
        public override float DetectConfidence(DetectionHints hints) => LzxArchive.IsArchive(hints.HeaderBytes) ? 0.95f : 0.0f;

        /// <inheritdoc/>
        public override IFileSystemDriver CreateDriver() => new LzxDriver();
    }
}
