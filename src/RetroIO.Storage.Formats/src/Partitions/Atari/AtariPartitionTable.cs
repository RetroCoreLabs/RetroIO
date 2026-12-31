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

namespace RetroIO.Storage.Formats.Atari.Partitions
{
    /// <summary>
    /// The partition table of an Atari ST hard disk.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Sector 0 is the root sector. All numbers have their high byte first:
    /// </para>
    /// <list type="table">
    /// <listheader><term>Offset</term><description>What</description></listheader>
    /// <item><term>156h</term><description>8 more entries, on disks made with the programs of ICD; otherwise boot code</description></item>
    /// <item><term>1C2h</term><description>The sectors of the disk</description></item>
    /// <item><term>1C6h</term><description>4 entries of 12 bytes: flags, 3 letters for the kind, first sector, number of sectors</description></item>
    /// <item><term>1F6h</term><description>The first sector and the length of the list of bad sectors</description></item>
    /// <item><term>1FEh</term><description>A word that makes the sum of all words 1234h when the sector can be run</description></item>
    /// </list>
    /// <para>
    /// For more than 4 partitions one entry has the kind XGM. It points at a sector of the same form, with the partition in the first
    /// entry, counted from that sector, and in the second entry the next XGM, counted from the first sector of the first XGM.
    /// </para>
    /// <para>
    /// The table has no mark. It counts when an entry is in use, has letters and digits as its kind, and lies on the disk. Sources:
    /// <c>block/partitions/atari.c</c> of Linux and <c>bios/disk.c</c> of EmuTOS.
    /// </para>
    /// </remarks>
    internal sealed class AtariPartitionTable
    {
        internal const int SectorSize = 512;
        internal const int EntrySize = 12;
        internal const int Entries = 4;
        internal const int EntriesAt = 0x1C6;
        internal const int DiskSizeAt = 0x1C2;
        internal const int BadSectorsAt = 0x1F6;
        internal const int SumAt = 0x1FE;
        internal const string Chain = "XGM";
        internal const byte InUse = 1;

        /// <summary>
        /// The most partitions: the letters from C to Z.
        /// </summary>
        internal const int MostPartitions = 24;

        private const int IcdEntriesAt = 0x156;
        private const int IcdEntries = 8;

        // The kinds that Linux takes in the entries of ICD, where there is boot code on other disks.
        private static readonly string[] IcdKinds = { "GEM", "BGM", "LNX", "SWP", "RAW" };

        private AtariPartitionTable(byte[] root)
        {
            Root = root;
        }

        /// <summary>
        /// Gets the root sector.
        /// </summary>
        internal byte[] Root { get; }

        /// <summary>
        /// Gets the sectors of the chain, in the order in which they were read.
        /// </summary>
        internal List<byte[]> ChainSectors { get; } = new List<byte[]>();

        /// <summary>
        /// Gets the partitions in the order of their letters.
        /// </summary>
        internal List<AtariPartition> Partitions { get; } = new List<AtariPartition>();

        /// <summary>
        /// Gets why the table must not be changed here, or an empty string when it can.
        /// </summary>
        internal string Problem { get; private set; } = string.Empty;

        /// <summary>
        /// Tells whether a sector is a root sector.
        /// </summary>
        /// <param name="sector">
        /// The first 512 bytes of the disk.
        /// </param>
        /// <param name="diskSectors">
        /// The sectors of the disk.
        /// </param>
        /// <returns>
        /// Whether an entry is good. A table without partitions is one too when it gives the size of this disk, as the table editor
        /// here writes it. The mark 55h AAh makes it the table of a PC.
        /// </returns>
        internal static bool IsRootSector(ReadOnlySpan<byte> sector, long diskSectors)
        {
            if (sector.Length < SectorSize || (sector[SumAt] == 0x55 && sector[SumAt + 1] == 0xAA))
            {
                return false;
            }

            int used = 0;
            for (int i = 0; i < Entries; i++)
            {
                ReadOnlySpan<byte> entry = sector.Slice(EntriesAt + i * EntrySize, EntrySize);
                if (IsGood(entry, diskSectors))
                {
                    return true;
                }

                used += entry[0] & InUse;
            }

            return used == 0 && GivesSizeOf(sector, diskSectors);
        }

        /// <summary>
        /// Tells whether a root sector gives the size of the disk it is on.
        /// </summary>
        /// <param name="sector">
        /// The root sector.
        /// </param>
        /// <param name="diskSectors">
        /// The sectors of the disk.
        /// </param>
        /// <returns>
        /// Whether the number is the same.
        /// </returns>
        internal static bool GivesSizeOf(ReadOnlySpan<byte> sector, long diskSectors) => diskSectors != 0 && Long(sector, DiskSizeAt) == diskSectors;

        /// <summary>
        /// Reads the partitions in the root sector itself, without a chain.
        /// </summary>
        /// <param name="sector">
        /// The root sector.
        /// </param>
        /// <param name="diskSectors">
        /// The sectors of the disk.
        /// </param>
        /// <returns>
        /// The partitions.
        /// </returns>
        internal static List<AtariPartition> InRootSector(ReadOnlySpan<byte> sector, long diskSectors)
        {
            List<AtariPartition> partitions = new List<AtariPartition>();
            for (int i = 0; i < Entries; i++)
            {
                ReadOnlySpan<byte> entry = sector.Slice(EntriesAt + i * EntrySize, EntrySize);
                if (IsGood(entry, diskSectors) && KindOf(entry) != Chain)
                {
                    partitions.Add(PartitionOf(entry, 0, partitions.Count + 1));
                }
            }

            return partitions;
        }

        /// <summary>
        /// Reads the table of a disk.
        /// </summary>
        /// <param name="image">
        /// The whole disk.
        /// </param>
        /// <returns>
        /// The table, or null when the disk has none.
        /// </returns>
        internal static AtariPartitionTable? Read(Stream image)
        {
            byte[] root = new byte[SectorSize];
            long diskSectors = image.Length / SectorSize;
            if (!ReadSector(image, 0, root) || !IsRootSector(root, diskSectors))
            {
                return null;
            }

            AtariPartitionTable table = new AtariPartitionTable(root);
            int chains = 0;
            for (int i = 0; i < Entries; i++)
            {
                byte[] entry = root.AsSpan(EntriesAt + i * EntrySize, EntrySize).ToArray();
                if ((entry[0] & InUse) == 0)
                {
                    continue;
                }

                if (!IsGood(entry, diskSectors))
                {
                    table.Problem = "An entry of the partition table is damaged, or its partition goes past the end of the disk image; the table is not changed";
                }

                if (!HasKind(entry))
                {
                    continue;
                }

                if (KindOf(entry) != Chain)
                {
                    table.Partitions.Add(PartitionOf(entry, 0, table.Partitions.Count + 1));
                    continue;
                }

                chains++;
                if (!table.FollowChain(image, Long(entry, 4)))
                {
                    table.Problem = "The chain of partitions is damaged, so it is not known which partitions there are; the table is not changed";
                }
            }

            if (chains > 1)
            {
                table.Problem = "The disk has more than one chain of partitions (XGM), and its table is not changed here";
            }
            else if (chains == 0)
            {
                table.ReadIcdEntries(diskSectors);
            }

            return table;
        }

        // Gives false when the chain is damaged. What was found before the damage stays in the list.
        private bool FollowChain(Stream image, long first)
        {
            long diskSectors = image.Length / SectorSize;
            HashSet<long> seen = new HashSet<long>();
            long at = first;
            while (seen.Count < MostPartitions && at != 0 && seen.Add(at))
            {
                byte[] sector = new byte[SectorSize];
                if (!ReadSector(image, at, sector))
                {
                    return false;
                }

                ChainSectors.Add(sector);
                ReadOnlySpan<byte> entry = sector.AsSpan(EntriesAt, EntrySize);
                if ((entry[0] & InUse) == 0 || !HasKind(entry))
                {
                    return false;
                }

                AtariPartition partition = PartitionOf(entry, at, Partitions.Count + 1);
                Partitions.Add(partition);
                if (partition.StartSector + partition.Sectors > diskSectors)
                {
                    return false;
                }

                ReadOnlySpan<byte> next = sector.AsSpan(EntriesAt + EntrySize, EntrySize);
                if ((next[0] & InUse) == 0)
                {
                    return true;
                }

                if (KindOf(next) != Chain)
                {
                    return false;
                }

                at = first + Long(next, 4);
            }

            return false; // a loop, or longer than there are letters
        }

        private void ReadIcdEntries(long diskSectors)
        {
            if (Array.IndexOf(IcdKinds, KindOf(Root.AsSpan(IcdEntriesAt, EntrySize))) < 0)
            {
                return;
            }

            for (int i = 0; i < IcdEntries; i++)
            {
                ReadOnlySpan<byte> entry = Root.AsSpan(IcdEntriesAt + i * EntrySize, EntrySize);
                if ((entry[0] & InUse) != 0 && Array.IndexOf(IcdKinds, KindOf(entry)) >= 0)
                {
                    Partitions.Add(PartitionOf(entry, 0, Partitions.Count + 1));
                    Problem = "The partition table was made with the programs of ICD and has entries that other programs do not know; it is not changed here";
                }
            }
        }

        private static bool IsGood(ReadOnlySpan<byte> entry, long diskSectors)
        {
            return (entry[0] & InUse) != 0 && HasKind(entry) && Long(entry, 4) != 0 && Long(entry, 8) != 0 && Long(entry, 4) + Long(entry, 8) <= diskSectors;
        }

        private static bool HasKind(ReadOnlySpan<byte> entry) => char.IsAsciiLetterOrDigit((char)entry[1]) && char.IsAsciiLetterOrDigit((char)entry[2]) && char.IsAsciiLetterOrDigit((char)entry[3]);

        private static string KindOf(ReadOnlySpan<byte> entry) => Encoding.Latin1.GetString(entry.Slice(1, 3));

        private static AtariPartition PartitionOf(ReadOnlySpan<byte> entry, long countedFrom, int number)
        {
            return new AtariPartition { Number = number, Flags = entry[0], Id = KindOf(entry), StartSector = countedFrom + Long(entry, 4), Sectors = Long(entry, 8) };
        }

        /// <summary>
        /// Writes an entry.
        /// </summary>
        /// <param name="sector">
        /// The root sector or a sector of the chain.
        /// </param>
        /// <param name="index">
        /// The place, from 0.
        /// </param>
        /// <param name="flags">
        /// The flags.
        /// </param>
        /// <param name="id">
        /// The kind.
        /// </param>
        /// <param name="start">
        /// The first sector, counted from where this entry counts.
        /// </param>
        /// <param name="sectors">
        /// The number of sectors.
        /// </param>
        internal static void SetEntry(byte[] sector, int index, byte flags, string id, long start, long sectors)
        {
            int at = EntriesAt + index * EntrySize;
            sector[at] = flags;
            Encoding.Latin1.GetBytes(id, 0, 3, sector, at + 1);
            SetLong(sector, at + 4, start);
            SetLong(sector, at + 8, sectors);
        }

        /// <summary>
        /// Adds the words of a sector.
        /// </summary>
        /// <param name="sector">
        /// The sector.
        /// </param>
        /// <returns>
        /// The sum: 1234h when TOS runs the sector.
        /// </returns>
        internal static int SumOf(ReadOnlySpan<byte> sector)
        {
            int sum = 0;
            for (int i = 0; i < SectorSize; i += 2)
            {
                sum += sector[i] << 8 | sector[i + 1];
            }

            return sum & 0xFFFF;
        }

        internal static long Long(ReadOnlySpan<byte> data, int at) => (long)data[at] << 24 | (long)data[at + 1] << 16 | (long)data[at + 2] << 8 | data[at + 3];

        internal static void SetLong(byte[] data, int at, long value)
        {
            data[at] = (byte)(value >> 24);
            data[at + 1] = (byte)(value >> 16);
            data[at + 2] = (byte)(value >> 8);
            data[at + 3] = (byte)value;
        }

        private static bool ReadSector(Stream image, long number, byte[] sector)
        {
            if ((number + 1) * SectorSize > image.Length)
            {
                return false;
            }

            image.Position = number * SectorSize;
            image.ReadExactly(sector, 0, SectorSize);
            return true;
        }
    }
}
