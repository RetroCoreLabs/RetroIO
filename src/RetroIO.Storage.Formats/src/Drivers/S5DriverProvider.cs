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
    /// Recognises disks with the "s5" file system of AT&amp;T Unix System V.
    /// </summary>
    public sealed class S5DriverProvider : FileSystemDriverProviderBase
    {
        private static readonly string[] MachineList = { "Commodore Amiga (Amiga Unix)" };
        private static readonly string[] KnownExtensions = { ".adf", ".img" };

        /// <summary>
        /// Gets the text S5.
        /// </summary>
        public override string FileSystemType => "S5";

        /// <inheritdoc/>
        public override IReadOnlyList<string> FileExtensions => KnownExtensions;

        /// <inheritdoc/>
        public override string Description => "Unix System V disk (s5)";

        /// <inheritdoc/>
        public override IReadOnlyList<string> Machines => MachineList;

        /// <inheritdoc/>
        public override int RequiredHeaderBytes => S5FileSystem.HeaderBytes;

        /// <summary>
        /// Looks for the mark and the sizes in the superblock.
        /// </summary>
        /// <param name="hints">
        /// The start of the file and its size.
        /// </param>
        /// <returns>
        /// 0.95 when they are right, otherwise 0. The name of the file does not count.
        /// </returns>
        public override float DetectConfidence(DetectionHints hints) => S5FileSystem.IsS5(hints.HeaderBytes, hints.FileSize) ? 0.95f : 0.0f;

        /// <inheritdoc/>
        public override IFileSystemDriver CreateDriver() => new S5Driver();
    }
}
