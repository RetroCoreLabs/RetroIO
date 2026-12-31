//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using RetroIO.Storage.Core;
using RetroIO.Storage.Formats.FileSystems.Cpm;

namespace RetroIO.Storage.Formats.Drivers
{
    /// <summary>
    /// The CP/M side of <see cref="ILayoutChoice"/>: which machine layouts fit an image, and opening
    /// with one chosen or typed in.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The checks are the ones <see cref="CpmDriver.Mount"/> uses, called one layout at a time
    /// (<see cref="CpmDriver.TryFlatLayout"/>), so a listing and a normal open never disagree.
    /// </para>
    /// <para>
    /// Disks with their own mark (Amstrad DSK sector IDs, the C128 "CBM" boot sector, the 1581 and
    /// 1541 sizes) have one layout and are listed as sure. Plain images of a size several machines
    /// used (200 KB: Kaypro II, Osborne 1, TIKI-100) list every layout whose directory is where that
    /// layout puts it.
    /// </para>
    /// </remarks>
    internal static class CpmLayoutChoice
    {
        public const string SectorSizeId = "sector_size";
        public const string SectorsPerTrackId = "sectors_per_track";
        public const string TracksId = "tracks";
        public const string ReservedTracksId = "reserved_tracks";
        public const string BlockSizeId = "block_size";
        public const string DirectoryEntriesId = "directory_entries";
        public const string SkewId = "skew";

        // The CP/M 3 DPB limits (CP/M 3 System Guide, the DPB section): blocks of 1 to 16 KB, at most
        // 65536 blocks, directory entries a multiple of 4 that fill whole blocks.
        public static readonly OptionDescription[] Options =
        {
            new OptionDescription
            {
                Id = SectorSizeId,
                Label = "Sector size",
                Description = "Bytes in one sector on the disk.",
                Kind = OptionKind.Choice,
                Default = "512",
                Choices = new[] { "128", "256", "512", "1024" },
                ChoiceLabels = new[] { "128 bytes", "256 bytes", "512 bytes", "1024 bytes" },
            },
            new OptionDescription
            {
                Id = SectorsPerTrackId,
                Label = "Sectors per track",
                Description = "Sectors on one track. For a two-sided disk laid out side by side in the image, a track here is one side.",
                Kind = OptionKind.Number,
                Default = "10",
                Minimum = 1,
                Maximum = 255,
            },
            new OptionDescription
            {
                Id = TracksId,
                Label = "Tracks",
                Description = "Tracks in the image, both sides counted. 0 takes as many as the image holds.",
                Kind = OptionKind.Number,
                Default = "0",
                Minimum = 0,
                Maximum = 65535,
            },
            new OptionDescription
            {
                Id = ReservedTracksId,
                Label = "System tracks",
                Description = "Tracks at the start kept for the system (the DPB's OFF); the directory starts after them.",
                Kind = OptionKind.Number,
                Default = "2",
                Minimum = 0,
                Maximum = 255,
            },
            new OptionDescription
            {
                Id = BlockSizeId,
                Label = "Block size",
                Description = "The allocation block, the unit CP/M gives space to files in.",
                Kind = OptionKind.Choice,
                Default = "2048",
                Choices = new[] { "1024", "2048", "4096", "8192", "16384" },
                ChoiceLabels = new[] { "1 KB", "2 KB", "4 KB", "8 KB", "16 KB" },
            },
            new OptionDescription
            {
                Id = DirectoryEntriesId,
                Label = "Directory entries",
                Description = "How many 32-byte entries the directory has (the DPB's DRM plus one); a multiple of 4.",
                Kind = OptionKind.Number,
                Default = "64",
                Minimum = 4,
                Maximum = 8192,
                FormCheck = v => int.Parse(v, CultureInfo.InvariantCulture) % 4 == 0 ? null : "must be a multiple of 4",
            },
            new OptionDescription
            {
                Id = SkewId,
                Label = "Skew",
                Description = "The sector skew the BIOS reads with: 1 for none, 6 for the IBM 3740 8-inch disk. Logical sector n is the n-th sector counted in steps of this size round the track, the next free one when that one is taken.",
                Kind = OptionKind.Number,
                Default = "1",
                Minimum = 1,
                Maximum = 255,
            },
        };

        private static readonly string[] FlatNames =
        {
            "IBM PC (CP/M-86)",
            "Kaypro",
            "Osborne 1",
            "IBM 3740 (8-inch)",
            "Epson QX-10",
            "TIKI-100",
        };

        public static IReadOnlyList<LayoutCandidate> Find(Stream stream, IReadOnlyList<BlankImageLayout> blank)
        {
            byte[] image = ReadFlat(stream);
            List<LayoutCandidate> found = new List<LayoutCandidate>();

            AmstradCpmRecordMap? amstrad = AmstradCpmRecordMap.TryRead(image, out byte firstSector, out _);
            if (amstrad != null || !CpmDriver.HasFlatLayouts(image.Length) || CpmDriver.IsC1581Cpm(image.Length, image, CpmDriver.HeaderSectorOf(image)))
            {
                // A disk with its own mark: the normal open decides, and there is one answer.
                string? id = MarkedId(image, amstrad != null, firstSector);
                if (id != null && OpensNormally(image))
                {
                    found.Add(new LayoutCandidate { Id = id, Machine = MachineOf(id, blank), Name = NameOf(id, blank), Certainty = LayoutCertainty.Sure, Reason = "The disk carries its machine's own mark." });
                }

                return found;
            }

            int withFiles = 0;
            int[] counts = new int[CpmDriver.FlatLayoutCount];
            string?[] ids = new string?[CpmDriver.FlatLayoutCount];
            for (int c = 0; c < CpmDriver.FlatLayoutCount; c++)
            {
                counts[c] = -1;
                if (!CpmDriver.TryFlatLayout(c, image.Length, image, out CpmDiskParameters? p, out ICpmRecordMap? m)
                    || !CpmFileSystem.LooksLikeDirectory(CpmFileSystem.DirectoryBytes(image, p!, m!), p!, out int files))
                {
                    continue;
                }

                ids[c] = FlatId(c, image.Length);
                counts[c] = files;
                if (files > 0)
                {
                    withFiles++;
                }
            }

            // The surest first: layouts with files, then the empty ones, each in detection's order.
            for (int pass = 0; pass < 2; pass++)
            {
                for (int c = 0; c < CpmDriver.FlatLayoutCount; c++)
                {
                    if (ids[c] == null || (pass == 0) != (counts[c] > 0))
                    {
                        continue;
                    }

                    LayoutCertainty certainty = counts[c] == 0 ? LayoutCertainty.Possible : withFiles == 1 ? LayoutCertainty.Sure : LayoutCertainty.Likely;
                    string reason = counts[c] == 0
                        ? "The size fits and the directory is empty, so nothing proves it."
                        : "The directory is where this layout puts it and holds " + counts[c] + " file entries.";
                    found.Add(new LayoutCandidate { Id = ids[c]!, Machine = MachineOf(ids[c]!, blank, FlatNames[c]), Name = NameOf(ids[c]!, blank), Certainty = certainty, Reason = reason });
                }
            }

            return found;
        }

        public static IFileSystemDriver Mount(Stream stream, bool readOnly, string layoutId)
        {
            byte[] image = ReadFlat(stream);
            for (int c = 0; c < CpmDriver.FlatLayoutCount; c++)
            {
                if (FlatId(c, image.Length) == layoutId)
                {
                    if (!CpmDriver.TryFlatLayout(c, image.Length, image, out CpmDiskParameters? p, out ICpmRecordMap? m))
                    {
                        throw new ArgumentException("The layout " + layoutId + " does not fit an image of " + image.Length + " bytes.", nameof(layoutId));
                    }

                    CpmDriver driver = new CpmDriver();
                    driver.MountAs(stream, readOnly, p!, m!);
                    return driver;
                }
            }

            AmstradCpmRecordMap? amstrad = AmstradCpmRecordMap.TryRead(image, out byte firstSector, out _);
            string? marked = MarkedId(image, amstrad != null, firstSector);
            if (marked == layoutId)
            {
                CpmDriver driver = new CpmDriver();
                driver.Mount(stream, readOnly);
                return driver;
            }

            throw new ArgumentException("The layout " + layoutId + " does not fit this image (" + image.Length + " bytes).", nameof(layoutId));
        }

        public static IFileSystemDriver MountCustom(Stream stream, bool readOnly, IReadOnlyDictionary<string, string> given)
        {
            Dictionary<string, string> v = Resolve(given);
            int sectorSize = Int(v, SectorSizeId);
            int perTrack = Int(v, SectorsPerTrackId);
            int tracks = Int(v, TracksId);
            int reserved = Int(v, ReservedTracksId);
            int blockSize = Int(v, BlockSizeId);
            int entries = Int(v, DirectoryEntriesId);
            int skew = Int(v, SkewId);

            byte[] image = ReadFlat(stream);
            long trackBytes = (long)sectorSize * perTrack;
            if (tracks == 0)
            {
                tracks = (int)(image.Length / trackBytes);
            }

            if (tracks * trackBytes > image.Length)
            {
                throw new ArgumentException(tracks + " tracks of " + trackBytes + " bytes are more than the image's " + image.Length + " bytes.");
            }

            if (reserved >= tracks)
            {
                throw new ArgumentException("The system tracks (" + reserved + ") leave no room for files on " + tracks + " tracks.");
            }

            if (skew > perTrack)
            {
                throw new ArgumentException("The skew (" + skew + ") is more than the sectors on a track (" + perTrack + ").");
            }

            CpmDiskParameters parameters = CpmDiskParameters.FromCpm3Macro(sectorSize, perTrack, tracks, blockSize, entries, reserved);
            if (entries * 32 > parameters.BlockCount * blockSize)
            {
                throw new ArgumentException("A directory of " + entries + " entries is larger than the disk.");
            }

            int records = parameters.BlockCount * (blockSize / 128);
            long dataStart = reserved * trackBytes;
            ICpmRecordMap map = skew == 1
                ? new LinearCpmRecordMap(dataStart, records)
                : new SkewedCpmRecordMap(dataStart, records, RecordSkew(perTrack, sectorSize / 128, skew));
            if (!CpmFileSystem.LooksLikeDirectory(CpmFileSystem.DirectoryBytes(image, parameters, map), parameters, out _))
            {
                throw new ArgumentException("There is no CP/M directory where these values put it (track " + reserved + ").");
            }

            CpmDriver driver = new CpmDriver();
            driver.MountAs(stream, readOnly, parameters, map);
            return driver;
        }

        // The skew table at the 128-byte record level SkewedCpmRecordMap takes: physical sectors in
        // the BIOS's order (CP/M 2.2 Alteration Guide, the sector translate table: each next sector
        // skew places on, the next free one when it is taken), each sector's records in order.
        internal static byte[] RecordSkew(int sectorsPerTrack, int recordsPerSector, int skew)
        {
            int[] order = new int[sectorsPerTrack];
            bool[] taken = new bool[sectorsPerTrack];
            int at = 0;
            for (int i = 0; i < sectorsPerTrack; i++)
            {
                while (taken[at])
                {
                    at = (at + 1) % sectorsPerTrack;
                }

                order[i] = at;
                taken[at] = true;
                at = (at + skew) % sectorsPerTrack;
            }

            byte[] table = new byte[sectorsPerTrack * recordsPerSector];
            for (int i = 0; i < sectorsPerTrack; i++)
            {
                for (int r = 0; r < recordsPerSector; r++)
                {
                    table[(i * recordsPerSector) + r] = checked((byte)((order[i] * recordsPerSector) + r + 1));
                }
            }

            return table;
        }

        private static Dictionary<string, string> Resolve(IReadOnlyDictionary<string, string> given)
        {
            Dictionary<string, string> v = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int i = 0; i < Options.Length; i++)
            {
                string value = given != null && given.TryGetValue(Options[i].Id, out string? g) ? g : Options[i].Default;
                string? wrong = Options[i].Check(value);
                if (wrong != null)
                {
                    throw new ArgumentException(Options[i].Label + ": " + wrong, Options[i].Id);
                }

                v[Options[i].Id] = value;
            }

            if (given != null)
            {
                using IEnumerator<KeyValuePair<string, string>> e = given.GetEnumerator();
                while (e.MoveNext())
                {
                    if (!v.ContainsKey(e.Current.Key))
                    {
                        throw new ArgumentException("Not a CP/M layout setting: " + e.Current.Key, e.Current.Key);
                    }
                }
            }

            return v;
        }

        private static int Int(Dictionary<string, string> v, string id) => int.Parse(v[id], CultureInfo.InvariantCulture);

        private static byte[] ReadFlat(Stream stream)
        {
            byte[] image = new byte[stream.Length];
            stream.Position = 0;
            stream.ReadExactly(image, 0, image.Length);
            return ImdDiskImage.IsImd(image) ? ImdDiskImage.Decode(image).Flat : image;
        }

        private static bool OpensNormally(byte[] image)
        {
            try
            {
                using CpmDriver probe = new CpmDriver();
                probe.Mount(new MemoryStream(image, writable: false), readOnly: true);
                return true;
            }
            catch (InvalidDataException)
            {
                return false;
            }
        }

        // The id of a disk that names its own layout, or null.
        private static string? MarkedId(byte[] image, bool amstrad, byte firstSector)
        {
            if (amstrad)
            {
                return firstSector switch
                {
                    0x41 => "amstrad-cpc-system",
                    0xC1 => "amstrad-cpc-data",
                    _ => "amstrad-pcw-180k",
                };
            }

            if (CpmDriver.IsD81Size(image.Length))
            {
                return "c128-1581";
            }

            if (image.Length >= 256 && CpmDriver.IsC128CpmBootSector(image.AsSpan(0, 256), out bool doubleSided))
            {
                return doubleSided ? "c128-1571" : "c128-1541";
            }

            return CpmDriver.IsD64Size(image.Length) ? "c64-1541" : null;
        }

        // The layout id of a plain-image candidate at this size (the blank-image ids where there is one).
        private static string FlatId(int candidate, long length)
        {
            switch (candidate)
            {
                case 0:
                    return length == 163840 ? "cpm86-160k" : "cpm86-320k";
                case 1:
                    return length == 204800 ? "kaypro2" : "kaypro4";
                case 2:
                    return "osborne1";
                case 3:
                    return "ibm3740";
                case 4:
                    return "epson-qx10";
                default:
                    return length switch
                    {
                        92160 => "tiki100-90k",
                        204800 => "tiki100-200k",
                        409600 => "tiki100-400k",
                        819200 => "tiki100-800k",
                        _ => "tiki100-hd",
                    };
            }
        }

        private static string MachineOf(string id, IReadOnlyList<BlankImageLayout> blank, string fallback = "")
        {
            for (int i = 0; i < blank.Count; i++)
            {
                if (blank[i].Id == id)
                {
                    return blank[i].Machine;
                }
            }

            if (id == "amstrad-cpc-system")
            {
                return "Amstrad CPC";
            }

            return fallback;
        }

        private static string NameOf(string id, IReadOnlyList<BlankImageLayout> blank)
        {
            for (int i = 0; i < blank.Count; i++)
            {
                if (blank[i].Id == id)
                {
                    return blank[i].Name;
                }
            }

            return id switch
            {
                "amstrad-cpc-system" => "System format - 40 tracks, 1 side, 9 x 512 (DSK file)",
                "ibm3740" => "8-inch single density - 77 tracks, 26 x 128, skew 6",
                "epson-qx10" => "40 tracks, 2 sides, 10 x 512 (system tracks 16 x 256)",
                _ => id,
            };
        }
    }
}
