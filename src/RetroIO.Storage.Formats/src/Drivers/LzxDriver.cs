//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.IO;
using RetroIO.Storage.Formats.FileSystems;

namespace RetroIO.Storage.Formats.Drivers
{
    /// <summary>
    /// Reads .lzx archives of the Amiga.
    /// </summary>
    /// <remarks>
    /// Files that are packed together are read too. The last group of them is kept in memory, so reading the files in their order is
    /// fast. An archive that is damaged is opened with the files before the damage.
    /// </remarks>
    public sealed class LzxDriver : AmigaArchiveDriver
    {
        /// <summary>
        /// Gets the text LZX.
        /// </summary>
        public override string FileSystemType => "LZX";

        /// <inheritdoc/>
        private protected override IAmigaArchive OpenArchive(Stream image) => new LzxArchive(image);
    }
}
