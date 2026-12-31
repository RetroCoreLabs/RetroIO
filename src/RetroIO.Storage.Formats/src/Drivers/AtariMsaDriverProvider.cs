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
    /// Packed floppy images of the Atari ST (.msa), see <see cref="AtariMsaDriver"/>.
    /// </summary>
    public sealed class AtariMsaDriverProvider : FileSystemDriverProviderBase, IBlankImageProvider
    {
        private static readonly string[] MachineList = { "Atari ST" };
        private static readonly string[] KnownExtensions = { ".msa" };
        private static readonly BlankImageLayout[] Layouts = AtariFloppyLayout.Describe(packed: true);

        /// <inheritdoc/>
        public override string FileSystemType => "Atari-MSA";

        /// <inheritdoc/>
        public override IReadOnlyList<string> FileExtensions => KnownExtensions;

        /// <inheritdoc/>
        public override string Description => "Atari ST packed floppy images (.msa)";

        /// <inheritdoc/>
        public override IReadOnlyList<string> Machines => MachineList;

        /// <inheritdoc/>
        public override bool SupportsWrite => true;

        /// <summary>
        /// Looks at the header and at the boot sector, which is in the first packed track.
        /// </summary>
        /// <param name="hints">
        /// The size of the file and a way to read it.
        /// </param>
        /// <returns>
        /// 0.95 for an .msa file with a FAT12 floppy in it, otherwise 0.
        /// </returns>
        public override float DetectConfidence(DetectionHints hints)
        {
            byte[] header = new byte[MsaImage.HeaderBytes];
            MsaImage? image = hints.FileSize > header.Length && hints.TryReadAt(0, header) ? MsaImage.ReadHeader(header) : null;
            if (image == null || image.FirstTrack != 0)
            {
                return 0.0f;
            }

            byte[] start = new byte[(int)System.Math.Min(hints.FileSize, MsaImage.HeaderBytes + 2 + image.TrackBytes)];
            if (!hints.TryReadAt(0, start))
            {
                return 0.0f;
            }

            try
            {
                byte[] track = image.Unpack(start, mostTracks: 1);
                return AtariFloppyLayout.HasFiles(track, (long)image.Tracks * image.Sides * image.TrackBytes) ? 0.95f : 0.0f;
            }
            catch (InvalidDataException)
            {
                return 0.0f;
            }
        }

        /// <inheritdoc/>
        public override IFileSystemDriver CreateDriver() => new AtariMsaDriver();

        /// <inheritdoc/>
        public IReadOnlyList<BlankImageLayout> BlankLayouts => Layouts;

        /// <inheritdoc/>
        public byte[] CreateBlank(string layoutId, IReadOnlyDictionary<string, string> options) => AtariFloppyLayout.Create(layoutId, packed: true, options);

        /// <inheritdoc/>
        public IFileSystemDriver Mount(Stream stream, bool readOnly, string layoutId)
        {
            AtariFloppyLayout.Named(layoutId, packed: true);
            IFileSystemDriver driver = CreateDriver();
            driver.Mount(stream, readOnly);
            return driver;
        }
    }
}
