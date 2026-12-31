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
    /// Recognises the boot floppy of Amiga Unix. It starts with the mark of an AmigaDOS disk but is none.
    /// </summary>
    public sealed class AmigaUnixBootDriverProvider : FileSystemDriverProviderBase
    {
        private static readonly string[] MachineList = { "Commodore Amiga (Amiga Unix)" };
        private static readonly string[] KnownExtensions = { ".adf" };

        /// <summary>
        /// Gets the text AMIX-BOOT.
        /// </summary>
        public override string FileSystemType => "AMIX-BOOT";

        /// <inheritdoc/>
        public override IReadOnlyList<string> FileExtensions => KnownExtensions;

        /// <inheritdoc/>
        public override string Description => "Amiga Unix boot floppy";

        /// <inheritdoc/>
        public override IReadOnlyList<string> Machines => MachineList;

        /// <inheritdoc/>
        public override int RequiredHeaderBytes => AmigaUnixBootFloppy.HeaderBytes;

        /// <summary>
        /// Looks for the first program after the Amiga boot block.
        /// </summary>
        /// <param name="hints">
        /// The start of the file and its size.
        /// </param>
        /// <returns>
        /// 0.95 when it is there and fits, otherwise 0.
        /// </returns>
        public override float DetectConfidence(DetectionHints hints) => AmigaUnixBootFloppy.IsBootFloppy(hints.HeaderBytes, hints.FileSize) ? 0.95f : 0.0f;

        /// <inheritdoc/>
        public override IFileSystemDriver CreateDriver() => new AmigaUnixBootDriver();
    }
}
