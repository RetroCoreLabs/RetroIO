//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using RetroIO.Storage.Core;
using RetroIO.Storage.Ndfs.BlockDevices;
using RetroIO.Storage.Ndfs.Creation;
using RetroIO.Storage.Ndfs.Structures;

namespace RetroIO.Storage.Ndfs.Drivers
{
    /// <summary>
    /// NDFS driver provider for registration with FileSystemDriverFactory.
    /// </summary>
    public sealed class NdfsDriverProvider : FileSystemDriverProviderBase, IBlankImageProvider, ITransferConversionProvider
    {
        // The machines this format's disks come from, shown to users.
        private static readonly string[] MachineList = new[] { "Norsk Data ND-100", "Norsk Data ND-500" };

        // The directory name in the master block. The image creator keeps at most 15 characters and
        // ends the name with an apostrophe (27h), so a name holds 1 to 15 printable characters and no
        // apostrophe.
        private static readonly OptionDescription DirectoryName = new OptionDescription { Id = "directoryName", Label = "Directory name", Kind = OptionKind.Text, Default = "EMPTY-DISK", MinLength = 1, MaxLength = 15, PrintableAsciiOnly = true, ForbiddenCharacters = "'" };

        // The extended information page, with the system number and flag word in it; the image
        // creator writes it on hard disks only.
        private static readonly OptionDescription ExtendedInfo = new OptionDescription { Id = "includeExtendedInfo", Label = "Extended information (hard disks only)", Kind = OptionKind.Flag, Default = "true" };
        private static readonly OptionDescription SystemNumber = new OptionDescription { Id = "systemNumber", Label = "System number (in the extended information)", Kind = OptionKind.Number, Default = "0", Minimum = 0, Maximum = 65535 };
        private static readonly OptionDescription FlagWord = new OptionDescription { Id = "flagWord", Label = "Flag word (in the extended information)", Kind = OptionKind.Number, Default = "0", Minimum = 0, Maximum = 65535 };

        // A disk of any size: the page count (default the 1.2 MB floppy's 616 pages; at least the
        // smallest template's 154, at most what fits in one image in memory) and the controller,
        // which decides the spare area after the NDFS pages.
        private static readonly OptionDescription CustomPages = new OptionDescription { Id = "customPages", Label = "NDFS pages (2 KB each)", Kind = OptionKind.Number, Default = "616", Minimum = 154, Maximum = int.MaxValue / 2048 };
        private static readonly OptionDescription Controller = new OptionDescription { Id = "controller", Label = "Controller", Kind = OptionKind.Choice, Default = "Floppy", Choices = new[] { "Floppy", "SMD", "Winchester", "SCSI" } };

        // The boot loader written to the first page; the disk type's own one unless another is picked.
        private static readonly OptionDescription BootLoader = new OptionDescription { Id = "bootLoader", Label = "Boot loader", Kind = OptionKind.Choice, Default = "Disk type default", Choices = new[] { "Disk type default", "None", "Floppy", "SMD", "Winchester", "SCSI" } };
        private static readonly OptionDescription[] NdfsOptions = { DirectoryName, BootLoader, ExtendedInfo, SystemNumber, FlagWord };
        private static readonly OptionDescription[] CustomOptions = { CustomPages, Controller, DirectoryName, BootLoader, ExtendedInfo, SystemNumber, FlagWord };

        // The fixed layouts: one per disk template of the image creator, then the any-size disk.
        private static readonly BlankImageLayout[] TemplateLayouts =
        {
            new BlankImageLayout { Id = "ndfs-floppy-360k", Machine = "Norsk Data ND-100", Name = "Floppy (360 KB type) - 154 pages", Extension = ".img", SizeBytes = 154L * 2048, Options = NdfsOptions, Details = DetailsOf(NdfsTemplates.Floppy360KB) },
            new BlankImageLayout { Id = "ndfs-floppy-1200k", Machine = "Norsk Data ND-100", Name = "Floppy (1.2 MB type) - 616 pages", Extension = ".img", SizeBytes = 616L * 2048, Options = NdfsOptions, Details = DetailsOf(NdfsTemplates.Floppy12MB) },
            new BlankImageLayout { Id = "ndfs-smd-75m", Machine = "Norsk Data ND-100", Name = "SMD disk, 75 MB - 38400 pages", Extension = ".img", SizeBytes = 38400L * 2048, Options = NdfsOptions, Details = DetailsOf(NdfsTemplates.Smd75MB) },
            new BlankImageLayout { Id = "ndfs-winchester-74m", Machine = "Norsk Data ND-100", Name = "Winchester disk, 74 MB (Micropolis 1325) - 36864 pages", Extension = ".img", SizeBytes = 36864L * 2048, Options = NdfsOptions, Details = DetailsOf(NdfsTemplates.Winchester74MB) },
            new BlankImageLayout { Id = "ndfs-scsi-126m", Machine = "Norsk Data ND-100", Name = "SCSI disk, 126 MB - 64656 pages", Extension = ".img", SizeBytes = 64656L * 2048, Options = NdfsOptions, Details = DetailsOf(NdfsTemplates.Scsi126MB) },
            new BlankImageLayout { Id = "ndfs-custom", Machine = "Norsk Data ND-100", Name = "Any size - the size is set by the page count and controller options", Extension = ".img", SizeBytes = 616L * 2048, Options = CustomOptions, Details = "The size shown is for the default 616 pages on a floppy controller; a hard-disk controller adds its spare area." },
        };

        // Built once, in BuildLayouts.
        private static readonly BlankImageLayout[] Layouts = BuildLayouts();

        // The one extension list for this format: detection below uses it, and programs read it
        // through FileExtensions (for example to link these files to themselves).
        private static readonly string[] SupportedExtensions = { ".nd", ".ndfs", ".nord", ".ndf" };

        /// <summary>
        /// Gets the extensions this format is stored under: .nd, .ndfs, .nord, .ndf.
        /// </summary>
        /// <remarks>
        /// Detection uses the same list as its extension signal.
        /// </remarks>
        public override IReadOnlyList<string> FileExtensions => SupportedExtensions;

        /// <summary>
        /// Gets the filesystem type identifier this provider handles.
        /// </summary>
        /// <value>
        /// Always <c>"NDFS"</c>.
        /// </value>
        public override string FileSystemType => "NDFS";

        /// <summary>
        /// Gets a human-readable description of the filesystem.
        /// </summary>
        /// <value>
        /// Always <c>"Nord Disk File System"</c>.
        /// </value>
        public override string Description => "Nord Disk File System";

        /// <inheritdoc/>
        public override System.Collections.Generic.IReadOnlyList<string> Machines => MachineList;

        /// <inheritdoc/>
        public override bool SupportsWrite => true;

        /// <summary>
        /// NDFS requires at least one page (2048 bytes) to validate the master block.
        /// </summary>
        public override int RequiredHeaderBytes => NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE;

        /// <summary>
        /// Scores how likely the file is an NDFS image.
        /// </summary>
        /// <param name="hints">
        /// The file name, size and header bytes of the file.
        /// </param>
        /// <returns>
        /// A score from 0.0 to 1.0, where 0.0 means the file is not NDFS.
        /// </returns>
        public override float DetectConfidence(DetectionHints hints)
        {
            if (hints == null)
                return 0.0f;

            // Quick size check - NDFS needs at least one page
            if (hints.FileSize < NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE)
                return 0.0f;

            // Check if size is a multiple of page size
            if (hints.FileSize % NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE != 0)
                return 0.0f;

            // Check extension first for confidence boost
            bool hasNdfsExtension = HasKnownFileExtension(hints);

            // Check if we have enough header data
            if (hints.HeaderBytes == null || hints.HeaderBytes.Length < NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE)
            {
                // If we have the right extension but not enough data, give low confidence
                return hasNdfsExtension ? 0.2f : 0.0f;
            }

            // Try to parse master block
            MasterBlock? masterBlock = null;
            try
            {
                masterBlock = MasterBlock.FromBytes(hints.HeaderBytes);
            }
            catch
            {
                // Failed to parse - if we have extension, give very low confidence
                return hasNdfsExtension ? 0.1f : 0.0f;
            }

            if (masterBlock == null)
                return hasNdfsExtension ? 0.3f : 0.0f;

            // Score against the kernel-verified invariants, bounding the block pointers by the real
            // device size. MasterBlock.IsValid() is deliberately NOT used here: it accepts a page
            // whose 32 bytes at offset 2016 merely hold a printable name OR any single non-zero
            // pointer-shaped word, so nearly any 2048-aligned file would score as NDFS.
            uint devicePages = (uint)(hints.FileSize / NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE);
            float score = masterBlock.DetectionScore(devicePages);

            if (score <= 0.0f)
            {
                // Structurally not NDFS. A matching extension is not evidence on its own — a
                // renamed file must not auto-mount — so keep this below any mount threshold.
                return hasNdfsExtension ? 0.2f : 0.0f;
            }

            // A matching extension is a small corroborating boost, never the deciding factor.
            if (hasNdfsExtension)
            {
                score += 0.01f;
                if (score > 1.0f)
                    score = 1.0f;
            }

            return score;
        }

        /// <summary>
        /// Creates a new <see cref="NdfsDriver"/>.
        /// </summary>
        /// <returns>
        /// A new NDFS driver that is not mounted.
        /// </returns>
        public override IFileSystemDriver CreateDriver()
        {
            return new NdfsDriver();
        }

        /// <inheritdoc/>
        public IReadOnlyList<BlankImageLayout> BlankLayouts => Layouts;

        /// <inheritdoc/>
        public long SizeOf(string layoutId, IReadOnlyDictionary<string, string> options)
        {
            return NdfsImageCreator.ImageBytes(OptionsOf(layoutId, options));
        }

        /// <inheritdoc/>
        public byte[] CreateBlank(string layoutId, IReadOnlyDictionary<string, string> options)
        {
            return NdfsImageCreator.CreateImageBytes(OptionsOf(layoutId, options));
        }

        /// <inheritdoc/>
        public void CreateBlank(string layoutId, IReadOnlyDictionary<string, string> options, Stream output)
        {
            NdfsImageCreator.WriteImage(OptionsOf(layoutId, options), output);
        }

        // The creation options for a layout, with the user's option values applied.
        private static NdfsImageCreationOptions OptionsOf(string layoutId, IReadOnlyDictionary<string, string> options)
        {
            NdfsImageCreationOptions create = BaseOptionsOf(layoutId, options);
            create.IncludeExtendedInfo = ExtendedInfo.ValueIn(options) == "true";
            create.SystemNumber = ushort.Parse(SystemNumber.ValueIn(options));
            create.FlagWord = ushort.Parse(FlagWord.ValueIn(options));
            create.DirectoryName = DirectoryName.ValueIn(options);
            NdfsBootLoaderType? boot = BootLoader.ValueIn(options) switch
            {
                "None" => NdfsBootLoaderType.None,
                "Floppy" => NdfsBootLoaderType.Floppy,
                "SMD" => NdfsBootLoaderType.Smd,
                "Winchester" => NdfsBootLoaderType.Winchester,
                "SCSI" => NdfsBootLoaderType.Scsi,
                _ => null,
            };
            if (boot.HasValue)
            {
                create.BootLoaderType = boot;
            }

            return create;
        }

        /// <inheritdoc/>
        public IFileSystemDriver Mount(Stream stream, bool readOnly, string layoutId)
        {
            BaseOptionsOf(layoutId, null);
            NdfsDriver driver = new NdfsDriver();
            driver.Mount(stream, readOnly);
            return driver;
        }

        // The fixed layouts, then one per SINTRAN disk type whose size is known (the SINTRAN
        // device-name table gives the directory size; a type with size 0 is left out, not guessed),
        // then ND's larger SCSI drives.
        private static BlankImageLayout[] BuildLayouts()
        {
            List<BlankImageLayout> list = new List<BlankImageLayout>();
            for (int i = 0; i < TemplateLayouts.Length; i++)
            {
                list.Add(TemplateLayouts[i]);
            }

            IReadOnlyList<NdfsDiskType> types = NdfsDiskTypes.All;
            for (int i = 0; i < types.Count; i++)
            {
                NdfsDiskType type = types[i];
                if (type.Pages == 0)
                {
                    continue;
                }

                long bytes = NdfsImageCreator.ImageBytes(NdfsImageCreationOptions.ForDiskType(type.Name));
                list.Add(new BlankImageLayout
                {
                    Id = SintranIdOf(type),
                    Machine = "Norsk Data ND-100",
                    Name = "SINTRAN " + type.Name + " - " + type.Drive + ", " + type.Pages + " directory pages",
                    Extension = ".img",
                    SizeBytes = bytes,
                    Options = NdfsOptions,
                    Details = type.Family + " controller. Directory " + type.Pages + " pages, image "
                        + bytes / NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE + " pages"
                        + (type.LayoutPages > type.Pages ? " (the full SINTRAN disk layout)" : string.Empty) + ".\n"
                        + (type.Tested
                            ? "Real SINTRAN M has used a disk of this type made by this library."
                            : "Size from the SINTRAN name table; not yet tried on real SINTRAN."),
                });
            }

            // ND's SCSI drives whose drive data space and directory size the DOMINO SCSI Operator
            // Guide (ND-814009-1, its disk table) gives. SINTRAN asks a SCSI disk for its size, so
            // these are the sizes ND sold, not the only ones SINTRAN takes; the any-size disk with
            // the SCSI controller covers the rest.
            list.Add(ScsiLayout("ndfs-scsi-310m", "SCSI disk, 310 MB (CDC EMD 97201 368, ND 110326)", 151242, 151368));
            list.Add(ScsiLayout("ndfs-scsi-630m", "SCSI disk, 630 MB (CDC EMD 97201 736, ND 110325)", 307492, 307618));
            return list.ToArray();
        }

        // A SCSI disk of ND's: the directory of the given size on a device of the drive's length.
        private static BlankImageLayout ScsiLayout(string id, string name, uint directoryPages, uint drivePages)
        {
            return new BlankImageLayout
            {
                Id = id,
                Machine = "Norsk Data ND-100",
                Name = name + " - " + directoryPages + " directory pages",
                Extension = ".img",
                SizeBytes = drivePages * (long)NdfsBlockDeviceDescriptor.NDFS_PAGE_SIZE,
                Options = NdfsOptions,
                Details = "SCSI controller. Directory " + directoryPages + " pages on " + drivePages
                    + " pages of drive data space (DOMINO SCSI Operator Guide, ND-814009-1).\nNot yet tried on real SINTRAN.",
            };
        }

        private static string SintranIdOf(NdfsDiskType type)
        {
            return "ndfs-sintran-" + type.Name.ToLowerInvariant();
        }

        // How to make a formatted layout, before the user's options are applied.
        private static NdfsImageCreationOptions BaseOptionsOf(string layoutId, IReadOnlyDictionary<string, string>? options)
        {
            IReadOnlyList<NdfsDiskType> types = NdfsDiskTypes.All;
            for (int i = 0; i < types.Count; i++)
            {
                if (types[i].Pages != 0 && SintranIdOf(types[i]) == layoutId)
                {
                    return NdfsImageCreationOptions.ForDiskType(types[i].Name);
                }
            }

            if (layoutId == "ndfs-scsi-310m" || layoutId == "ndfs-scsi-630m")
            {
                bool big = layoutId == "ndfs-scsi-630m";
                return new NdfsImageCreationOptions
                {
                    Template = NdfsImageTemplate.Custom,
                    CustomNdfsPages = big ? 307492u : 151242u,
                    DevicePages = big ? 307618u : 151368u,
                    ControllerType = NdfsControllerType.Scsi,
                    BootLoaderType = NdfsBootLoaderType.Scsi,
                };
            }

            if (layoutId == "ndfs-custom")
            {
                return new NdfsImageCreationOptions
                {
                    Template = NdfsImageTemplate.Custom,
                    CustomNdfsPages = uint.Parse(CustomPages.ValueIn(options)),
                    ControllerType = Controller.ValueIn(options) switch
                    {
                        "SMD" => NdfsControllerType.Smd,
                        "Winchester" => NdfsControllerType.Winchester,
                        "SCSI" => NdfsControllerType.Scsi,
                        _ => NdfsControllerType.Floppy,
                    },
                };
            }

            return new NdfsImageCreationOptions { Template = TemplateOf(layoutId) };
        }

        // The numbers of a disk template, for the user.
        private static string DetailsOf(NdfsTemplateSpec spec)
        {
            return spec.NdfsPages + " NDFS pages of 2 KB, device " + spec.FileBlocks + " pages (" + spec.FileBlocks * 2L + " KB)"
                + (spec.SpareBlocks > 0 ? ", of which " + spec.SpareBlocks + " spare after the NDFS area" : string.Empty)
                + ".\nController: " + spec.ControllerType + ", boot loader: " + spec.BootLoaderType + ".";
        }

        private static NdfsImageTemplate TemplateOf(string layoutId)
        {
            return layoutId switch
            {
                "ndfs-floppy-360k" => NdfsImageTemplate.Floppy360KB,
                "ndfs-floppy-1200k" => NdfsImageTemplate.Floppy12MB,
                "ndfs-smd-75m" => NdfsImageTemplate.Smd75MB,
                "ndfs-winchester-74m" => NdfsImageTemplate.Winchester74MB,
                "ndfs-scsi-126m" => NdfsImageTemplate.Scsi126MB,
                "ndfs-custom" => NdfsImageTemplate.Custom,
                _ => throw new ArgumentException("not an NDFS blank-image layout: " + layoutId, nameof(layoutId)),
            };
        }

        /// <summary>
        /// Gets the copy conversions of this file system; see <see cref="NdfsTextConversion"/>.
        /// </summary>
        public IReadOnlyList<TransferConversion> Conversions => NdfsTextConversion.Conversions;

        /// <summary>
        /// Converts a file's stored bytes for the host.
        /// </summary>
        /// <param name="conversionId">
        /// The conversion's id.
        /// </param>
        /// <param name="stored">
        /// The bytes as read from the image.
        /// </param>
        /// <param name="options">
        /// Option values, or <c>null</c>.
        /// </param>
        /// <returns>
        /// The bytes for the host file.
        /// </returns>
        public byte[] ToHost(string conversionId, ReadOnlySpan<byte> stored, IReadOnlyDictionary<string, string>? options)
        {
            return NdfsTextConversion.ToHost(conversionId, stored, options);
        }

        /// <summary>
        /// Converts a host file's bytes for the image.
        /// </summary>
        /// <param name="conversionId">
        /// The conversion's id.
        /// </param>
        /// <param name="host">
        /// The bytes of the host file.
        /// </param>
        /// <param name="options">
        /// Option values, or <c>null</c>.
        /// </param>
        /// <returns>
        /// The bytes to write to the image.
        /// </returns>
        public byte[] FromHost(string conversionId, ReadOnlySpan<byte> host, IReadOnlyDictionary<string, string>? options)
        {
            return NdfsTextConversion.FromHost(conversionId, host, options);
        }
    }
}
