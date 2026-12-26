//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using RetroIO.Storage.Core;
using RetroIO.Storage.Local.Cmd.Partitions;

namespace RetroIO.Storage.Local.Drivers
{
    /// <summary>
    /// Finds CMD hard disk images (.dhd) and makes the driver for them.
    /// </summary>
    public sealed class CmdHdDriverProvider : FileSystemDriverProviderBase
    {
        // How many places are looked at in a file without the .dhd ending. The disk may start with another
        // system's partitions, but every place is a separate read, and a file can be gigabytes long.
        private const int PlacesInOtherFiles = 16;

        private static readonly string[] MachineList = { "Commodore 64", "Commodore 128" };

        private static readonly string[] KnownExtensions = { ".dhd" };

        /// <inheritdoc/>
        public override string FileSystemType => "CMD-HD";

        /// <inheritdoc/>
        public override IReadOnlyList<string> FileExtensions => KnownExtensions;

        /// <inheritdoc/>
        public override string Description => "CMD hard disk image (DHD)";

        /// <inheritdoc/>
        public override IReadOnlyList<string> Machines => MachineList;

        /// <inheritdoc/>
        public override bool SupportsWrite => true;

        /// <summary>
        /// Looks for the signature of the system area.
        /// </summary>
        /// <param name="hints">
        /// The file size and a way to read the file.
        /// </param>
        /// <returns>
        /// 0.95 when the signature is there, otherwise 0: a .dhd file without it has no partition table to read.
        /// </returns>
        public override float DetectConfidence(DetectionHints hints)
        {
            byte[] bytes = new byte[16];
            long places = hints.FileSize / CmdHdPartitionTable.SystemAreaStep;
            if (!HasKnownFileExtension(hints))
            {
                places = Math.Min(places, PlacesInOtherFiles);
            }

            for (long i = 0; i < places; i++)
            {
                if (hints.TryReadAt(i * CmdHdPartitionTable.SystemAreaStep + CmdHdPartitionTable.SignatureOffset, bytes) && CmdHdPartitionTable.IsSignature(bytes))
                {
                    return 0.95f;
                }
            }

            return 0.0f;
        }

        /// <inheritdoc/>
        public override IFileSystemDriver CreateDriver() => new CmdHdDriver();
    }
}
