//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using RetroIO.Storage.Core;
using RetroIO.Storage.Formats.BlockDevices;
using RetroIO.Storage.Formats.FileSystems;

namespace RetroIO.Storage.Formats.Drivers
{
    /// <summary>
    /// Finds Amiga floppy images (.adf) with an AmigaDOS file system, and makes new ones.
    /// </summary>
    public sealed class AmigaFloppyDriverProvider : FileSystemDriverProviderBase, IBlankImageProvider
    {
        private static readonly string[] MachineList = { "Commodore Amiga" };

        private static readonly string[] KnownExtensions = { ".adf" };

        internal static readonly OptionDescription DiskName = new OptionDescription
        {
            Id = "diskName",
            Label = "Disk name",
            Kind = OptionKind.Text,
            Default = "Empty",
            MinLength = 1,
            MaxLength = 30,
            PrintableAsciiOnly = true,
            ForbiddenCharacters = "/:",
        };

        // The choices are the fourth byte of the boot block. Types 6 and 7 need the file system of AmigaOS 4 and are
        // not offered.
        internal static OptionDescription FileSystemOption(string normal) => new OptionDescription
        {
            Id = "fileSystem",
            Label = "File system",
            Kind = OptionKind.Choice,
            Default = normal,
            Choices = new[] { "0", "1", "2", "3", "4", "5" },
            ChoiceLabels = new[]
            {
                "OFS (every Amiga)",
                "FFS",
                "OFS, international names",
                "FFS, international names",
                "OFS, directory cache (Kickstart 3.0 and later)",
                "FFS, directory cache (Kickstart 3.0 and later)",
            },
        };

        private static readonly OptionDescription Format = FileSystemOption("0"); // the first one, which every Kickstart has

        internal static OptionDescription BootableOption(string normal) => new OptionDescription { Id = "bootable", Label = "The machine can start from it", Kind = OptionKind.Flag, Default = normal };

        private static readonly OptionDescription Bootable = BootableOption("false");

        private static readonly OptionDescription[] Options = { DiskName, Format, Bootable };

        private const string A500Id = "amiga-a500-boot";
        private const string BootDetails = "It holds no Workbench files.";

        private static readonly BlankImageLayout[] Layouts =
        {
            new BlankImageLayout { Id = A500Id, Machine = "Commodore Amiga", Name = "Amiga 500 floppy - 880 KB, OFS, bootable", Extension = ".adf", SizeBytes = 901120, Options = new[] { DiskName }, Details = "The machine can start from it, and every Amiga can read it.\n" + BootDetails },
            new BlankImageLayout { Id = "amiga-880k", Machine = "Commodore Amiga", Name = "880 KB 3.5\" floppy - 80 tracks, 2 sides, 11 x 512", Extension = ".adf", SizeBytes = 901120, Options = Options, Details = "A data disk, or one the machine can start from.\n" + BootDetails },
            new BlankImageLayout { Id = "amiga-1760k", Machine = "Commodore Amiga", Name = "1.76 MB 3.5\" floppy - 80 tracks, 2 sides, 22 x 512", Extension = ".adf", SizeBytes = 1802240, Options = Options, Details = "High density.\nA data disk, or one the machine can start from.\n" + BootDetails },
        };

        /// <inheritdoc/>
        public override string FileSystemType => "Amiga";

        /// <inheritdoc/>
        public override IReadOnlyList<string> FileExtensions => KnownExtensions;

        /// <inheritdoc/>
        public override string Description => "Amiga floppy images (ADF, AmigaDOS OFS and FFS)";

        /// <inheritdoc/>
        public override IReadOnlyList<string> Machines => MachineList;

        /// <inheritdoc/>
        public override bool SupportsWrite => true;

        /// <summary>
        /// Looks at the size, the boot block and the root block.
        /// </summary>
        /// <param name="hints">
        /// The file size and a way to read the file.
        /// </param>
        /// <returns>
        /// 0.95 for an AmigaDOS floppy, otherwise 0: a game with its own format, a Kickstart disk and the boot floppy of
        /// Amiga Unix are .adf files too, and have no files to show.
        /// </returns>
        public override float DetectConfidence(DetectionHints hints)
        {
            BlockDeviceDescriptor? layout = AmigaFloppyDriver.LayoutOf(hints.FileSize);
            if (layout == null)
            {
                return 0.0f;
            }

            byte[] boot = new byte[4];
            byte[] root = new byte[layout.BlockSize];
            long rootAt = (long)AmigaDosFileSystem.RootBlockOf(layout.TotalBlocks, AmigaDosFileSystem.FloppyReservedBlocks) * layout.BlockSize;
            return hints.TryReadAt(0, boot) && hints.TryReadAt(rootAt, root) && AmigaDosFileSystem.IsAmigaDos(boot, root) ? 0.95f : 0.0f;
        }

        /// <inheritdoc/>
        public override IFileSystemDriver CreateDriver() => new AmigaFloppyDriver();

        /// <inheritdoc/>
        public IReadOnlyList<BlankImageLayout> BlankLayouts => Layouts;

        /// <inheritdoc/>
        public byte[] CreateBlank(string layoutId, IReadOnlyDictionary<string, string> options)
        {
            BlockDeviceDescriptor layout = LayoutNamed(layoutId);
            bool a500 = layoutId == A500Id; // ready-made: only the name is asked
            byte variant = a500 ? (byte)0 : (byte)(Format.ValueIn(options)[0] - '0');
            bool bootable = a500 || Bootable.ValueIn(options) == "true";
            using MemoryStream image = new MemoryStream();
            image.SetLength(layout.ExpectedImageSize);
            using (GenericBlockDevice device = new GenericBlockDevice(layout))
            {
                device.Mount(image, readOnly: false);
                new AmigaDosFileSystem().Format(device, variant, DiskName.ValueIn(options), DateTime.Now, bootable);
            }

            return image.ToArray();
        }

        /// <inheritdoc/>
        public IFileSystemDriver Mount(Stream stream, bool readOnly, string layoutId)
        {
            LayoutNamed(layoutId);
            AmigaFloppyDriver driver = new AmigaFloppyDriver();
            driver.Mount(stream, readOnly);
            return driver;
        }

        private static BlockDeviceDescriptor LayoutNamed(string layoutId)
        {
            return layoutId switch
            {
                A500Id or "amiga-880k" => BlockDeviceDescriptor.AmigaADF,
                "amiga-1760k" => BlockDeviceDescriptor.AmigaADF_HD,
                _ => throw new ArgumentException("not an Amiga blank-image layout: " + layoutId, nameof(layoutId)),
            };
        }
    }
}
