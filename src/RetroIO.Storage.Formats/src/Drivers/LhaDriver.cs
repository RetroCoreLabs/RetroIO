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
    /// Reads .lha and .lzh archives, such as the installs of WHDLoad for the Amiga.
    /// </summary>
    /// <remarks>
    /// Files packed with lh0 (not packed), lh1 and lh4 to lh7 are read; another method is said when the file is opened. An archive
    /// that is damaged is opened with the files before the damage.
    /// </remarks>
    public sealed class LhaDriver : AmigaArchiveDriver
    {
        /// <summary>
        /// Gets the text LHA.
        /// </summary>
        public override string FileSystemType => "LHA";

        /// <inheritdoc/>
        private protected override IAmigaArchive OpenArchive(Stream image) => new LhaArchive(image);
    }
}
