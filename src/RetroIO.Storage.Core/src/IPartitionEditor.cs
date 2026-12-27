//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;

namespace RetroIO.Storage.Core
{
    /// <summary>
    /// A disk driver that can change the partitions of the open disk.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The program reads the table, makes a <see cref="PartitionPlan"/> from it, shows what <see cref="CheckPartitions"/> says
    /// about the plan, and writes it. Nothing is changed before <see cref="WritePartitions"/>. A new partition, or one that got
    /// another place, size or file system, has to be formatted afterwards.
    /// </para>
    /// <para>
    /// The open driver shows every change at once; the disk does not have to be opened again. A partition that is not formatted is
    /// in the list of the first level, but not as a folder, and opening it gives an <see cref="System.IO.IOException"/> that
    /// says so.
    /// </para>
    /// <para>
    /// Whether the open disk allows it is in <see cref="IFileSystemDriver.CapabilitiesAt"/>:
    /// <see cref="DriverCapabilities.ChangePartitions"/> for the first level, and <see cref="DriverCapabilities.Format"/> for a
    /// partition that can be formatted.
    /// </para>
    /// </remarks>
    public interface IPartitionEditor
    {
        /// <summary>
        /// Reads the partition table as it is on the disk now.
        /// </summary>
        /// <returns>
        /// The table, or <see langword="null"/> when the disk has none.
        /// </returns>
        PartitionTableDescription? ReadPartitionTable();

        /// <summary>
        /// Says what is wrong with a plan and what it costs. Nothing is written.
        /// </summary>
        /// <param name="plan">
        /// The plan.
        /// </param>
        /// <returns>
        /// The problems and the partitions that lose their files.
        /// </returns>
        PartitionCheck CheckPartitions(PartitionPlan plan);

        /// <summary>
        /// Writes a plan to the disk.
        /// </summary>
        /// <remarks>
        /// The partition at place i of <see cref="PartitionPlan.Partitions"/> then has the number at place i of
        /// <see cref="PartitionCheck.Numbers"/>. The part of the table that
        /// makes the new partitions count is written last: when writing stops halfway, the disk has the old table or the new one.
        /// A 1581 disk has no such part when its directory is longer than one block. There a stop between two blocks can leave some
        /// of the changes undone, but every partition that keeps its place in the order is still on the disk.
        /// An Atari disk with more than four partitions has a list that goes from partition to partition. A stop while that is written
        /// can hide partitions from the fourth on, but no files are overwritten.
        /// Where files are moved (<see cref="PartitionCheck.MovesFiles"/>) the partitions are moved one after another. A stop then
        /// damages the partition that is just being moved, when its old and its new place overlap; the others are whole.
        /// <para>
        /// Writing cannot be stopped by the caller, because of that.
        /// </para>
        /// </remarks>
        /// <param name="plan">
        /// The plan.
        /// </param>
        /// <param name="progress">
        /// Gets the part that is done, from 0 to 1, when files are moved, which can take long. It is not called otherwise.
        /// </param>
        /// <exception cref="ArgumentException">
        /// Thrown when <see cref="CheckPartitions"/> has a problem with the plan. Nothing was written.
        /// </exception>
        /// <exception cref="System.IO.IOException">
        /// Thrown when the table is no longer the one the plan was made from, or cannot be changed. Nothing was written.
        /// </exception>
        void WritePartitions(PartitionPlan plan, IProgress<double>? progress = null);

        /// <summary>
        /// Makes an empty file system in a partition. The files in it are lost.
        /// </summary>
        /// <remarks>
        /// Only the blocks of the empty file system are written, so this is quick for every size.
        /// </remarks>
        /// <param name="number">
        /// The <see cref="PartitionPiece.Number"/> of the partition.
        /// </param>
        /// <param name="options">
        /// Values for <see cref="PartitionTableDescription.FormatOptions"/>; a missing one takes its default.
        /// </param>
        /// <exception cref="ArgumentException">
        /// Thrown when there is no such partition, or an option is not allowed.
        /// </exception>
        /// <exception cref="System.IO.IOException">
        /// Thrown when the disk is read-only or this kind of partition cannot be formatted here.
        /// </exception>
        void FormatPartition(int number, IReadOnlyDictionary<string, string> options);
    }

    /// <summary>
    /// A partition table: what is in it, and what it can hold.
    /// </summary>
    public sealed class PartitionTableDescription
    {
        /// <summary>
        /// Gets the kind of table, for people.
        /// </summary>
        public required string Name { get; init; }

        /// <summary>
        /// Gets a mark that is different when anything in the table is different. A plan carries it.
        /// </summary>
        public required string Version { get; init; }

        /// <summary>
        /// Gets why this table cannot be changed, or an empty string when it can.
        /// </summary>
        public string WhyNotChangeable { get; init; } = string.Empty;

        /// <summary>
        /// Gets the partitions, the free room between them and the room that is taken by something else, in the order they have on the disk. The start and the size of a free
        /// piece are multiples of <see cref="Step"/>, so a new partition can take a whole piece as it is.
        /// </summary>
        public required IReadOnlyList<PartitionPiece> Pieces { get; init; }

        /// <summary>
        /// Gets the largest number of partitions.
        /// </summary>
        public required int MaximumPartitions { get; init; }

        /// <summary>
        /// Gets the number of bytes that the start and the size of a partition must be a multiple of.
        /// </summary>
        public required long Step { get; init; }

        /// <summary>
        /// Gets the smallest size of a partition in bytes.
        /// </summary>
        public required long MinimumSize { get; init; }

        /// <summary>
        /// Gets the first byte that partitions may use.
        /// </summary>
        public required long FirstByte { get; init; }

        /// <summary>
        /// Gets the byte after the last one that partitions may use.
        /// </summary>
        public required long EndByte { get; init; }

        /// <summary>
        /// Gets the settings each partition has, such as its name.
        /// </summary>
        public required IReadOnlyList<OptionDescription> Settings { get; init; }

        /// <summary>
        /// Gets the id of the setting that names a partition. Two partitions cannot be given the same name. It is empty when partitions
        /// have no name, such as those of an Atari ST, which gives them letters.
        /// </summary>
        public required string NameSetting { get; init; }

        /// <summary>
        /// Gets the names a partition cannot be given because a file on the same level has them.
        /// </summary>
        public IReadOnlyList<string> NamesInUse { get; init; } = Array.Empty<string>();

        /// <summary>
        /// Gets the ids of the settings that cannot be changed without losing the files in the partition.
        /// </summary>
        public required IReadOnlyList<string> SettingsThatLoseFiles { get; init; }

        /// <summary>
        /// Gets the sizes that go with a value of a setting, such as the one size of a 1541 partition; empty when
        /// <see cref="MinimumSize"/> and <see cref="Step"/> say it all. The size of a partition with such a value goes by its rule only.
        /// </summary>
        public IReadOnlyList<PartitionSizeRule> SizeRules { get; init; } = Array.Empty<PartitionSizeRule>();

        /// <summary>
        /// Gets a value indicating whether a partition keeps its number when others are deleted. A new one then gets the lowest free
        /// number. Otherwise the partitions are numbered from 1 in the order of the plan.
        /// </summary>
        public bool NumbersStay { get; init; }

        /// <summary>
        /// Gets a value indicating whether the partitions are numbered from 1 by their place on the disk, whatever their order in the
        /// plan. A new partition before another one then gives that one a higher number.
        /// </summary>
        public bool NumbersByPlace { get; init; }

        /// <summary>
        /// Gets a value indicating whether partitions are moved together, with their files, when places change. The plan is made with
        /// the places as they are now, and the start of a partition can be lower afterwards. A new partition can therefore use only a
        /// free piece as it is now; after writing, the free room is in one piece.
        /// </summary>
        public bool ClosesGaps { get; init; }

        /// <summary>
        /// Gets what is asked when a partition is formatted.
        /// </summary>
        public required IReadOnlyList<OptionDescription> FormatOptions { get; init; }
    }

    /// <summary>
    /// A partition, a free piece of the disk, or a piece that is taken by something else.
    /// </summary>
    public sealed class PartitionPiece
    {
        /// <summary>
        /// Gets the place in the table, from 1; 0 for a piece that is no partition.
        /// </summary>
        public int Number { get; init; }

        /// <summary>
        /// Gets a value indicating whether a piece that is no partition is in use, such as by the files and the directory of a
        /// 1581 disk, which lie beside its partitions. No partition can be made there.
        /// </summary>
        public bool IsTaken { get; init; }

        /// <summary>
        /// Gets the first byte.
        /// </summary>
        public required long Start { get; init; }

        /// <summary>
        /// Gets the size in bytes.
        /// </summary>
        public required long Size { get; init; }

        /// <summary>
        /// Gets the values of <see cref="PartitionTableDescription.Settings"/>; empty for free room.
        /// </summary>
        public IReadOnlyDictionary<string, string> Settings { get; init; } = new Dictionary<string, string>();

        /// <summary>
        /// Gets a value indicating whether it holds a file system that can be opened here, with or without files in it.
        /// </summary>
        public bool HasFileSystem { get; init; }

        /// <summary>
        /// Gets a value indicating whether <see cref="IPartitionEditor.FormatPartition"/> can format it.
        /// </summary>
        public bool CanFormat { get; init; }
    }

    /// <summary>
    /// How the partition table should become: every partition that is to be there. One that is left out is deleted.
    /// </summary>
    public sealed class PartitionPlan
    {
        /// <summary>
        /// Gets the <see cref="PartitionTableDescription.Version"/> of the table the plan was made from.
        /// </summary>
        public required string Version { get; init; }

        /// <summary>
        /// Gets the partitions, in the order they get in the table.
        /// </summary>
        public required IReadOnlyList<PlannedPartition> Partitions { get; init; }
    }

    /// <summary>
    /// One partition of a <see cref="PartitionPlan"/>.
    /// </summary>
    public sealed class PlannedPartition
    {
        /// <summary>
        /// Gets the <see cref="PartitionPiece.Number"/> of the partition that is kept or changed; 0 for a new one.
        /// </summary>
        public int Number { get; init; }

        /// <summary>
        /// Gets the first byte.
        /// </summary>
        public required long Start { get; init; }

        /// <summary>
        /// Gets the size in bytes.
        /// </summary>
        public required long Size { get; init; }

        /// <summary>
        /// Gets the settings that are given. A missing one stays as it is, or takes its default in a new partition.
        /// </summary>
        public IReadOnlyDictionary<string, string> Settings { get; init; } = new Dictionary<string, string>();
    }

    /// <summary>
    /// What <see cref="IPartitionEditor.CheckPartitions"/> found.
    /// </summary>
    public sealed class PartitionCheck
    {
        /// <summary>
        /// Gets the problems. The plan can be written when there are none.
        /// </summary>
        public required IReadOnlyList<PartitionProblem> Problems { get; init; }

        /// <summary>
        /// Gets the numbers, in the table as it is now, of the partitions that lose what is in them: deleted, or given another
        /// place, size or file system.
        /// </summary>
        public required IReadOnlyList<int> LosesFiles { get; init; }

        /// <summary>
        /// Gets the partitions that have to be formatted after the plan is written, as places in
        /// <see cref="PartitionPlan.Partitions"/> from 0.
        /// </summary>
        public required IReadOnlyList<int> MustBeFormatted { get; init; }

        /// <summary>
        /// Gets the number each partition of the plan has after writing, by its place in the plan. It is only right when there are no
        /// problems.
        /// </summary>
        public required IReadOnlyList<int> Numbers { get; init; }

        /// <summary>
        /// Gets the numbers of the partitions that are moved with their files to close a gap. See
        /// <see cref="PartitionTableDescription.ClosesGaps"/> and <see cref="IPartitionEditor.WritePartitions"/>.
        /// </summary>
        public required IReadOnlyList<int> MovesFiles { get; init; }
    }

    /// <summary>
    /// The sizes a partition can have when a setting has some value.
    /// </summary>
    public sealed class PartitionSizeRule
    {
        /// <summary>
        /// Gets the id of the setting.
        /// </summary>
        public required string Setting { get; init; }

        /// <summary>
        /// Gets the value of the setting.
        /// </summary>
        public required string Value { get; init; }

        /// <summary>
        /// Gets the smallest size in bytes.
        /// </summary>
        public required long Minimum { get; init; }

        /// <summary>
        /// Gets the largest size in bytes; the same as <see cref="Minimum"/> when there is only one size.
        /// </summary>
        public required long Maximum { get; init; }

        /// <summary>
        /// Gets the number of bytes that the size must be a multiple of.
        /// </summary>
        public required long Step { get; init; }
    }

    /// <summary>
    /// One thing that is wrong with a plan.
    /// </summary>
    public sealed class PartitionProblem
    {
        /// <summary>
        /// The <see cref="Setting"/> of a problem with the place of a partition.
        /// </summary>
        public const string StartSetting = "start";

        /// <summary>
        /// The <see cref="Setting"/> of a problem with the size of a partition.
        /// </summary>
        public const string SizeSetting = "size";

        /// <summary>
        /// Gets the partition, as a place in <see cref="PartitionPlan.Partitions"/> from 0; -1 when it is about the whole plan.
        /// </summary>
        public required int Index { get; init; }

        /// <summary>
        /// Gets the id of the setting, <see cref="StartSetting"/> or <see cref="SizeSetting"/>; empty when it is not about one.
        /// </summary>
        public string Setting { get; init; } = string.Empty;

        /// <summary>
        /// Gets the text for the user.
        /// </summary>
        public required string Message { get; init; }
    }
}
