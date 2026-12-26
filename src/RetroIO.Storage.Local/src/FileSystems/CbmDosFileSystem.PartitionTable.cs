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
using System.Security.Cryptography;
using RetroIO.Storage.Core;
using RetroIO.Storage.Local.Drivers;

namespace RetroIO.Storage.Local.FileSystems
{
    /// <summary>
    /// Making, changing and deleting the partitions of a 1581 disk.
    /// </summary>
    /// <remarks>
    /// There is no table of its own: a partition is an entry in the directory, between those of the files, and its blocks are
    /// marked as used in the BAM. The numbers given here count the partitions in the order of the directory.
    /// <para>
    /// The drive can make a partition of any blocks, but opens only one that starts at sector 0 and has at least three whole
    /// tracks (1581 DOS source, part.src). Only those are made here. Others that are on a disk stay as they are.
    /// </para>
    /// <para>
    /// Partitions inside a partition are not shown or changed here.
    /// </para>
    /// </remarks>
    public partial class CbmDosFileSystem
    {
        private const string PartitionName = "name";
        private const int BlocksD81 = 80 * SectorsPerTrackD81;
        private const int EntriesInSector = 8;
        private const int BlockBytes = 256;

        // Three tracks each, on the 39 tracks before the directory and the 40 after it.
        private const int MostPartitions = 26;

        /// <summary>
        /// The directory and the BAM of a disk, as they were read.
        /// </summary>
        private sealed class PartitionTable
        {
            public List<BlockAddress> Places { get; } = new List<BlockAddress>();

            public List<byte[]> Sectors { get; } = new List<byte[]>();

            public required byte[][] Bam { get; init; }

            // The slots that hold a partition, and those that hold nothing. A slot is 8 times the sector plus the place in it.
            public List<int> Partitions { get; } = new List<int>();

            public List<int> Empty { get; } = new List<int>();

            public List<string> FileNames { get; } = new List<string>();

            public string Problem { get; set; } = string.Empty;

            public Span<byte> Entry(int slot) => Sectors[slot / EntriesInSector].AsSpan(slot % EntriesInSector * 32 + 2, GeosConvertFile.EntryLength);
        }

        /// <summary>
        /// Describes the partitions of a 1581 disk.
        /// </summary>
        /// <returns>
        /// The description, or <see langword="null"/> for another kind of disk.
        /// </returns>
        internal PartitionTableDescription? ReadPartitionTable()
        {
            EnsureInitialized();
            return IsD81 ? Describe(ReadTable()) : null;
        }

        /// <summary>
        /// Checks a plan and writes it.
        /// </summary>
        /// <param name="plan">
        /// The plan.
        /// </param>
        /// <exception cref="ArgumentException">
        /// Thrown when the plan is wrong.
        /// </exception>
        /// <exception cref="IOException">
        /// Thrown when the disk is read-only, is no 1581 disk, or cannot be changed.
        /// </exception>
        internal void WritePartitions(PartitionPlan plan)
        {
            ArgumentNullException.ThrowIfNull(plan);
            PartitionTable table = ReadTableToChange();
            PartitionTableDescription description = Describe(table);
            PartitionCheck check = PartitionPlanChecker.Require(description, plan);

            byte[][] entries = new byte[plan.Partitions.Count][];
            for (int i = 0; i < entries.Length; i++)
            {
                entries[i] = EntryOf(table, description, plan.Partitions[i]);
            }

            // Until the directory is written, both the old and the new partitions have their blocks. When writing stops halfway,
            // some blocks are lost until the disk is validated, but no block is free that a partition uses.
            for (int i = 0; i < entries.Length; i++)
            {
                Mark(table.Bam, entries[i], free: false);
            }

            List<int> old = new List<int>(table.Partitions);
            byte[][] oldEntries = new byte[old.Count][];
            for (int i = 0; i < oldEntries.Length; i++)
            {
                oldEntries[i] = table.Entry(old[i]).ToArray();
            }

            int[] slots = SlotsFor(table, plan);
            WriteBam(table.Bam);
            _disk!.Flush();
            for (int i = 0; i < old.Count; i++)
            {
                table.Entry(old[i])[0] = 0; // as the drive scratches it
            }

            for (int i = 0; i < entries.Length; i++)
            {
                entries[i].CopyTo(table.Entry(slots[i]));
            }

            // From the last sector to the first. A new sector is then written before the link to it, and an entry that has to make
            // room is written in its new place before the old one is overwritten. The device keeps blocks until it is flushed and
            // then writes them in the order of the disk, so each is flushed.
            for (int i = table.Sectors.Count - 1; i >= 0; i--)
            {
                _disk.WriteBlock(table.Places[i], table.Sectors[i]);
                _disk.Flush();
            }

            for (int i = 0; i < oldEntries.Length; i++)
            {
                Mark(table.Bam, oldEntries[i], free: true);
            }

            for (int i = 0; i < entries.Length; i++)
            {
                Mark(table.Bam, entries[i], free: false);
            }

            WriteBam(table.Bam);

            // What an older partition left at the same place must not be taken for the files of the new one.
            for (int i = 0; i < check.MustBeFormatted.Count; i++)
            {
                _disk.WriteBlock(BlockAddress.FromTrackSector(entries[check.MustBeFormatted[i]][1], 0), new byte[_disk.BlockSize]);
            }

            _disk.Flush();
        }

        /// <summary>
        /// Makes an empty directory in a partition. The files in it are lost.
        /// </summary>
        /// <param name="number">
        /// The number of the partition.
        /// </param>
        /// <param name="options">
        /// The name and the id.
        /// </param>
        /// <exception cref="ArgumentException">
        /// Thrown when there is no such partition, or an option is not allowed.
        /// </exception>
        /// <exception cref="IOException">
        /// Thrown when the disk is read-only or the drive could not open the partition.
        /// </exception>
        internal void FormatPartition(int number, IReadOnlyDictionary<string, string> options)
        {
            PartitionTable table = ReadTableToChange();
            if (number < 1 || number > table.Partitions.Count)
            {
                throw new ArgumentException($"There is no partition {number} on this disk", nameof(number));
            }

            byte[] entry = table.Entry(table.Partitions[number - 1]).ToArray();
            string name = EntryName(entry);
            if (table.Problem.Length != 0 || !CanHoldFiles(entry))
            {
                throw new IOException(table.Problem.Length != 0 ? table.Problem : $"{name} cannot be formatted: the drive opens only partitions that start at sector 0 and have at least three whole tracks");
            }

            string diskName = CommodoreDiskDriverProvider.DiskName.ValueIn(options);
            string id = CommodoreDiskDriverProvider.DiskId.ValueIn(options);
            new CbmDosFileSystem(_disk!, entry[1], LastTrack(entry), "/" + name, _dated).Format(diskName, id);
        }

        private PartitionTable ReadTableToChange()
        {
            EnsureInitialized();
            if (_disk!.IsReadOnly)
            {
                throw new IOException("The disk is open read-only");
            }

            return IsD81 ? ReadTable() : throw new IOException("This disk cannot have partitions");
        }

        private PartitionTable ReadTable()
        {
            PartitionTable table = new PartitionTable { Bam = ReadBam() };
            try
            {
                byte track = (byte)_directoryTrack;
                byte sector = FirstDirSector;
                while (track != 0)
                {
                    byte[] data = new byte[_disk!.BlockSize];
                    ReadLinkedBlock(track, sector, data);
                    if (track != _directoryTrack || table.Sectors.Count == SectorsPerTrackD81)
                    {
                        // The drive makes the directory grow on its own track only, so this is not a directory it made.
                        table.Problem = "The directory of the disk is damaged, and the partitions are not changed";
                        break;
                    }

                    table.Places.Add(BlockAddress.FromTrackSector(track, sector));
                    table.Sectors.Add(data);
                    track = data[0];
                    sector = data[1];
                }
            }
            catch (InvalidDataException error)
            {
                table.Problem = error.Message;
            }

            for (int slot = 0; slot < table.Sectors.Count * EntriesInSector; slot++)
            {
                ReadOnlySpan<byte> entry = table.Entry(slot);
                if ((entry[0] & 0x80) == 0)
                {
                    table.Empty.Add(slot);
                }
                else if ((entry[0] & 0x07) != PartitionType)
                {
                    table.FileNames.Add(EntryName(entry));
                }
                else
                {
                    table.Partitions.Add(slot);
                    int first = FirstBlock(entry);
                    int end = first + BlocksOf(entry);
                    int directory = (_directoryTrack - 1) * SectorsPerTrackD81;
                    if (entry[1] == 0 || entry[2] >= SectorsPerTrackD81 || end == first || end > BlocksD81 || (first < directory + SectorsPerTrackD81 && end > directory))
                    {
                        table.Problem = $"The partition {EntryName(entry)} is not possible on this disk, and the partitions are not changed";
                    }
                }
            }

            return table;
        }

        private static int FirstBlock(ReadOnlySpan<byte> entry) => (entry[1] - 1) * SectorsPerTrackD81 + entry[2];

        private PartitionTableDescription Describe(PartitionTable table)
        {
            List<PartitionPiece> pieces = new List<PartitionPiece>();
            bool[] inPartition = new bool[BlocksD81];
            for (int i = 0; i < table.Partitions.Count; i++)
            {
                ReadOnlySpan<byte> entry = table.Entry(table.Partitions[i]);
                int first = Math.Max(FirstBlock(entry), 0);
                int blocks = BlocksOf(entry);
                for (int block = first; block < Math.Min(first + blocks, BlocksD81); block++)
                {
                    inPartition[block] = true;
                }

                pieces.Add(new PartitionPiece
                {
                    Number = i + 1,
                    Start = first * BlockBytes,
                    Size = blocks * BlockBytes,
                    HasFileSystem = IsSubdirectory(entry),
                    CanFormat = table.Problem.Length == 0 && CanHoldFiles(entry),
                    Settings = new Dictionary<string, string> { { PartitionName, EntryName(entry) } },
                });
            }

            AddTakenTracks(table, inPartition, pieces);
            const int Track = SectorsPerTrackD81 * BlockBytes;
            int room = table.Partitions.Count + table.Empty.Count + FreeOnTrack(table.Bam, _directoryTrack) * EntriesInSector;
            return new PartitionTableDescription
            {
                Name = "Commodore 1581",
                Version = VersionOf(table),
                WhyNotChangeable = table.Problem,
                Pieces = PartitionPlanChecker.WithFreeRoom(pieces, 0, BlocksD81 * BlockBytes, Track),
                MaximumPartitions = Math.Max(table.Partitions.Count, Math.Min(room, MostPartitions)),
                Step = Track,
                MinimumSize = SmallestSubdirectory * Track,
                FirstByte = 0,
                EndByte = BlocksD81 * BlockBytes,
                Settings = new[]
                {
                    // What a C64 can type without Shift, less what the drive or a path here takes for something else.
                    new OptionDescription { Id = PartitionName, Label = "Name", Kind = OptionKind.Text, Default = FreePartitionName(table), MinLength = 1, MaxLength = 16, PrintableAsciiOnly = true, ForbiddenCharacters = ",=*?:$/\"@[\\]^_`{|}~" },
                },
                NameSetting = PartitionName,
                NamesInUse = table.FileNames,
                SettingsThatLoseFiles = Array.Empty<string>(),
                FormatOptions = new[] { CommodoreDiskDriverProvider.DiskName, CommodoreDiskDriverProvider.DiskId },
            };
        }

        // Adds the tracks where a block is used that is in no partition: files, and the directory of the disk.
        private void AddTakenTracks(PartitionTable table, bool[] inPartition, List<PartitionPiece> pieces)
        {
            int from = 0;
            for (int track = 1; track <= 81; track++)
            {
                bool taken = track == _directoryTrack;
                for (int sector = 0; sector < SectorsPerTrackD81 && track <= 80; sector++)
                {
                    int block = (track - 1) * SectorsPerTrackD81 + sector;
                    taken |= !inPartition[block] && !IsFree(table.Bam, block);
                }

                if (taken && from == 0)
                {
                    from = track;
                }
                else if (!taken && from != 0)
                {
                    pieces.Add(new PartitionPiece { IsTaken = true, Start = (from - 1) * SectorsPerTrackD81 * BlockBytes, Size = (track - from) * SectorsPerTrackD81 * BlockBytes });
                    from = 0;
                }
            }
        }

        private static string VersionOf(PartitionTable table)
        {
            using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            for (int i = 0; i < table.Bam.Length; i++)
            {
                hash.AppendData(table.Bam[i]);
            }

            for (int i = 0; i < table.Sectors.Count; i++)
            {
                hash.AppendData(table.Sectors[i]);
            }

            return Convert.ToHexString(hash.GetHashAndReset());
        }

        // The first of PART1, PART2 and so on that is not in use.
        private static string FreePartitionName(PartitionTable table)
        {
            HashSet<string> names = new HashSet<string>(table.FileNames, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < table.Partitions.Count; i++)
            {
                names.Add(EntryName(table.Entry(table.Partitions[i])));
            }

            int number = 1;
            while (names.Contains("PART" + number.ToString(CultureInfo.InvariantCulture)))
            {
                number++;
            }

            return "PART" + number.ToString(CultureInfo.InvariantCulture);
        }

        // The directory entry of a partition in the plan. What is not changed stays, such as the lock.
        private static byte[] EntryOf(PartitionTable table, PartitionTableDescription description, PlannedPartition wanted)
        {
            PartitionPiece? now = PartitionPlanChecker.Find(description, wanted.Number);
            byte[] entry = now == null ? new byte[GeosConvertFile.EntryLength] : table.Entry(table.Partitions[wanted.Number - 1]).ToArray();
            string name = PartitionPlanChecker.ValueOf(description.Settings[0], wanted, now);
            if (now == null)
            {
                entry[0] = 0x80 | PartitionType; // closed
            }

            if (now == null || name != now.Settings[PartitionName])
            {
                WriteDiskName(entry, GeosConvertFile.EntryNameOffset, name);
            }

            if (now == null || wanted.Start != now.Start || wanted.Size != now.Size)
            {
                int blocks = (int)(wanted.Size / BlockBytes);
                entry[1] = (byte)(wanted.Start / BlockBytes / SectorsPerTrackD81 + 1);
                entry[2] = 0;
                entry[GeosConvertFile.EntryBlocksOffset] = (byte)blocks;
                entry[GeosConvertFile.EntryBlocksOffset + 1] = (byte)(blocks >> 8);
            }

            return entry;
        }

        // Finds a slot for each partition of the plan, in the order of the plan. A partition stays in its slot when it can, so that
        // little is written. The directory grows when it is full.
        private int[] SlotsFor(PartitionTable table, PartitionPlan plan)
        {
            List<int> usable = new List<int>(table.Partitions);
            usable.AddRange(table.Empty);
            usable.Sort();
            int[] slots = new int[plan.Partitions.Count];
            int last = -1;
            for (int i = 0; i < slots.Length; i++)
            {
                int number = plan.Partitions[i].Number;
                int own = number == 0 ? -1 : table.Partitions[number - 1];
                int at = usable.FindIndex(slot => slot > last);
                if (own > last)
                {
                    last = own;
                }
                else if (at >= 0 || GrowDirectory(table, usable))
                {
                    last = usable[at >= 0 ? at : usable.Count - EntriesInSector];
                }
                else
                {
                    // The directory cannot grow, so the entries move together. There is room: the plan was checked for it.
                    return usable.GetRange(0, slots.Length).ToArray();
                }

                slots[i] = last;
            }

            return slots;
        }

        // Adds an empty sector to the directory, in memory only.
        private bool GrowDirectory(PartitionTable table, List<int> usable)
        {
            for (int sector = 0; sector < SectorsPerTrackD81; sector++)
            {
                int block = (_directoryTrack - 1) * SectorsPerTrackD81 + sector;
                if (IsFree(table.Bam, block))
                {
                    SetFree(table.Bam, block, free: false);
                    byte[] last = table.Sectors[table.Sectors.Count - 1];
                    last[0] = (byte)_directoryTrack;
                    last[1] = (byte)sector;
                    byte[] added = new byte[_disk!.BlockSize];
                    added[1] = 0xFF;
                    for (int i = 0; i < EntriesInSector; i++)
                    {
                        usable.Add(table.Sectors.Count * EntriesInSector + i);
                    }

                    table.Places.Add(BlockAddress.FromTrackSector((byte)_directoryTrack, (byte)sector));
                    table.Sectors.Add(added);
                    return true;
                }
            }

            return false;
        }

        private static void Mark(byte[][] bam, ReadOnlySpan<byte> entry, bool free)
        {
            int first = FirstBlock(entry);
            int end = first + BlocksOf(entry);
            for (int block = first; block < end; block++)
            {
                SetFree(bam, block, free);
            }
        }

        // The BAM sector, and where the 6 bytes of the track of a block start in it: the count and 40 bits.
        private static byte[] BamOf(byte[][] bam, int block, out int entry)
        {
            int track = block / SectorsPerTrackD81;
            entry = 0x10 + track % 40 * 6;
            return bam[track / 40];
        }

        private static bool IsFree(byte[][] bam, int block)
        {
            byte[] sector = BamOf(bam, block, out int entry);
            int bit = block % SectorsPerTrackD81;
            return (sector[entry + 1 + bit / 8] & 1 << bit % 8) != 0;
        }

        private static void SetFree(byte[][] bam, int block, bool free)
        {
            if (IsFree(bam, block) != free)
            {
                byte[] sector = BamOf(bam, block, out int entry);
                int bit = block % SectorsPerTrackD81;
                sector[entry + 1 + bit / 8] ^= (byte)(1 << bit % 8);
                sector[entry] = (byte)(sector[entry] + (free ? 1 : -1));
            }
        }

        private static int FreeOnTrack(byte[][] bam, int track)
        {
            int free = 0;
            for (int sector = 0; sector < SectorsPerTrackD81; sector++)
            {
                free += IsFree(bam, (track - 1) * SectorsPerTrackD81 + sector) ? 1 : 0;
            }

            return free;
        }
    }
}
