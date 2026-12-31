//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using RetroIO.Storage.Core;
using RetroIO.Storage.Formats.Drivers;
using RetroIO.Storage.Formats.Partitions;
using static RetroIO.Storage.Formats.Atari.Partitions.AtariPartitionTable;

namespace RetroIO.Storage.Formats.Atari.Partitions
{
    /// <summary>
    /// Changes the partition table of an Atari ST hard disk.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Up to 4 partitions stand in the root sector. With more, the first 3 stand there, and the others in a chain. A sector of the
    /// chain lies right before its partition, so the sector before a partition is shown as a part of it when nothing else is there:
    /// no other partition can then be put on it.
    /// </para>
    /// <para>
    /// The boot code, the list of bad sectors, and the flags and the kind of a partition that stays where it is, are kept.
    /// </para>
    /// </remarks>
    internal sealed class AtariTableEditor
    {
        internal const string Kind = "kind";

        /// <summary>
        /// Partitions made here begin and end at a multiple of this, and the first of these pieces is left to the table, the list of bad
        /// sectors and the start-up program of the disk. A choice of this library: it is a multiple of every sector size of TOS.
        /// </summary>
        internal const long Step = 65536;

        /// <summary>
        /// The most partitions in a root sector without a chain, and the most beside a chain.
        /// </summary>
        private const int WithoutChain = Entries;
        private const int BesideChain = Entries - 1;

        private readonly Stream _image;
        private readonly AtariPartitionTable _table;
        private readonly string _version;

        private AtariTableEditor(Stream image, AtariPartitionTable table)
        {
            _image = image;
            _table = table;
            using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            hash.AppendData(table.Root);
            for (int i = 0; i < table.ChainSectors.Count; i++)
            {
                hash.AppendData(table.ChainSectors[i]);
            }

            _version = Convert.ToHexString(hash.GetHashAndReset());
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
        internal static AtariTableEditor? Read(Stream image)
        {
            AtariPartitionTable? table = AtariPartitionTable.Read(image);
            return table == null ? null : new AtariTableEditor(image, table);
        }

        private long BadSectorsStart => Long(_table.Root, BadSectorsAt);

        private long BadSectorsCount => BadSectorsStart == 0 ? 0 : Long(_table.Root, BadSectorsAt + 4);

        // Whether the sector before a partition is free or holds its place in the chain.
        private bool HasSectorBefore(AtariPartition partition)
        {
            long before = partition.StartSector - 1;
            bool free = before > 0 && (before < BadSectorsStart || before >= BadSectorsStart + BadSectorsCount);
            for (int i = 0; free && i < _table.Partitions.Count; i++)
            {
                AtariPartition other = _table.Partitions[i];
                free = before < other.StartSector || before >= other.StartSector + other.Sectors;
            }

            return free;
        }

        /// <summary>
        /// Describes the table.
        /// </summary>
        /// <param name="hasFileSystem">
        /// Says whether the partition with a number can be opened.
        /// </param>
        /// <returns>
        /// The description.
        /// </returns>
        internal PartitionTableDescription Describe(Func<int, bool> hasFileSystem)
        {
            List<PartitionPiece> pieces = new List<PartitionPiece>();
            List<string> kinds = new List<string> { AtariPartition.SmallFiles };
            List<string> labels = new List<string> { "Files of TOS (GEM, or BGM from 16 MB)" };
            bool allCanBeInChain = true;
            for (int i = 0; i < _table.Partitions.Count; i++)
            {
                AtariPartition partition = _table.Partitions[i];
                string kind = partition.HasFilesOfTos ? AtariPartition.SmallFiles : partition.Id;
                if (!kinds.Contains(kind))
                {
                    kinds.Add(kind);
                    labels.Add(kind);
                }

                int before = HasSectorBefore(partition) ? SectorSize : 0;
                allCanBeInChain &= before != 0;
                pieces.Add(new PartitionPiece
                {
                    Number = partition.Number,
                    Start = partition.Start - before,
                    Size = partition.Size + before,
                    HasFileSystem = hasFileSystem(partition.Number),
                    CanFormat = WhyNotFormatted(partition).Length == 0,
                    Settings = new Dictionary<string, string> { { Kind, kind } },
                });
            }

            int count = pieces.Count;
            if (BadSectorsCount != 0)
            {
                pieces.Add(new PartitionPiece { IsTaken = true, Start = BadSectorsStart * SectorSize, Size = BadSectorsCount * SectorSize });
            }

            long end = _image.Length / Step * Step;
            return new PartitionTableDescription
            {
                Name = "Atari ST (AHDI root sector)",
                Version = _version,
                WhyNotChangeable = _table.Problem,
                Pieces = PartitionPlanChecker.WithFreeRoom(pieces, Step, end, Step),
                MaximumPartitions = allCanBeInChain ? MostPartitions : Math.Max(count, WithoutChain),
                Step = Step,
                MinimumSize = Step,
                FirstByte = Step,
                EndByte = end,
                Settings = new[]
                {
                    new OptionDescription { Id = Kind, Label = "Kind", Kind = OptionKind.Choice, Default = AtariPartition.SmallFiles, Choices = kinds, ChoiceLabels = labels },
                },
                NameSetting = string.Empty,
                SettingsThatLoseFiles = new[] { Kind },
                SizeRules = new[]
                {
                    new PartitionSizeRule { Setting = Kind, Value = AtariPartition.SmallFiles, Minimum = AtariHardDiskFormat.SmallestSize, Maximum = AtariHardDiskFormat.LargestSize, Step = Step },
                },
                NumbersByPlace = true,
                FormatOptions = new[] { PcFloppyDriverProvider.VolumeLabel },
            };
        }

        /// <summary>
        /// Finds a partition by its number.
        /// </summary>
        /// <param name="number">
        /// The place in the table, from 1.
        /// </param>
        /// <returns>
        /// The partition, or null.
        /// </returns>
        internal AtariPartition? Find(int number) => number >= 1 && number <= _table.Partitions.Count ? _table.Partitions[number - 1] : null;

        /// <summary>
        /// Says why a partition cannot be formatted here.
        /// </summary>
        /// <param name="partition">
        /// The partition.
        /// </param>
        /// <returns>
        /// The reason, or an empty string when it can.
        /// </returns>
        internal string WhyNotFormatted(AtariPartition partition)
        {
            if (!partition.HasFilesOfTos)
            {
                return $"Partition {partition.Number} is of the kind {partition.Id}, and only GEM and BGM partitions can be formatted here";
            }

            if (partition.StartSector == 0 || partition.StartSector + partition.Sectors > _image.Length / SectorSize)
            {
                return $"Partition {partition.Number} is not inside the disk image";
            }

            for (int i = 0; i < _table.Partitions.Count; i++)
            {
                AtariPartition other = _table.Partitions[i];
                if (other.Number != partition.Number && other.StartSector < partition.StartSector + partition.Sectors && partition.StartSector < other.StartSector + other.Sectors)
                {
                    return $"Partition {partition.Number} overlaps partition {other.Number}, which formatting would destroy";
                }
            }

            return AtariHardDiskFormat.SectorSizeFor(partition.Size) == 0 ? $"Partition {partition.Number} is too small or too large for the files of TOS" : string.Empty;
        }

        /// <summary>
        /// Writes a plan that was checked.
        /// </summary>
        /// <param name="plan">
        /// The plan.
        /// </param>
        /// <param name="mustBeFormatted">
        /// The places in the plan of the partitions that get no files.
        /// </param>
        /// <exception cref="IOException">
        /// Thrown when a partition would have to be in the chain and there is no room before it. Nothing was written.
        /// </exception>
        internal void Write(PartitionPlan plan, IReadOnlyList<int> mustBeFormatted)
        {
            int[] order = PartitionPlanChecker.OrderOnDisk(plan);
            AtariPartition[] partitions = new AtariPartition[order.Length];
            HashSet<int> unformatted = new HashSet<int>(mustBeFormatted);
            for (int i = 0; i < order.Length; i++)
            {
                partitions[i] = PartitionFor(plan.Partitions[order[i]], unformatted.Contains(order[i]), i + 1);
            }

            int inRoot = partitions.Length > WithoutChain ? BesideChain : partitions.Length;
            for (int i = inRoot; i < partitions.Length; i++)
            {
                AtariPartition? now = Find(plan.Partitions[order[i]].Number);
                if (now != null && now.StartSector == partitions[i].StartSector && !HasSectorBefore(now))
                {
                    throw new IOException($"Partition {now.Number} has no free sector before it, so it must be one of the first {BesideChain}, or there can be only {WithoutChain} partitions");
                }
            }

            // The chain first: the root sector points at it.
            for (int i = inRoot; i < partitions.Length; i++)
            {
                byte[] sector = new byte[SectorSize];
                SetEntry(sector, 0, partitions[i].Flags, partitions[i].Id, 1, partitions[i].Sectors);
                if (i + 1 < partitions.Length)
                {
                    SetEntry(sector, 1, InUse, Chain, partitions[i + 1].StartSector - partitions[inRoot].StartSector, partitions[i + 1].Sectors + 1);
                }

                WriteSector(partitions[i].StartSector - 1, sector);
            }

            PartitionStream.FlushToDisk(_image);
            WriteSector(0, RootFor(_table.Root, _image.Length / SectorSize, partitions));
            PartitionStream.FlushToDisk(_image);

            // What an older partition left at the same place must not be taken for the files of the new one.
            for (int i = 0; i < partitions.Length; i++)
            {
                if (unformatted.Contains(order[i]))
                {
                    WriteSector(partitions[i].StartSector, new byte[SectorSize]);
                }
            }

            PartitionStream.FlushToDisk(_image);
        }

        private AtariPartition PartitionFor(PlannedPartition wanted, bool changed, int number)
        {
            AtariPartition? now = Find(wanted.Number);
            if (now != null && !changed)
            {
                return new AtariPartition { Number = number, Flags = now.Flags, Id = now.Id, StartSector = now.StartSector, Sectors = now.Sectors };
            }

            string? kind = null;
            wanted.Settings.TryGetValue(Kind, out kind);
            kind ??= now?.Id ?? AtariPartition.SmallFiles;
            return NewPartition(number, now?.Flags ?? InUse, kind, wanted.Start, wanted.Size);
        }

        /// <summary>
        /// Describes a new partition in a piece of the disk. Its first sector is left for the chain.
        /// </summary>
        /// <param name="number">
        /// The number, from 1.
        /// </param>
        /// <param name="flags">
        /// The flags.
        /// </param>
        /// <param name="kind">
        /// The kind; for files of TOS the size decides between GEM and BGM.
        /// </param>
        /// <param name="start">
        /// The first byte of the piece.
        /// </param>
        /// <param name="size">
        /// The bytes of the piece.
        /// </param>
        /// <returns>
        /// The partition.
        /// </returns>
        internal static AtariPartition NewPartition(int number, byte flags, string kind, long start, long size)
        {
            long sectors = size / SectorSize - 1;
            if (kind == AtariPartition.SmallFiles || kind == AtariPartition.LargeFiles)
            {
                kind = sectors * SectorSize < AtariHardDiskFormat.LargeFrom ? AtariPartition.SmallFiles : AtariPartition.LargeFiles;
            }

            return new AtariPartition { Number = number, Flags = flags, Id = kind, StartSector = start / SectorSize + 1, Sectors = sectors };
        }

        /// <summary>
        /// Makes a root sector.
        /// </summary>
        /// <param name="old">
        /// The root sector whose other parts are kept.
        /// </param>
        /// <param name="diskSectors">
        /// The sectors of the disk.
        /// </param>
        /// <param name="partitions">
        /// The partitions by their place on the disk.
        /// </param>
        /// <returns>
        /// The sector.
        /// </returns>
        internal static byte[] RootFor(byte[] old, long diskSectors, AtariPartition[] partitions)
        {
            bool canBeRun = SumOf(old) == 0x1234;
            byte[] root = (byte[])old.Clone();
            root.AsSpan(EntriesAt, Entries * EntrySize).Clear();
            SetLong(root, DiskSizeAt, diskSectors);
            int inRoot = partitions.Length > WithoutChain ? BesideChain : partitions.Length;
            for (int i = 0; i < inRoot; i++)
            {
                SetEntry(root, i, partitions[i].Flags, partitions[i].Id, partitions[i].StartSector, partitions[i].Sectors);
            }

            if (inRoot < partitions.Length)
            {
                long first = partitions[inRoot].StartSector - 1;
                AtariPartition last = partitions[partitions.Length - 1];
                SetEntry(root, inRoot, InUse, Chain, first, last.StartSector + last.Sectors - first);
            }

            SetSum(root, canBeRun);
            if (root[SumAt] == 0x55 && root[SumAt + 1] == 0xAA)
            {
                // This would make it the table of a PC. One sector more changes the sum, and EmuTOS takes a size that is too large.
                SetLong(root, DiskSizeAt, diskSectors + 1);
                SetSum(root, canBeRun);
            }

            return root;
        }

        // A sector that TOS could run before keeps that, and another one must not get it.
        private static void SetSum(byte[] root, bool canBeRun)
        {
            root[SumAt] = 0;
            root[SumAt + 1] = 0;
            int word = ((canBeRun ? 0x1234 : 0x1235) - SumOf(root)) & 0xFFFF;
            root[SumAt] = (byte)(word >> 8);
            root[SumAt + 1] = (byte)word;
        }

        private void WriteSector(long number, byte[] sector)
        {
            _image.Position = number * SectorSize;
            _image.Write(sector, 0, SectorSize);
        }
    }
}
