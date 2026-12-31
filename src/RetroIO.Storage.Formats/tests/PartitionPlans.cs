//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using RetroIO.Storage.Core;

namespace RetroIO.Storage.Formats.Tests
{
    /// <summary>
    /// What the tests of every kind of partition table share.
    /// </summary>
    internal static class PartitionPlans
    {
        internal static PartitionPlan Plan(PartitionTableDescription table, params PlannedPartition[] partitions) => new PartitionPlan { Version = table.Version, Partitions = partitions };

        // A new partition; the settings are an id and a value in turn.
        internal static PlannedPartition New(long start, long size, params string[] settings) => new PlannedPartition { Start = start, Size = size, Settings = ToSettings(settings) };

        // The partition as it is, with some settings changed.
        internal static PlannedPartition Same(PartitionTableDescription table, int number, params string[] changes)
        {
            PartitionPiece piece = PartitionPlanChecker.Find(table, number)!;
            return new PlannedPartition { Number = number, Start = piece.Start, Size = piece.Size, Settings = ToSettings(changes) };
        }

        internal static void Refuse(IPartitionEditor driver, PartitionTableDescription table, PlannedPartition[] kept, PlannedPartition wrong, string setting)
        {
            PlannedPartition[] all = new PlannedPartition[kept.Length + 1];
            kept.CopyTo(all, 0);
            all[kept.Length] = wrong;
            PartitionPlan plan = Plan(table, all);
            IReadOnlyList<PartitionProblem> problems = driver.CheckPartitions(plan).Problems;
            Assert.That(problems, Is.Not.Empty, setting);
            Assert.That(problems[0].Index, Is.EqualTo(kept.Length), problems[0].Message);
            Assert.That(problems[0].Setting, Is.EqualTo(setting), problems[0].Message);
            Assert.Throws<ArgumentException>(() => driver.WritePartitions(plan));
        }

        private static Dictionary<string, string> ToSettings(string[] idsAndValues)
        {
            Dictionary<string, string> settings = new Dictionary<string, string>();
            for (int i = 0; i < idsAndValues.Length; i += 2)
            {
                settings.Add(idsAndValues[i], idsAndValues[i + 1]);
            }

            return settings;
        }

        /// <summary>
        /// A disk that takes a number of writes and then no more.
        /// </summary>
        internal sealed class StoppingStream : MemoryStream
        {
            private int _left;

            public StoppingStream(byte[] disk, int writes)
                : base(disk)
            {
                _left = writes;
            }

            public override void Write(byte[] buffer, int offset, int count)
            {
                if (_left-- <= 0)
                {
                    throw new EndOfStreamException("no power");
                }

                base.Write(buffer, offset, count);
            }
        }
    }
}
