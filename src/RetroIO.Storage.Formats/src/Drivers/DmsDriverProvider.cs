//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Collections.Generic;
using System.IO;
using RetroIO.Storage.Core;
using RetroIO.Storage.Formats.Images;

namespace RetroIO.Storage.Formats.Drivers
{
    /// <summary>
    /// Packed floppies of the Amiga (.dms), see <see cref="DmsDriver"/>. They are only read.
    /// </summary>
    public sealed class DmsDriverProvider : FileSystemDriverProviderBase
    {
        private const int LargestFile = 2 * 1024 * 1024; // a high density floppy that cannot be packed is 1.8 MB

        private static readonly string[] MachineList = { "Commodore Amiga" };
        private static readonly string[] KnownExtensions = { ".dms" };

        /// <inheritdoc/>
        public override string FileSystemType => "Amiga-DMS";

        /// <inheritdoc/>
        public override IReadOnlyList<string> FileExtensions => KnownExtensions;

        /// <inheritdoc/>
        public override string Description => "Amiga packed floppy images (DMS, only reading)";

        /// <inheritdoc/>
        public override IReadOnlyList<string> Machines => MachineList;

        /// <inheritdoc/>
        public override bool SupportsWrite => false;

        /// <summary>
        /// Looks at the header, and unpacks the floppy to see whether it has files.
        /// </summary>
        /// <param name="hints">
        /// The size of the file and a way to read it.
        /// </param>
        /// <returns>
        /// 0.95 for a .dms file with an AmigaDOS floppy in it, otherwise 0.
        /// </returns>
        public override float DetectConfidence(DetectionHints hints)
        {
            byte[] header = new byte[DmsImage.HeaderBytes];
            if (hints.FileSize is < DmsImage.HeaderBytes or > LargestFile || !hints.TryReadAt(0, header) || !DmsImage.HasHeader(header))
            {
                return 0.0f;
            }

            byte[] file = new byte[hints.FileSize];
            if (!hints.TryReadAt(0, file))
            {
                return 0.0f;
            }

            try
            {
                using IFileSystemDriver driver = CreateDriver();
                driver.Mount(new MemoryStream(file), readOnly: true);
                return 0.95f;
            }
            catch (InvalidDataException)
            {
                return 0.0f;
            }
        }

        /// <inheritdoc/>
        public override IFileSystemDriver CreateDriver() => new DmsDriver();
    }
}
