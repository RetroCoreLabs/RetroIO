//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using NUnit.Framework;
using RetroIO.Storage.Core;
using static RetroIO.Storage.Formats.Tests.PartitionPlans;

namespace RetroIO.Storage.Formats.Tests
{
    /// <summary>
    /// The checks of a table that numbers by place, closes gaps and has a size for each type.
    /// </summary>
    [TestFixture]
    public sealed class PartitionPlanCheckerTests
    {
        [Test]
        public void Numbers_AreKept_AndANewPartitionGetsTheLowestFreeOne()
        {
            PartitionTableDescription table = Table(true);
            PartitionPlan plan = Plan(table, New(900, 10, "type", "ANY"), Same(table, 5), New(910, 10, "type", "ANY", "name", "Y"), Same(table, 1));
            Assert.That(PartitionPlanChecker.Check(table, plan).Problems, Is.Empty);
            Assert.That(PartitionPlanChecker.Check(table, plan).Numbers, Is.EqualTo(new[] { 2, 5, 3, 1 }));
            Assert.That(PartitionPlanChecker.Check(Table(false), plan).Numbers, Is.EqualTo(new[] { 1, 2, 3, 4 }));
        }

        [Test]
        public void ClosingGaps_SaysWhichFilesMove()
        {
            PartitionTableDescription table = Table(true);
            PartitionPlan rename = Plan(table, Same(table, 1), Same(table, 3, "name", "NEW"), Same(table, 5));
            Assert.That(PartitionPlanChecker.Check(table, rename).MovesFiles, Is.Empty, "a new name moves nothing, although there is a gap");
            PartitionPlan delete = Plan(table, Same(table, 5), New(900, 10, "type", "ANY"), Same(table, 3));
            Assert.That(PartitionPlanChecker.Check(table, delete).MovesFiles, Is.EquivalentTo(new[] { 3, 5 }));
            Assert.That(PartitionPlanChecker.PlacesAfter(table, delete), Is.EqualTo(new long[] { 200, 400, 100 }));
            Assert.That(PartitionPlanChecker.Check(Table(false), delete).MovesFiles, Is.Empty);
        }

        [Test]
        public void Size_GoesByTheType()
        {
            PartitionTableDescription table = Table(true);
            Assert.That(Problem(table, New(900, 30, "type", "ONE")), Is.Empty);
            Assert.That(Problem(table, New(900, 40, "type", "ONE")), Does.Contain("has 30 bytes"));
            Assert.That(Problem(table, New(900, 60, "type", "ANY")), Does.Contain("at most 50"));
            Assert.That(Problem(table, New(900, 15, "type", "ANY")), Does.Contain("multiple of 10"));
            Assert.That(Problem(table, Same(table, 1, "type", "ONE")), Does.Contain("has 30 bytes"), "another type for the same place");
        }

        private static string Problem(PartitionTableDescription table, PlannedPartition partition)
        {
            IReadOnlyList<PartitionProblem> problems = PartitionPlanChecker.Check(table, Plan(table, partition)).Problems;
            return problems.Count == 0 ? string.Empty : problems[0].Message;
        }

        // From byte 100 to 1000: number 1 at 100, 3 at 300, free room, and 5 at 500. Their type is one that is not offered.
        private static PartitionTableDescription Table(bool closesGaps)
        {
            List<PartitionPiece> pieces = new List<PartitionPiece>();
            int[] numbers = { 1, 3, 5 };
            int[] starts = { 100, 300, 500 };
            for (int i = 0; i < numbers.Length; i++)
            {
                pieces.Add(new PartitionPiece { Number = numbers[i], Start = starts[i], Size = i == 1 ? 100 : 200, Settings = new Dictionary<string, string> { { "name", "P" + numbers[i] }, { "type", "OLD" } } });
            }

            return new PartitionTableDescription
            {
                Name = "Test",
                Version = "1",
                Pieces = PartitionPlanChecker.WithFreeRoom(pieces, 100, 1000, 5),
                MaximumPartitions = 10,
                Step = 5,
                MinimumSize = 5,
                FirstByte = 100,
                EndByte = 1000,
                Settings = new[]
                {
                    new OptionDescription { Id = "name", Label = "Name", Kind = OptionKind.Text, Default = "X" },
                    new OptionDescription { Id = "type", Label = "Type", Kind = OptionKind.Choice, Default = "ANY", Choices = new[] { "ANY", "ONE" } },
                },
                NameSetting = "name",
                SettingsThatLoseFiles = new[] { "type" },
                FormatOptions = Array.Empty<OptionDescription>(),
                SizeRules = new[]
                {
                    new PartitionSizeRule { Setting = "type", Value = "ANY", Minimum = 10, Maximum = 50, Step = 10 },
                    new PartitionSizeRule { Setting = "type", Value = "ONE", Minimum = 30, Maximum = 30, Step = 5 },
                },
                NumbersStay = closesGaps,
                ClosesGaps = closesGaps,
            };
        }
    }
}
