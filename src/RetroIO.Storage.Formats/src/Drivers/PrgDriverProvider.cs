//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using RetroIO.Storage.Core;

namespace RetroIO.Storage.Formats.Drivers
{
    /// <summary>
    /// Provider for raw Commodore PRG program files (2-byte load address + program). PRG has no
    /// magic signature, so detection relies on the .prg extension. P00-wrapped files are deferred to
    /// the P00 provider.
    /// </summary>
    public sealed class PrgDriverProvider : FileSystemDriverProviderBase
    {
        // The machines this format's disks come from, shown to users.
        private static readonly string[] MachineList = new[] { "Commodore 8-bit computers" };

        // The one extension list for this format: detection below uses it, and programs read it
        // through FileExtensions (for example to link these files to themselves).
        private static readonly string[] KnownExtensions = { ".prg" };

        /// <summary>
        /// Gets the file system type identifier of this provider: <c>PRG</c>.
        /// </summary>
        public override string FileSystemType => "PRG";

        /// <summary>
        /// Gets the extensions this format is stored under: .prg.
        /// </summary>
        /// <remarks>
        /// Detection uses the same list as its extension signal.
        /// </remarks>
        public override IReadOnlyList<string> FileExtensions => KnownExtensions;
        /// <summary>
        /// Gets the human-readable description of the Commodore PRG program file format.
        /// </summary>
        public override string Description => "Commodore PRG program file";

        /// <inheritdoc/>
        public override System.Collections.Generic.IReadOnlyList<string> Machines => MachineList;
        /// <summary>
        /// Gets 16, the number of header bytes requested for detection.
        /// </summary>
        public override int RequiredHeaderBytes => 16;

        /// <summary>
        /// Returns 0.6 for a file of at least 2 bytes with the extension .prg, and 0 otherwise. Files with the P00 signature always score 0.
        /// </summary>
        /// <param name="hints">
        /// The file name, size and header bytes.
        /// </param>
        /// <returns>
        /// The confidence from 0 to 1.
        /// </returns>
        public override float DetectConfidence(DetectionHints hints)
        {
            // A PRG needs at least a 2-byte load address.
            if (hints.FileSize < 2)
            {
                return 0.0f;
            }
            // Let the P00 provider claim PC64-wrapped files.
            if (hints.HeaderBytes != null && ProgramFileDriver.IsP00(hints.HeaderBytes))
            {
                return 0.0f;
            }
            // PRG has no content signature — the extension is the only reliable hint.
            if (HasKnownFileExtension(hints))
            {
                return 0.6f;
            }
            return 0.0f;
        }

        /// <summary>
        /// Creates a new, unmounted program file driver, the same driver the P00 provider creates.
        /// </summary>
        /// <returns>
        /// A new <see cref="ProgramFileDriver"/>.
        /// </returns>
        public override IFileSystemDriver CreateDriver() => new ProgramFileDriver();
    }
}
