//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using RetroIO.Storage.Core;
using RetroIO.Storage.Formats.Images;

namespace RetroIO.Storage.Formats.Drivers
{
    /// <summary>
    /// Floppy images of the Commodore 1541 with the raw tracks (.g64), see <see cref="G64Image"/>. The files on tracks in the normal format
    /// are read by <see cref="CommodoreDiskDriver"/>; nothing is written.
    /// </summary>
    /// <remarks>
    /// It is not part of <see cref="CommodoreDiskDriverProvider"/> because a provider tells programs whether its format can be written.
    /// </remarks>
    public sealed class G64DriverProvider : FileSystemDriverProviderBase, ITransferConversionProvider
    {
        private static readonly string[] MachineList = { "Commodore 64 (1541)" };
        private static readonly string[] KnownExtensions = { ".g64" };

        /// <inheritdoc/>
        public override string FileSystemType => "Commodore-G64";

        /// <inheritdoc/>
        public override IReadOnlyList<string> FileExtensions => KnownExtensions;

        /// <inheritdoc/>
        public override string Description => "Commodore 1541 disk images with raw tracks (.g64)";

        /// <inheritdoc/>
        public override IReadOnlyList<string> Machines => MachineList;

        /// <inheritdoc/>
        public IReadOnlyList<TransferConversion> Conversions => PetsciiTextConversion.Conversions;

        /// <summary>
        /// Looks at the start of the file.
        /// </summary>
        /// <param name="hints">
        /// A way to read the file.
        /// </param>
        /// <returns>
        /// 0.95 for a .g64 file, otherwise 0. A disk without normal files also gives 0.95: opening it then says which sector is missing.
        /// </returns>
        public override float DetectConfidence(DetectionHints hints)
        {
            byte[] start = new byte[8];
            return hints.TryReadAt(0, start) && G64Image.IsG64(start) ? 0.95f : 0.0f;
        }

        /// <inheritdoc/>
        public override IFileSystemDriver CreateDriver() => new CommodoreDiskDriver();

        /// <inheritdoc/>
        public byte[] ToHost(string conversionId, ReadOnlySpan<byte> stored, IReadOnlyDictionary<string, string>? options) =>
            PetsciiTextConversion.ToHost(conversionId, stored, options);

        /// <inheritdoc/>
        public byte[] FromHost(string conversionId, ReadOnlySpan<byte> host, IReadOnlyDictionary<string, string>? options) =>
            PetsciiTextConversion.FromHost(conversionId, host, options);
    }
}
