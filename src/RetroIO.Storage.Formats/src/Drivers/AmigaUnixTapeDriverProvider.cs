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
    /// Recognises the list of a copied Amiga Unix tape.
    /// </summary>
    public sealed class AmigaUnixTapeDriverProvider : FileSystemDriverProviderBase
    {
        private static readonly string[] MachineList = { "Commodore Amiga (Amiga Unix)" };
        private static readonly string[] KnownExtensions = { ".tape" };

        /// <summary>
        /// Gets the text AMIX-TAPE.
        /// </summary>
        public override string FileSystemType => "AMIX-TAPE";

        /// <inheritdoc/>
        public override IReadOnlyList<string> FileExtensions => KnownExtensions;

        /// <inheritdoc/>
        public override string Description => "Amiga Unix install tape (index.tape)";

        /// <inheritdoc/>
        public override IReadOnlyList<string> Machines => MachineList;

        /// <inheritdoc/>
        public override int RequiredHeaderBytes => 512;

        /// <summary>
        /// Looks at the name, because a list of names has no mark of its own.
        /// </summary>
        /// <param name="hints">
        /// The name and the start of the file.
        /// </param>
        /// <returns>
        /// 0.95 for a text with the name index.tape, otherwise 0.
        /// </returns>
        public override float DetectConfidence(DetectionHints hints)
        {
            return hints.FileName.Equals(AmigaUnixTape.IndexName, StringComparison.OrdinalIgnoreCase) && AmigaUnixTape.IsList(hints.HeaderBytes) ? 0.95f : 0.0f;
        }

        /// <inheritdoc/>
        public override IFileSystemDriver CreateDriver() => new AmigaUnixTapeDriver();
    }
}
