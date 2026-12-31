//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Collections.Generic;
using System.IO;
using RetroIO.Storage.Core;

namespace RetroIO.Storage.Formats.Drivers
{
    /// <summary>
    /// Plain floppy images of the Atari ST (.st). The disk is FAT12, so <see cref="PcFloppyDriver"/> reads and writes it.
    /// </summary>
    public sealed class AtariFloppyDriverProvider : FileSystemDriverProviderBase, IBlankImageProvider
    {
        private static readonly string[] MachineList = { "Atari ST" };
        private static readonly string[] KnownExtensions = { ".st" };
        private static readonly BlankImageLayout[] Layouts = AtariFloppyLayout.Describe(packed: false);

        /// <inheritdoc/>
        public override string FileSystemType => "Atari-ST";

        /// <inheritdoc/>
        public override IReadOnlyList<string> FileExtensions => KnownExtensions;

        /// <inheritdoc/>
        public override string Description => "Atari ST floppy images (.st)";

        /// <inheritdoc/>
        public override IReadOnlyList<string> Machines => MachineList;

        /// <inheritdoc/>
        public override bool SupportsWrite => true;

        /// <summary>
        /// Looks at the name and the boot sector.
        /// </summary>
        /// <param name="hints">
        /// The name, the size and the first bytes of the file.
        /// </param>
        /// <returns>
        /// 1 for an .st file with a FAT12 floppy in it. 0.96 for such a floppy with another name when TOS made its boot sector: its
        /// size alone would make it a disk of a PC, or with 800 KB one of a Commodore 1581. Otherwise 0.
        /// </returns>
        public override float DetectConfidence(DetectionHints hints)
        {
            byte[]? boot = hints.HeaderBytes;
            if (boot == null || boot.Length < 512 || !AtariFloppyLayout.HasFiles(boot, hints.FileSize))
            {
                return 0.0f;
            }

            return HasKnownFileExtension(hints) ? 1.0f : AtariFloppyLayout.HasSumOfTos(boot) ? 0.96f : 0.0f;
        }

        /// <inheritdoc/>
        public override IFileSystemDriver CreateDriver() => new PcFloppyDriver();

        /// <inheritdoc/>
        public IReadOnlyList<BlankImageLayout> BlankLayouts => Layouts;

        /// <inheritdoc/>
        public byte[] CreateBlank(string layoutId, IReadOnlyDictionary<string, string> options) => AtariFloppyLayout.Create(layoutId, packed: false, options);

        /// <inheritdoc/>
        public IFileSystemDriver Mount(Stream stream, bool readOnly, string layoutId)
        {
            AtariFloppyLayout.Named(layoutId, packed: false);
            IFileSystemDriver driver = CreateDriver();
            driver.Mount(stream, readOnly);
            return driver;
        }
    }
}
