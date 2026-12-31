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
    /// Recognises cpio archives, plain or packed.
    /// </summary>
    public sealed class CpioDriverProvider : FileSystemDriverProviderBase
    {
        private static readonly string[] MachineList = { "Unix", "Commodore Amiga (Amiga Unix)" };

        // Not .Z: most files with that name hold something else. An archive in one is found by what is in it.
        private static readonly string[] KnownExtensions = { ".cpio" };

        /// <summary>
        /// Gets the text CPIO.
        /// </summary>
        public override string FileSystemType => "CPIO";

        /// <inheritdoc/>
        public override IReadOnlyList<string> FileExtensions => KnownExtensions;

        /// <inheritdoc/>
        public override string Description => "Unix cpio archive (also packed with compress)";

        /// <inheritdoc/>
        public override IReadOnlyList<string> Machines => MachineList;

        /// <summary>
        /// Gets the number of bytes detection reads: a script of 1024 bytes and the mark of the archive after it.
        /// </summary>
        public override int RequiredHeaderBytes => CpioArchive.AfterScript + 6;

        /// <summary>
        /// Looks for the mark of the archive, in the packed data too.
        /// </summary>
        /// <param name="hints">
        /// The start of the file.
        /// </param>
        /// <returns>
        /// 0.95 when it is there, otherwise 0. The name of the file does not count: the files of a tape often have no extension.
        /// </returns>
        public override float DetectConfidence(DetectionHints hints)
        {
            return CpioArchive.IsArchive(hints.HeaderBytes ?? Array.Empty<byte>()) ? 0.95f : 0.0f;
        }

        /// <inheritdoc/>
        public override IFileSystemDriver CreateDriver() => new CpioDriver();
    }
}
