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
    /// Checks a <see cref="PartitionPlan"/> against what a <see cref="PartitionTableDescription"/> says. The same for every kind of
    /// table, so a driver only describes its table.
    /// </summary>
    public static class PartitionPlanChecker
    {
        /// <summary>
        /// Checks a plan.
        /// </summary>
        /// <remarks>
        /// What a partition already has on the disk is not checked: a disk made elsewhere can have values that are not
        /// offered here, and they must not stand in the way of another change.
        /// </remarks>
        /// <param name="table">
        /// The table as it is now.
        /// </param>
        /// <param name="plan">
        /// The plan.
        /// </param>
        /// <returns>
        /// The problems, and what the plan costs.
        /// </returns>
        public static PartitionCheck Check(PartitionTableDescription table, PartitionPlan plan)
        {
            ArgumentNullException.ThrowIfNull(table);
            ArgumentNullException.ThrowIfNull(plan);
            List<PartitionProblem> problems = new List<PartitionProblem>();
            List<int> losesFiles = new List<int>();
            List<int> mustBeFormatted = new List<int>();
            HashSet<int> kept = new HashSet<int>();
            if (table.WhyNotChangeable.Length != 0)
            {
                Add(problems, -1, string.Empty, table.WhyNotChangeable);
            }

            if (plan.Version != table.Version)
            {
                Add(problems, -1, string.Empty, "The partition table on the disk has changed since it was read");
            }

            if (plan.Partitions.Count > table.MaximumPartitions)
            {
                Add(problems, -1, string.Empty, "There is room for " + table.MaximumPartitions + " partitions, not " + plan.Partitions.Count);
            }

            for (int i = 0; i < plan.Partitions.Count; i++)
            {
                PlannedPartition wanted = plan.Partitions[i];
                PartitionPiece? now = Find(table, wanted.Number);
                if (wanted.Number != 0 && (now == null || !kept.Add(wanted.Number)))
                {
                    Add(problems, i, string.Empty, now == null ? "There is no partition " + wanted.Number + " on the disk" : "Partition " + wanted.Number + " is in the plan twice");
                    continue;
                }

                bool moved = now == null || now.Start != wanted.Start || now.Size != wanted.Size;
                if (moved)
                {
                    CheckPlace(table, wanted, i, problems);
                    CheckTakenRoom(table, wanted, i, problems);
                }

                if (CheckSettings(table, wanted, now, i, problems) || moved)
                {
                    mustBeFormatted.Add(i);
                    if (now != null)
                    {
                        losesFiles.Add(now.Number);
                    }
                }

                CheckAgainstEarlier(table, plan, i, moved, problems);
            }

            for (int i = 0; i < table.Pieces.Count; i++)
            {
                if (table.Pieces[i].Number != 0 && !kept.Contains(table.Pieces[i].Number))
                {
                    losesFiles.Add(table.Pieces[i].Number);
                }
            }

            losesFiles.Sort();
            return new PartitionCheck { Problems = problems, LosesFiles = losesFiles, MustBeFormatted = mustBeFormatted };
        }

        /// <summary>
        /// Checks a plan that is about to be written.
        /// </summary>
        /// <param name="table">
        /// The table as it is now.
        /// </param>
        /// <param name="plan">
        /// The plan.
        /// </param>
        /// <returns>
        /// What the plan costs. It has no problems.
        /// </returns>
        /// <exception cref="ArgumentException">
        /// Thrown when the plan is wrong.
        /// </exception>
        /// <exception cref="System.IO.IOException">
        /// Thrown when the disk stands in the way: its table cannot be changed, or is not the one the plan was made from.
        /// </exception>
        public static PartitionCheck Require(PartitionTableDescription table, PartitionPlan plan)
        {
            PartitionCheck check = Check(table, plan);
            if (check.Problems.Count > 0)
            {
                string message = check.Problems[0].Message;
                throw table.WhyNotChangeable.Length != 0 || plan.Version != table.Version ? new System.IO.IOException(message) : new ArgumentException(message, nameof(plan));
            }

            return check;
        }

        /// <summary>
        /// Gives the value a setting gets by a plan: the one that is given, else the one on the disk, else the default.
        /// </summary>
        /// <param name="setting">
        /// The setting.
        /// </param>
        /// <param name="wanted">
        /// The partition in the plan.
        /// </param>
        /// <param name="now">
        /// The partition on the disk, or <see langword="null"/> for a new one.
        /// </param>
        /// <returns>
        /// The value, not checked.
        /// </returns>
        public static string ValueOf(OptionDescription setting, PlannedPartition wanted, PartitionPiece? now)
        {
            ArgumentNullException.ThrowIfNull(setting);
            ArgumentNullException.ThrowIfNull(wanted);
            if (wanted.Settings.TryGetValue(setting.Id, out string? value) || (now != null && now.Settings.TryGetValue(setting.Id, out value)))
            {
                return value;
            }

            return setting.Default;
        }

        /// <summary>
        /// Finds a partition by its number.
        /// </summary>
        /// <param name="table">
        /// The table.
        /// </param>
        /// <param name="number">
        /// The number, from 1.
        /// </param>
        /// <returns>
        /// The partition, or <see langword="null"/> when there is none.
        /// </returns>
        public static PartitionPiece? Find(PartitionTableDescription table, int number)
        {
            ArgumentNullException.ThrowIfNull(table);
            for (int i = 0; i < table.Pieces.Count; i++)
            {
                if (number != 0 && table.Pieces[i].Number == number)
                {
                    return table.Pieces[i];
                }
            }

            return null;
        }

        /// <summary>
        /// Lists partitions and taken pieces with the free room between them, in the order they have on the disk.
        /// </summary>
        /// <param name="partitions">
        /// The partitions, in any order.
        /// </param>
        /// <param name="firstByte">
        /// The first byte that partitions may use.
        /// </param>
        /// <param name="endByte">
        /// The byte after the last one.
        /// </param>
        /// <param name="step">
        /// Free room is given in multiples of this, at a multiple of this.
        /// </param>
        /// <returns>
        /// The pieces.
        /// </returns>
        public static IReadOnlyList<PartitionPiece> WithFreeRoom(IReadOnlyList<PartitionPiece> partitions, long firstByte, long endByte, long step)
        {
            ArgumentNullException.ThrowIfNull(partitions);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(step);
            List<PartitionPiece> sorted = new List<PartitionPiece>(partitions);
            sorted.Sort((a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start) : a.Number.CompareTo(b.Number));
            List<PartitionPiece> pieces = new List<PartitionPiece>();
            long next = firstByte;
            for (int i = 0; i <= sorted.Count; i++)
            {
                long start = (next + step - 1) / step * step;
                long end = (i < sorted.Count ? Math.Min(sorted[i].Start, endByte) : endByte) / step * step;
                if (end > start)
                {
                    pieces.Add(new PartitionPiece { Start = start, Size = end - start });
                }

                if (i < sorted.Count)
                {
                    pieces.Add(sorted[i]);
                    next = Math.Max(next, sorted[i].Start + sorted[i].Size); // partitions of a faulty table can overlap
                }
            }

            return pieces;
        }

        private static void Add(List<PartitionProblem> problems, int index, string setting, string message)
        {
            problems.Add(new PartitionProblem { Index = index, Setting = setting, Message = message });
        }

        private static void CheckPlace(PartitionTableDescription table, PlannedPartition wanted, int index, List<PartitionProblem> problems)
        {
            if (wanted.Start < table.FirstByte || wanted.Start >= table.EndByte)
            {
                Add(problems, index, PartitionProblem.StartSetting, "The partition must start from byte " + table.FirstByte + " and before byte " + table.EndByte);
            }
            else if (wanted.Start % table.Step != 0)
            {
                Add(problems, index, PartitionProblem.StartSetting, "The start must be a multiple of " + table.Step + " bytes");
            }
            else if (wanted.Size > table.EndByte - wanted.Start)
            {
                Add(problems, index, PartitionProblem.SizeSetting, "The partition goes past the end of the disk");
            }

            if (wanted.Size < table.MinimumSize)
            {
                Add(problems, index, PartitionProblem.SizeSetting, "A partition has at least " + table.MinimumSize + " bytes");
            }
            else if (wanted.Size % table.Step != 0)
            {
                Add(problems, index, PartitionProblem.SizeSetting, "The size must be a multiple of " + table.Step + " bytes");
            }
        }

        // Gives true when a setting is changed that loses the files.
        private static bool CheckSettings(PartitionTableDescription table, PlannedPartition wanted, PartitionPiece? now, int index, List<PartitionProblem> problems)
        {
            bool loses = false;
            for (int i = 0; i < table.Settings.Count; i++)
            {
                OptionDescription setting = table.Settings[i];
                string value = ValueOf(setting, wanted, now);
                if (now != null && now.Settings.TryGetValue(setting.Id, out string? old) && old == value)
                {
                    continue;
                }

                string? problem = setting.Check(value);
                if (problem == null && setting.Id == table.NameSetting)
                {
                    problem = ProblemOfName(table, value);
                }

                if (problem != null)
                {
                    Add(problems, index, setting.Id, problem);
                }

                for (int j = 0; j < table.SettingsThatLoseFiles.Count; j++)
                {
                    loses |= table.SettingsThatLoseFiles[j] == setting.Id;
                }
            }

            List<string> given = new List<string>(wanted.Settings.Keys);
            for (int i = 0; i < given.Count; i++)
            {
                bool known = false;
                for (int j = 0; j < table.Settings.Count; j++)
                {
                    known |= table.Settings[j].Id == given[i];
                }

                if (!known)
                {
                    Add(problems, index, given[i], "This partition table has no setting " + given[i]);
                }
            }

            return loses;
        }

        private static string? ProblemOfName(PartitionTableDescription table, string name)
        {
            for (int i = 0; i < table.NamesInUse.Count; i++)
            {
                if (string.Equals(table.NamesInUse[i], name, StringComparison.OrdinalIgnoreCase))
                {
                    return "There is a file with the name " + name;
                }
            }

            // A path is trimmed before it is looked up, so such a partition could not be opened.
            return name != name.Trim() ? "The name starts or ends with a space" : null;
        }

        private static void CheckTakenRoom(PartitionTableDescription table, PlannedPartition wanted, int index, List<PartitionProblem> problems)
        {
            for (int i = 0; i < table.Pieces.Count; i++)
            {
                PartitionPiece piece = table.Pieces[i];
                if (piece.IsTaken && wanted.Start < piece.Start + piece.Size && piece.Start < wanted.Start + wanted.Size)
                {
                    Add(problems, index, PartitionProblem.StartSetting, "The room is in use by files that are in no partition, or by the directory of the disk");
                    return;
                }
            }
        }

        // Two partitions may not share room or a name, unless the disk already has them so and neither is changed in that.
        private static void CheckAgainstEarlier(PartitionTableDescription table, PartitionPlan plan, int index, bool moved, List<PartitionProblem> problems)
        {
            PlannedPartition wanted = plan.Partitions[index];
            PartitionPiece? now = Find(table, wanted.Number);
            string name = NameOf(table, wanted, now);
            for (int i = 0; i < index; i++)
            {
                PlannedPartition other = plan.Partitions[i];
                PartitionPiece? otherNow = Find(table, other.Number);
                bool otherMoved = otherNow == null || otherNow.Start != other.Start || otherNow.Size != other.Size;
                string otherName = NameOf(table, other, otherNow);
                if ((moved || otherMoved) && wanted.Start < other.Start + other.Size && other.Start < wanted.Start + wanted.Size)
                {
                    Add(problems, index, PartitionProblem.StartSetting, "The partition overlaps " + otherName);
                }

                if (string.Equals(name, otherName, StringComparison.OrdinalIgnoreCase)
                    && (now == null || otherNow == null || name != NameOnDisk(table, now) || otherName != NameOnDisk(table, otherNow)))
                {
                    Add(problems, index, table.NameSetting, "There is another partition with the name " + name);
                }
            }
        }

        private static string NameOnDisk(PartitionTableDescription table, PartitionPiece piece) => piece.Settings.TryGetValue(table.NameSetting, out string? name) ? name : string.Empty;

        private static string NameOf(PartitionTableDescription table, PlannedPartition wanted, PartitionPiece? now)
        {
            for (int i = 0; i < table.Settings.Count; i++)
            {
                if (table.Settings[i].Id == table.NameSetting)
                {
                    return ValueOf(table.Settings[i], wanted, now);
                }
            }

            return string.Empty;
        }
    }
}
