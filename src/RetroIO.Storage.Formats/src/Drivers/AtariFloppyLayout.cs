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
using RetroIO.Storage.Formats.Images;

namespace RetroIO.Storage.Formats.Drivers
{
    /// <summary>
    /// The floppies of the Atari ST that can be made here, plain (.st) or packed (.msa), and how one is recognised.
    /// </summary>
    /// <remarks>
    /// TOS keeps its files in FAT12 as DOS does. The numbers are those of Protobt in EmuTOS (bios/floppy.c), the function of the
    /// machine that makes boot sectors.
    /// </remarks>
    internal sealed class AtariFloppyLayout
    {
        private const int Tracks = 80;
        private const int SectorBytes = 512;
        private static readonly AtariFloppyLayout[] All =
        {
            new AtariFloppyLayout("360k", "360 KB", 1, 9, 112, 0xF9, "Single sided: every Atari ST can read it."),
            new AtariFloppyLayout("720k", "720 KB", 2, 9, 112, 0xF9, "The normal disk of the Atari ST."),
            new AtariFloppyLayout("800k", "800 KB", 2, 10, 112, 0xF9, "10 sectors on a track instead of 9."),
            new AtariFloppyLayout("1440k", "1.44 MB", 2, 18, 224, 0xF0, "High density. It needs a machine with such a drive."),
        };

        private readonly string _id;
        private readonly string _size;
        private readonly int _sides;
        private readonly int _sectors;
        private readonly ushort _rootEntries;
        private readonly byte _media;
        private readonly string _details;

        private AtariFloppyLayout(string id, string size, int sides, int sectors, ushort rootEntries, byte media, string details)
        {
            _id = id;
            _size = size;
            _sides = sides;
            _sectors = sectors;
            _rootEntries = rootEntries;
            _media = media;
            _details = details;
        }

        /// <summary>
        /// Gives the disks for the user to choose from.
        /// </summary>
        /// <param name="packed">
        /// Whether they are .msa files.
        /// </param>
        /// <returns>
        /// The list.
        /// </returns>
        internal static BlankImageLayout[] Describe(bool packed)
        {
            BlankImageLayout[] list = new BlankImageLayout[All.Length];
            for (int i = 0; i < list.Length; i++)
            {
                AtariFloppyLayout disk = All[i];
                list[i] = new BlankImageLayout
                {
                    Id = Prefix(packed) + disk._id,
                    Machine = "Atari ST",
                    Name = disk._size + " 3.5\" floppy - 80 tracks, " + (disk._sides == 1 ? "1 side, " : "2 sides, ") + disk._sectors + " x 512" + (packed ? ", packed" : string.Empty),
                    Extension = packed ? ".msa" : ".st",
                    SizeBytes = packed ? MsaImage.HeaderBytes + Tracks * disk._sides * (2 + disk._sectors * SectorBytes) : Tracks * disk._sides * disk._sectors * SectorBytes,
                    Options = new[] { PcFloppyDriverProvider.VolumeLabel },
                    Details = disk._details + "\nThe Atari runs the programs in a folder AUTO when it starts with this disk.",
                };
            }

            return list;
        }

        /// <summary>
        /// Makes an empty disk.
        /// </summary>
        /// <param name="layoutId">
        /// The id from <see cref="Describe"/>.
        /// </param>
        /// <param name="packed">
        /// Whether it is an .msa file.
        /// </param>
        /// <param name="options">
        /// The choices of the user.
        /// </param>
        /// <returns>
        /// The file. An .msa file is not packed yet: that comes with the first change, and until then its length is known.
        /// </returns>
        internal static byte[] Create(string layoutId, bool packed, IReadOnlyDictionary<string, string> options)
        {
            AtariFloppyLayout disk = Named(layoutId, packed);
            uint total = (uint)(Tracks * disk._sides * disk._sectors);
            using MemoryStream image = new MemoryStream();
            image.SetLength(total * SectorBytes);
            using (GenericBlockDevice device = new GenericBlockDevice(new BlockDeviceDescriptor { Name = "Atari ST floppy", BlockSize = SectorBytes, AddressMode = BlockAddressMode.LBA, TotalBlocks = total }))
            {
                device.Mount(image, readOnly: false);
                Fat12FileSystem.FormatAs(device, new FatFormat
                {
                    EntryBits = 12,
                    TotalSectors = total,
                    SectorsPerCluster = 2,
                    ReservedSectors = 1,
                    NumberOfFats = 2,
                    SectorsPerFat = 5,
                    RootEntries = disk._rootEntries,
                    MediaDescriptor = disk._media,
                    SectorsPerTrack = (ushort)disk._sectors,
                    Heads = (ushort)disk._sides,
                    VolumeLabel = PcFloppyDriverProvider.VolumeLabel.ValueIn(options),
                    ForAtari = true,
                });
            }

            return packed ? MsaImage.Of(Tracks, disk._sides, disk._sectors).ToFile(image.ToArray(), pack: false) : image.ToArray();
        }

        /// <summary>
        /// Checks that an id is one of ours.
        /// </summary>
        /// <param name="layoutId">
        /// The id.
        /// </param>
        /// <param name="packed">
        /// Whether it is an .msa file.
        /// </param>
        /// <returns>
        /// The disk.
        /// </returns>
        /// <exception cref="ArgumentException">
        /// Thrown when there is no such disk.
        /// </exception>
        internal static AtariFloppyLayout Named(string layoutId, bool packed)
        {
            for (int i = 0; i < All.Length; i++)
            {
                if (layoutId == Prefix(packed) + All[i]._id)
                {
                    return All[i];
                }
            }

            throw new ArgumentException("not an Atari ST floppy layout: " + layoutId, nameof(layoutId));
        }

        /// <summary>
        /// Tells whether a boot sector describes a FAT12 floppy that fits in the image. The mark 55h AAh of DOS is not asked for: a
        /// boot sector of TOS has a checksum in that place. Games with a format of their own have no such numbers.
        /// </summary>
        /// <param name="boot">
        /// The first 512 bytes of the disk.
        /// </param>
        /// <param name="diskBytes">
        /// The length of the disk.
        /// </param>
        /// <returns>
        /// Whether the files on it can be read.
        /// </returns>
        internal static bool HasFiles(ReadOnlySpan<byte> boot, long diskBytes)
        {
            int sectorsPerCluster = boot[13];
            int reserved = boot[14] | boot[15] << 8;
            int tables = boot[16];
            int rootEntries = boot[17] | boot[18] << 8;
            int total = boot[19] | boot[20] << 8;
            int sectorsPerTable = boot[22] | boot[23] << 8;
            int dataStart = reserved + tables * sectorsPerTable + (rootEntries * 32 + SectorBytes - 1) / SectorBytes;
            return (boot[11] | boot[12] << 8) == SectorBytes
                && sectorsPerCluster is 1 or 2 or 4 or 8
                && reserved > 0
                && tables is 1 or 2
                && rootEntries > 0
                && sectorsPerTable > 0
                && total > dataStart
                && (long)total * SectorBytes <= diskBytes
                && (total - dataStart) / sectorsPerCluster < 4085; // more would be FAT16
        }

        /// <summary>
        /// Tells whether TOS made the boot sector: the sum of its words is 1234h when the Atari can run it and 1235h when not
        /// (Protobt in EmuTOS). A disk of another machine has one of the two by chance only, one time in 32768.
        /// </summary>
        /// <param name="boot">
        /// The first 512 bytes of the disk.
        /// </param>
        /// <returns>
        /// Whether it has the sum.
        /// </returns>
        internal static bool HasSumOfTos(ReadOnlySpan<byte> boot)
        {
            int sum = 0;
            for (int i = 0; i < SectorBytes; i += 2)
            {
                sum += boot[i] << 8 | boot[i + 1];
            }

            return (ushort)sum is 0x1234 or 0x1235;
        }

        private static string Prefix(bool packed) => packed ? "atari-msa-" : "atari-";
    }
}
