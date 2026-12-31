//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Collections.Generic;
using RetroIO.Storage.Core;
using RetroIO.Storage.Formats.Images;

namespace RetroIO.Storage.Formats.Drivers
{
    /// <summary>
    /// Floppy images of the Atari ST with their copy protection (.stx), see <see cref="AtariStxDriver"/>. They are only read.
    /// </summary>
    public sealed class AtariStxDriverProvider : FileSystemDriverProviderBase
    {
        private static readonly string[] MachineList = { "Atari ST" };
        private static readonly string[] KnownExtensions = { ".stx" };

        /// <inheritdoc/>
        public override string FileSystemType => "Atari-STX";

        /// <inheritdoc/>
        public override IReadOnlyList<string> FileExtensions => KnownExtensions;

        /// <inheritdoc/>
        public override string Description => "Atari ST floppy images with copy protection (.stx)";

        /// <inheritdoc/>
        public override IReadOnlyList<string> Machines => MachineList;

        /// <summary>
        /// Looks at the header and at the boot sector.
        /// </summary>
        /// <param name="hints">
        /// A way to read the file.
        /// </param>
        /// <returns>
        /// 0.95 for an .stx file with files of TOS on it, otherwise 0. Many games have none.
        /// </returns>
        public override float DetectConfidence(DetectionHints hints) => StxImage.HasFiles((offset, buffer) => hints.TryReadAt(offset, buffer)) ? 0.95f : 0.0f;

        /// <inheritdoc/>
        public override IFileSystemDriver CreateDriver() => new AtariStxDriver();
    }
}
