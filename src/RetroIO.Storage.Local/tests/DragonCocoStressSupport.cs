//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using RetroIO.Storage.Core;

namespace RetroIO.Storage.Local.Tests
{
    /// <summary>
    /// Runs the Toolshed programs <c>decb</c> and <c>os9</c> in WSL Ubuntu for the stress tests.
    /// </summary>
    /// <remarks>
    /// Toolshed is a separate program written by other people, so what it says about an image is an independent check of what our code wrote.
    /// </remarks>
    internal static class StressToolshed
    {
        /// <summary>
        /// Runs one Toolshed program and gives everything it printed.
        /// </summary>
        /// <param name="program">
        /// <c>decb</c> or <c>os9</c>.
        /// </param>
        /// <param name="arguments">
        /// The arguments, one per element.
        /// </param>
        /// <returns>
        /// Standard output followed by standard error, or null when WSL or the program is not on this machine.
        /// </returns>
        public static string? Run(string program, params string[] arguments)
        {
            return RunWithTimeout(program, 120000, arguments);
        }

        /// <summary>
        /// Runs one program in WSL Ubuntu and gives everything it printed, waiting at most the given time.
        /// </summary>
        /// <param name="program">
        /// The program, for example <c>os9</c>, <c>decb</c> or <c>bash</c>.
        /// </param>
        /// <param name="timeoutMilliseconds">
        /// How long to wait for the program to finish. When it takes longer, it is killed and <see cref="TimeoutException"/> is thrown.
        /// </param>
        /// <param name="arguments">
        /// The arguments, one per element.
        /// </param>
        /// <returns>
        /// Standard output followed by standard error, or null when WSL or the program is not on this machine.
        /// </returns>
        /// <exception cref="TimeoutException">
        /// Thrown when the program did not finish in time.
        /// </exception>
        public static string? RunWithTimeout(string program, int timeoutMilliseconds, params string[] arguments)
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                return null;
            }

            ProcessStartInfo info = new ProcessStartInfo("wsl.exe")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            info.ArgumentList.Add("-d");
            info.ArgumentList.Add("Ubuntu");
            info.ArgumentList.Add("--exec");
            info.ArgumentList.Add(program);
            for (int i = 0; i < arguments.Length; i++)
            {
                info.ArgumentList.Add(arguments[i]);
            }

            Process? process;
            try
            {
                process = Process.Start(info);
            }
            catch (System.ComponentModel.Win32Exception)
            {
                return null;
            }

            if (process == null)
            {
                return null;
            }

            using (process)
            {
                // Both streams are read in the background. Reading standard output to the end here first would wait until the program exits,
                // so a program that hangs (Toolshed "os9 dir" on a disk whose sector 0 is all 0xFF does) would never reach the timeout below.
                System.Threading.Tasks.Task<string> error = process.StandardError.ReadToEndAsync();
                System.Threading.Tasks.Task<string> output = process.StandardOutput.ReadToEndAsync();
                if (!process.WaitForExit(timeoutMilliseconds))
                {
                    // Our own child process: killed by its handle, not by name.
                    process.Kill(true);
                    throw new TimeoutException(program + " did not finish in " + (timeoutMilliseconds / 1000) + " seconds");
                }

                string all = output.Result + error.Result;

                // wsl.exe prints its OWN messages (such as a missing distribution) in UTF-16, while the program inside prints UTF-8. Read as UTF-8,
                // UTF-16 text has a NUL after every character, so "There is no distribution" never matched and the CI runner (wsl.exe present, no
                // Ubuntu) failed five tests instead of skipping the Toolshed check. The NULs are dropped for the test only; the text returned is unchanged.
                string plain = all.Replace("\0", string.Empty);
                if (plain.Contains("execvpe(" + program + ") failed") || plain.Contains("Command '" + program + "' not found")
                    || plain.Contains("There is no distribution with the supplied name"))
                {
                    return null;
                }

                return all;
            }
        }

        /// <summary>
        /// Turns a Windows path into the path WSL sees, for example <c>/mnt/c/...</c>.
        /// </summary>
        /// <param name="windowsPath">
        /// A full or relative Windows path.
        /// </param>
        /// <returns>
        /// The WSL path.
        /// </returns>
        public static string WslPath(string windowsPath)
        {
            string full = Path.GetFullPath(windowsPath);
            return "/mnt/" + char.ToLowerInvariant(full[0]) + full.Substring(2).Replace('\\', '/');
        }

        /// <summary>
        /// Finds the number that comes right before a piece of text, for example 470 in "470 Free sectors".
        /// </summary>
        /// <remarks>
        /// Places where the text has no number in front (for example "root directory" when looking for "2 directories") are passed over.
        /// </remarks>
        /// <param name="text">
        /// The text Toolshed printed.
        /// </param>
        /// <param name="after">
        /// The text that follows the number.
        /// </param>
        /// <returns>
        /// The first number found, or -1 when there is none.
        /// </returns>
        public static long NumberBefore(string text, string after)
        {
            int at = text.IndexOf(after, StringComparison.Ordinal);
            while (at > 0)
            {
                int end = at;
                while (end > 0 && text[end - 1] == ' ')
                {
                    end--;
                }

                int start = end;
                while (start > 0 && char.IsDigit(text[start - 1]))
                {
                    start--;
                }

                if (start != end)
                {
                    return long.Parse(text.Substring(start, end - start));
                }

                at = text.IndexOf(after, at + 1, StringComparison.Ordinal);
            }

            return -1;
        }

        /// <summary>
        /// Finds the number that comes right after a piece of text, for example 62 in "Free granules: 62 (...)".
        /// </summary>
        /// <param name="text">
        /// The text Toolshed printed.
        /// </param>
        /// <param name="before">
        /// The text in front of the number.
        /// </param>
        /// <returns>
        /// The number, or -1 when the text is not there.
        /// </returns>
        public static long NumberAfter(string text, string before)
        {
            int at = text.IndexOf(before, StringComparison.Ordinal);
            if (at < 0)
            {
                return -1;
            }

            int start = at + before.Length;
            while (start < text.Length && text[start] == ' ')
            {
                start++;
            }

            int end = start;
            while (end < text.Length && char.IsDigit(text[end]))
            {
                end++;
            }

            return start == end ? -1 : long.Parse(text.Substring(start, end - start));
        }
    }

    /// <summary>
    /// Records how long each file system call of a stress run took, by kind of call, by how full the disk was and by round, and checks that
    /// nothing gets slower as the run goes on.
    /// </summary>
    /// <remarks>
    /// All storage is taken up front, so recording a sample allocates nothing and does not show up in the memory measurement of the same run.
    /// </remarks>
    internal sealed class StressTimings
    {
        /// <summary>
        /// Number of fill levels: below 25, 50, 75 and 100 percent of the space that files can use.
        /// </summary>
        public const int FillBuckets = 4;

        /// <summary>
        /// Fill levels the fixed probe runs at, in percent of the space files can use: empty, half full and 70 percent full (the probe itself
        /// needs room on top of that).
        /// </summary>
        public static readonly int[] ProbePercent = { 0, 50, 70 };

        private readonly string[] _kindNames;
        private readonly long[] _ticks;
        private readonly byte[] _kind;
        private readonly byte[] _bucket;
        private readonly short[] _round;
        private readonly long[] _probe;
        private readonly long[] _probeIo;
        private readonly int _rounds;
        private int _count;

        /// <summary>
        /// Creates a recorder with room for a fixed number of samples.
        /// </summary>
        /// <param name="kindNames">
        /// The names of the kinds of call, indexed by the kind number passed to <see cref="Add"/>.
        /// </param>
        /// <param name="capacity">
        /// The most samples that will be recorded. More are dropped.
        /// </param>
        /// <param name="rounds">
        /// The number of rounds, for the probe times.
        /// </param>
        public StressTimings(string[] kindNames, int capacity, int rounds)
        {
            _kindNames = kindNames;
            _ticks = new long[capacity];
            _kind = new byte[capacity];
            _bucket = new byte[capacity];
            _round = new short[capacity];
            _rounds = rounds;
            _probe = new long[rounds * ProbePercent.Length];
            _probeIo = new long[rounds * ProbePercent.Length];
            for (int i = 0; i < _probe.Length; i++)
            {
                _probe[i] = long.MaxValue;
                _probeIo[i] = long.MaxValue;
            }
        }

        /// <summary>
        /// Records one pass of the fixed probe. Only the fastest pass of a round and fill level is kept, because a pass can only be made
        /// slower by things outside the code (another process, the garbage collector, the disk cache), never faster.
        /// </summary>
        /// <param name="round">
        /// The round, from 0.
        /// </param>
        /// <param name="level">
        /// Index into <see cref="ProbePercent"/>.
        /// </param>
        /// <param name="ticks">
        /// Stopwatch ticks spent inside the file system during the pass.
        /// </param>
        /// <param name="blocks">
        /// Blocks the file system read and wrote during the pass.
        /// </param>
        public void AddProbe(int round, int level, long ticks, long blocks)
        {
            int at = (round * ProbePercent.Length) + level;
            if (ticks < _probe[at])
            {
                _probe[at] = ticks;
            }

            if (blocks < _probeIo[at])
            {
                _probeIo[at] = blocks;
            }
        }

        private double ProbeMicroseconds(int round, int level)
        {
            long ticks = _probe[(round * ProbePercent.Length) + level];
            return ticks == long.MaxValue ? -1 : ticks * 1000000.0 / Stopwatch.Frequency;
        }

        /// <summary>
        /// Compares the probe of every round after the first two with the probe of round 1 (round 0 is the warm-up), at each fill level.
        /// </summary>
        /// <remarks>
        /// Only the block count decides. The probe times are printed in the run report but do not fail the test: the fastest of three passes
        /// varied up to 2.1 times between rounds on an idle machine (2026-10-21), and the same kind of wall-clock check in DragonStressTests
        /// failed once in 16 full runs from machine noise alone (sub-millisecond probes, ratio 3.10). A CI runner is slower and busier still.
        /// </remarks>
        /// <param name="blockFactor">
        /// How many times more blocks a later probe may read and write.
        /// </param>
        /// <returns>
        /// The probes that did too much, one per line, or an empty string.
        /// </returns>
        public string ProbeGrowth(double blockFactor)
        {
            StringBuilder problems = new StringBuilder();
            if (_rounds < 3)
            {
                return string.Empty;
            }

            for (int level = 0; level < ProbePercent.Length; level++)
            {
                long baseBlocks = _probeIo[ProbePercent.Length + level];
                for (int round = 2; round < _rounds; round++)
                {
                    long blocks = _probeIo[(round * ProbePercent.Length) + level];
                    if (blocks > baseBlocks * blockFactor)
                    {
                        problems.Append("probe at ").Append(ProbePercent[level]).Append(" % full: ").Append(baseBlocks)
                            .Append(" blocks read and written in round 1, ").Append(blocks).Append(" in round ").Append(round).AppendLine();
                    }
                }
            }

            return problems.ToString();
        }

        /// <summary>
        /// Gets the number of samples recorded.
        /// </summary>
        public int Count => _count;

        /// <summary>
        /// Gives the fill bucket for a disk with this much used out of this much usable.
        /// </summary>
        /// <param name="used">
        /// Space used by files and directories.
        /// </param>
        /// <param name="usable">
        /// Space a file system can give to files and directories on the empty disk.
        /// </param>
        /// <returns>
        /// 0 to <see cref="FillBuckets"/> minus 1.
        /// </returns>
        public static int BucketOf(long used, long usable)
        {
            if (usable <= 0)
            {
                return 0;
            }

            int bucket = (int)(used * FillBuckets / usable);
            return bucket < 0 ? 0 : (bucket >= FillBuckets ? FillBuckets - 1 : bucket);
        }

        /// <summary>
        /// Records one call.
        /// </summary>
        /// <param name="kind">
        /// The kind of call.
        /// </param>
        /// <param name="bucket">
        /// The fill bucket before the call.
        /// </param>
        /// <param name="round">
        /// The round the call belongs to, from 0.
        /// </param>
        /// <param name="ticks">
        /// Stopwatch ticks the call took.
        /// </param>
        public void Add(int kind, int bucket, int round, long ticks)
        {
            if (_count >= _ticks.Length)
            {
                return;
            }

            _ticks[_count] = ticks;
            _kind[_count] = (byte)kind;
            _bucket[_count] = (byte)bucket;
            _round[_count] = (short)round;
            _count++;
        }

        // Median in microseconds of the samples of one kind and bucket in the rounds first to last (inclusive). -1 when fewer than minSamples.
        private double Median(int kind, int bucket, int first, int last, int minSamples, out int samples)
        {
            samples = 0;
            for (int i = 0; i < _count; i++)
            {
                if (_kind[i] == kind && (bucket < 0 || _bucket[i] == bucket) && _round[i] >= first && _round[i] <= last)
                {
                    samples++;
                }
            }

            if (samples < minSamples || samples == 0)
            {
                return -1;
            }

            long[] picked = new long[samples];
            int n = 0;
            for (int i = 0; i < _count; i++)
            {
                if (_kind[i] == kind && (bucket < 0 || _bucket[i] == bucket) && _round[i] >= first && _round[i] <= last)
                {
                    picked[n++] = _ticks[i];
                }
            }

            Array.Sort(picked);
            long middle = (samples % 2) == 1 ? picked[samples / 2] : (picked[(samples / 2) - 1] + picked[samples / 2]) / 2;
            return middle * 1000000.0 / Stopwatch.Frequency;
        }

        /// <summary>
        /// Gives the number of calls per second over the given rounds, counting only the time spent inside the file system.
        /// </summary>
        /// <param name="first">
        /// First round, inclusive.
        /// </param>
        /// <param name="last">
        /// Last round, inclusive.
        /// </param>
        /// <returns>
        /// Calls per second, or 0 when there were none.
        /// </returns>
        public double CallsPerSecond(int first, int last)
        {
            long ticks = 0;
            int calls = 0;
            for (int i = 0; i < _count; i++)
            {
                if (_round[i] >= first && _round[i] <= last)
                {
                    ticks += _ticks[i];
                    calls++;
                }
            }

            return ticks == 0 ? 0 : calls * (double)Stopwatch.Frequency / ticks;
        }

        /// <summary>
        /// Writes a table of median times per kind of call and fill bucket, for the early and the late rounds.
        /// </summary>
        /// <param name="report">
        /// Where the table goes.
        /// </param>
        /// <param name="rounds">
        /// The number of rounds in the run.
        /// </param>
        public void Describe(StringBuilder report, int rounds)
        {
            SplitRounds(rounds, out int earlyFirst, out int earlyLast, out int lateFirst, out int lateLast);
            report.Append("  calls per second inside the file system: all rounds ").Append(CallsPerSecond(0, rounds - 1).ToString("F0"))
                .Append(", early rounds ").Append(CallsPerSecond(earlyFirst, earlyLast).ToString("F0"))
                .Append(", late rounds ").Append(CallsPerSecond(lateFirst, lateLast).ToString("F0")).AppendLine();
            report.AppendLine("  median microseconds per call, early rounds / late rounds (n = samples), by fill level 0-25-50-75-100 %:");
            for (int k = 0; k < _kindNames.Length; k++)
            {
                StringBuilder line = new StringBuilder();
                line.Append("    ").Append(_kindNames[k].PadRight(10));
                bool any = false;
                for (int b = 0; b < FillBuckets; b++)
                {
                    double early = Median(k, b, earlyFirst, earlyLast, 1, out int earlyN);
                    double late = Median(k, b, lateFirst, lateLast, 1, out int lateN);
                    line.Append(" | ");
                    if (earlyN == 0 && lateN == 0)
                    {
                        line.Append("-".PadRight(26));
                        continue;
                    }

                    any = true;
                    string cell = (earlyN > 0 ? early.ToString("F1") : "-") + "/" + (lateN > 0 ? late.ToString("F1") : "-")
                        + " (n=" + earlyN + "/" + lateN + ")";
                    line.Append(cell.PadRight(26));
                }

                if (any)
                {
                    report.Append(line.ToString()).AppendLine();
                }
            }
        }

        // Round 0 is the warm-up (the JIT compiles the code and the caches fill), so it is left out. The rest is split in two halves.
        private static void SplitRounds(int rounds, out int earlyFirst, out int earlyLast, out int lateFirst, out int lateLast)
        {
            earlyFirst = rounds > 2 ? 1 : 0;
            int middle = earlyFirst + ((rounds - earlyFirst) / 2);
            earlyLast = middle - 1;
            lateFirst = middle;
            lateLast = rounds - 1;
        }

        /// <summary>
        /// Writes the probe times: the fastest pass of each round at each fill level.
        /// </summary>
        /// <param name="report">
        /// Where the table goes.
        /// </param>
        public void DescribeProbes(StringBuilder report)
        {
            report.AppendLine("  fixed probe (same calls, same sizes), fastest of the passes, microseconds per round:");
            for (int level = 0; level < ProbePercent.Length; level++)
            {
                report.Append("    ").Append(ProbePercent[level].ToString().PadLeft(2)).Append(" % full:");
                for (int round = 0; round < _rounds; round++)
                {
                    report.Append(' ').Append(ProbeMicroseconds(round, level).ToString("F0"));
                }

                report.AppendLine();
            }

            report.AppendLine("  fixed probe, blocks read and written by the file system per pass, per round:");
            for (int level = 0; level < ProbePercent.Length; level++)
            {
                report.Append("    ").Append(ProbePercent[level].ToString().PadLeft(2)).Append(" % full:");
                for (int round = 0; round < _rounds; round++)
                {
                    report.Append(' ').Append(_probeIo[(round * ProbePercent.Length) + level]);
                }

                report.AppendLine();
            }
        }
    }

    /// <summary>
    /// The checks over a whole stress run: memory that is not given back, and calls that get slower as the run goes on.
    /// </summary>
    internal static class StressChecks
    {
        /// <summary>
        /// A rise of the retained memory from one round to the next that is larger than this counts as growth. Measured 2026-10-21 (Debug
        /// build, .NET 10, Windows 11): with the model empty, rounds differ by 0 to 8 kB on all six disks. A round makes 300 or more calls, so a
        /// leak of one small object per call (a 256-byte sector buffer is 280 bytes on the heap) is 84 kB a round and well above this.
        /// </summary>
        public const long RoundGrowthBytes = 16 * 1024;

        /// <summary>
        /// Most rounds that may show growth. Measured: one DECB run held 303 kB more from one round on and then stayed flat for the next ten
        /// rounds (to within 56 bytes); that is a one-time step outside the file system (the runtime keeping something once), not a leak,
        /// which grows in every round. So one step is allowed and a second one fails.
        /// </summary>
        public const int AllowedGrowthRounds = 1;

        /// <summary>
        /// Most the retained memory may rise over the whole run, even in one step. Four DECB disk images (161 kB each) is more than any
        /// one-time step seen, and a leaked copy of the image every round passes it within the five rounds of the default run.
        /// </summary>
        public const long TotalGrowthBytes = 640 * 1024;

        /// <summary>
        /// How many times more blocks a later probe may read and write than the probe of round 1. The count does not depend on the clock, so
        /// it is the same on every machine. It may still rise a little because directories keep the slots they ever had (DECB keeps deleted
        /// entries up to the end marker, OS-9 never shrinks a directory), and a lookup reads the directory up to that point. Measured
        /// 2026-10-21: rounds 1 to 4 differ by at most 3.5 percent (DECB 339 to 351 blocks; every OS-9 disk the same count in every round).
        /// Work that grows with the number of calls made passes 25 percent within a few rounds.
        /// </summary>
        public const double BlockFactor = 1.25;

        /// <summary>
        /// Fails when the retained memory rose by more than <see cref="RoundGrowthBytes"/> in more than <see cref="AllowedGrowthRounds"/> rounds,
        /// or by more than <see cref="TotalGrowthBytes"/> over the run.
        /// </summary>
        /// <param name="memory">
        /// Retained bytes after each round, each taken with the model empty.
        /// </param>
        /// <param name="report">
        /// The run report, added to the failure message.
        /// </param>
        public static void RequireNoLeak(long[] memory, string report)
        {
            int growthRounds = 0;
            for (int i = 1; i < memory.Length; i++)
            {
                if (memory[i] - memory[i - 1] > RoundGrowthBytes)
                {
                    growthRounds++;
                }
            }

            NUnit.Framework.Assert.That(growthRounds, NUnit.Framework.Is.LessThanOrEqualTo(AllowedGrowthRounds),
                "the memory held after a round rose by more than " + RoundGrowthBytes + " bytes in " + growthRounds + " rounds\n" + report);
            long growth = memory[memory.Length - 1] - memory[0];
            NUnit.Framework.Assert.That(growth, NUnit.Framework.Is.LessThanOrEqualTo(TotalGrowthBytes),
                "memory held after the last round is " + growth + " bytes more than after the first round\n" + report);
        }

        /// <summary>
        /// Fails when the file system and its device hold more after a later round than after the first one, the image pages taken off.
        /// </summary>
        /// <remarks>
        /// Every round ends with every file deleted, so the volume is empty again and the file system has nothing it needs to keep that it
        /// did not keep after round 1 (round 1 already used every call and a remount). Measured 2026-12-10 (Release, .NET 10, Windows 11) on
        /// all ten OS-9 variants of the 500-call run: the count is the same in every round to the object and the byte. So any change at all
        /// fails: one object kept per call is several hundred a round, and even one is something the file system kept that it should not.
        /// The image pages the device holds are taken off exactly: each is one 4096-byte array (BlockDeviceBase), and a page is added the
        /// first time the run writes somewhere new, which is the disk and not memory kept.
        /// </remarks>
        /// <param name="graph">
        /// What <see cref="StressMemory.Reachable"/> found after each round.
        /// </param>
        /// <param name="heldImageBytes">
        /// <see cref="BlockDeviceBase.HeldBytes"/> after each round, measured at the same moment.
        /// </param>
        /// <param name="pageSize">
        /// The size of one held page of the image.
        /// </param>
        /// <param name="report">
        /// The run report, added to the failure message.
        /// </param>
        public static void RequireNothingMoreHeld(HeldGraph[] graph, long[] heldImageBytes, int pageSize, string report)
        {
            long firstObjects = graph[0].Objects - (heldImageBytes[0] / pageSize);
            long firstBytes = graph[0].DataBytes - heldImageBytes[0];
            for (int i = 1; i < graph.Length; i++)
            {
                long objects = graph[i].Objects - (heldImageBytes[i] / pageSize);
                long bytes = graph[i].DataBytes - heldImageBytes[i];
                NUnit.Framework.Assert.That(objects, NUnit.Framework.Is.EqualTo(firstObjects),
                    "after round " + (i + 1) + " the file system and its device hold " + objects + " objects besides the image pages, after round 1 "
                    + firstObjects + "\n" + report);
                NUnit.Framework.Assert.That(bytes, NUnit.Framework.Is.EqualTo(firstBytes),
                    "after round " + (i + 1) + " the file system and its device hold " + bytes + " data bytes besides the image pages, after round 1 "
                    + firstBytes + "\n" + report);
            }
        }

        /// <summary>
        /// Fails when the fixed probe of any later round, at any fill level, read and wrote more than <see cref="BlockFactor"/> times as many
        /// blocks as in round 1. The probe times are in the report only (see <see cref="StressTimings.ProbeGrowth"/>).
        /// </summary>
        /// <param name="timings">
        /// The timings of the run.
        /// </param>
        /// <param name="report">
        /// The run report, added to the failure message.
        /// </param>
        public static void RequireNoSlowdown(StressTimings timings, string report)
        {
            string growth = timings.ProbeGrowth(BlockFactor);
            NUnit.Framework.Assert.That(growth, NUnit.Framework.Is.Empty, "the same calls got slower as the run went on:\n" + growth + report);
        }
    }

    /// <summary>
    /// A block device that passes every call to another one and counts the blocks read and written and the flushes.
    /// </summary>
    /// <remarks>
    /// The file system under test is given this device, so the counts are exactly the work it asked for. The test's own reads go to the inner
    /// device and are not counted.
    /// </remarks>
    internal sealed class CountingBlockDevice : IBlockDevice
    {
        private readonly IBlockDevice _inner;

        /// <summary>
        /// Creates a counting device in front of another device.
        /// </summary>
        /// <param name="inner">
        /// The device that does the work.
        /// </param>
        public CountingBlockDevice(IBlockDevice inner)
        {
            _inner = inner;
        }

        /// <summary>
        /// Gets or sets whether counting is paused, for the test's own checks that go through the file system.
        /// </summary>
        public bool Paused { get; set; }

        /// <summary>
        /// Gets the number of blocks read so far.
        /// </summary>
        public long Reads { get; private set; }

        /// <summary>
        /// Gets the number of blocks written so far.
        /// </summary>
        public long Writes { get; private set; }

        /// <summary>
        /// Gets the number of flushes so far.
        /// </summary>
        public long Flushes { get; private set; }

        /// <summary>
        /// Gets the block size of the inner device.
        /// </summary>
        public int BlockSize => _inner.BlockSize;

        /// <summary>
        /// Gets the number of blocks of the inner device.
        /// </summary>
        public uint TotalBlocks => _inner.TotalBlocks;

        /// <summary>
        /// Gets whether the inner device is read-only.
        /// </summary>
        public bool IsReadOnly => _inner.IsReadOnly;

        /// <summary>
        /// Gets whether the inner device is mounted.
        /// </summary>
        public bool IsMounted => _inner.IsMounted;

        /// <summary>
        /// Gets whether the inner device has variable geometry.
        /// </summary>
        public bool SupportsVariableGeometry => _inner.SupportsVariableGeometry;

        /// <summary>
        /// Mounts the inner device.
        /// </summary>
        /// <param name="imageStream">
        /// The image.
        /// </param>
        /// <param name="readOnly">
        /// True to mount read-only.
        /// </param>
        public void Mount(Stream imageStream, bool readOnly)
        {
            _inner.Mount(imageStream, readOnly);
        }

        /// <summary>
        /// Reads a block from the inner device and counts it.
        /// </summary>
        /// <param name="address">
        /// The block.
        /// </param>
        /// <param name="buffer">
        /// Receives the block.
        /// </param>
        /// <returns>
        /// What the inner device returns.
        /// </returns>
        public int ReadBlock(BlockAddress address, Span<byte> buffer)
        {
            if (!Paused)
            {
                Reads++;
            }

            return _inner.ReadBlock(address, buffer);
        }

        /// <summary>
        /// Writes a block to the inner device and counts it.
        /// </summary>
        /// <param name="address">
        /// The block.
        /// </param>
        /// <param name="data">
        /// The block data.
        /// </param>
        public void WriteBlock(BlockAddress address, ReadOnlySpan<byte> data)
        {
            if (!Paused)
            {
                Writes++;
            }

            _inner.WriteBlock(address, data);
        }

        /// <summary>
        /// Gets the geometry of the inner device.
        /// </summary>
        /// <returns>
        /// What the inner device returns.
        /// </returns>
        public BlockDeviceInfo GetBlockDeviceInfo()
        {
            return _inner.GetBlockDeviceInfo();
        }

        /// <summary>
        /// Gets the blocks per track of the inner device.
        /// </summary>
        /// <param name="track">
        /// The track.
        /// </param>
        /// <returns>
        /// What the inner device returns.
        /// </returns>
        public int GetBlocksPerTrack(int track)
        {
            return _inner.GetBlocksPerTrack(track);
        }

        /// <summary>
        /// Flushes the inner device and counts it.
        /// </summary>
        public void Flush()
        {
            if (!Paused)
            {
                Flushes++;
            }

            _inner.Flush();
        }

        /// <summary>
        /// Does nothing: the inner device belongs to the test, which disposes it.
        /// </summary>
        public void Dispose()
        {
        }
    }

    /// <summary>
    /// What <see cref="StressMemory.Reachable"/> found: objects and data bytes the code under test holds.
    /// </summary>
    /// <param name="Objects">
    /// The number of objects reachable.
    /// </param>
    /// <param name="DataBytes">
    /// The bytes of data in the reachable arrays and strings.
    /// </param>
    internal readonly record struct HeldGraph(long Objects, long DataBytes);

    /// <summary>
    /// Memory and file handle checks shared by the stress tests.
    /// </summary>
    internal static class StressMemory
    {
        /// <summary>
        /// Collects all garbage, runs the finalizers, collects again, and gives the bytes still held by live objects.
        /// </summary>
        /// <returns>
        /// The result of <see cref="GC.GetTotalMemory(bool)"/> after a full collection.
        /// </returns>
        public static long Retained()
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, true, true);
            GC.WaitForPendingFinalizers();
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, true, true);
            return GC.GetTotalMemory(true);
        }

        /// <summary>
        /// Counts what the code under test holds: every object reachable from the given roots and from the static fields of the types in the
        /// given assemblies, walked field by field after a full collection.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <see cref="Retained"/> counts every live object in the process. The test host, NUnit and the runtime keep objects too, from other
        /// threads and at times the test does not choose, so a rise in that number is not proof that the file system kept something. On the
        /// GitHub runner (run 48426908755, 2026-12-09) the whole heap rose by 23,280 and 29,464 bytes in two rounds of the OS-9 CoCo 40-track
        /// run while the image pages the device held stayed at 184,320 bytes, and the same seed passed locally. This walk sees only what the
        /// file system, its device and the static state of their assemblies keep, which is what the leak check is for.
        /// </para>
        /// <para>
        /// The sizes are exact counts, not heap bytes: the number of objects, and the bytes of data in arrays and strings (element count times
        /// element size). The runtime's object headers and padding are not counted, because .NET has no public way to read them.
        /// </para>
        /// </remarks>
        /// <param name="roots">
        /// The objects under test, for example the file system and its block device. Null entries are skipped.
        /// </param>
        /// <param name="staticAssemblies">
        /// Assemblies whose static fields are walked too, so a static cache that grows is seen.
        /// </param>
        /// <returns>
        /// The objects and data bytes reachable.
        /// </returns>
        public static HeldGraph Reachable(object?[] roots, System.Reflection.Assembly[] staticAssemblies)
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, true, true);
            GC.WaitForPendingFinalizers();
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, true, true);

            System.Collections.Generic.HashSet<object> seen = new System.Collections.Generic.HashSet<object>(System.Collections.Generic.ReferenceEqualityComparer.Instance);
            System.Collections.Generic.Stack<object> pending = new System.Collections.Generic.Stack<object>();

            // The walk's own field cache grows as it meets new types; marked as seen so the walk does not count itself.
            seen.Add(FieldCache);
            for (int i = 0; i < roots.Length; i++)
            {
                if (roots[i] != null)
                {
                    pending.Push(roots[i]!);
                }
            }

            System.Reflection.BindingFlags staticFlags = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public
                | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly;
            for (int a = 0; a < staticAssemblies.Length; a++)
            {
                Type[] types = staticAssemblies[a].GetTypes();
                for (int t = 0; t < types.Length; t++)
                {
                    // A generic type definition has no statics of its own to read; its closed forms are reached through objects.
                    if (types[t].ContainsGenericParameters)
                    {
                        continue;
                    }

                    System.Reflection.FieldInfo[] fields = types[t].GetFields(staticFlags);
                    for (int f = 0; f < fields.Length; f++)
                    {
                        if (fields[f].IsLiteral || fields[f].FieldType.IsPointer)
                        {
                            continue;
                        }

                        object? value = fields[f].GetValue(null);
                        if (value != null)
                        {
                            pending.Push(value);
                        }
                    }
                }
            }

            long objects = 0;
            long dataBytes = 0;
            while (pending.Count > 0)
            {
                object item = pending.Pop();
                Type type = item.GetType();
                if (Skipped(type) || !seen.Add(item))
                {
                    continue;
                }

                objects++;
                if (item is string text)
                {
                    dataBytes += text.Length * 2L;
                    continue;
                }

                if (item is Array array)
                {
                    Type element = type.GetElementType()!;
                    if (element.IsPrimitive || element.IsEnum)
                    {
                        dataBytes += Buffer.ByteLength(array);
                        continue;
                    }

                    if (element.IsPointer)
                    {
                        continue;
                    }

                    dataBytes += array.LongLength * (element.IsValueType ? ValueSize(element) : IntPtr.Size);
                    if (!WalkElements(element))
                    {
                        continue;
                    }

                    // Arrays of references, and of structs that carry references (a Dictionary's entries), are walked element by element.
                    System.Collections.IEnumerator elements = array.GetEnumerator();
                    while (elements.MoveNext())
                    {
                        PushFields(elements.Current, pending);
                    }

                    continue;
                }

                PushFields(item, pending, true);
            }

            return new HeldGraph(objects, dataBytes);
        }

        /// <summary>
        /// Pushes the references an object or a boxed struct holds.
        /// </summary>
        /// <param name="item">
        /// The object, a boxed struct, or null.
        /// </param>
        /// <param name="pending">
        /// The walk's list of objects still to visit.
        /// </param>
        /// <param name="isObject">
        /// True when <paramref name="item"/> was already counted as an object, so its own fields are read; false for an array element, which
        /// is pushed as an object when it is a reference and read in place when it is a struct.
        /// </param>
        private static void PushFields(object? item, System.Collections.Generic.Stack<object> pending, bool isObject = false)
        {
            if (item == null)
            {
                return;
            }

            Type type = item.GetType();
            if (!isObject && !type.IsValueType)
            {
                pending.Push(item);
                return;
            }

            if (type.IsPrimitive || type.IsEnum)
            {
                return;
            }

            System.Reflection.FieldInfo[] fields = InstanceFields(type);
            for (int f = 0; f < fields.Length; f++)
            {
                Type fieldType = fields[f].FieldType;
                if (fieldType.IsPrimitive || fieldType.IsEnum || fieldType.IsPointer || fieldType.IsByRefLike)
                {
                    continue;
                }

                object? value = fields[f].GetValue(item);
                if (value == null)
                {
                    continue;
                }

                if (fieldType.IsValueType)
                {
                    // A struct field lives inside its owner: read its fields in place, do not count it as an object.
                    PushFields(value, pending);
                }
                else
                {
                    pending.Push(value);
                }
            }
        }

        // Instance fields of a type and all its base types, kept per type because the walk asks for the same few types many times.
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, System.Reflection.FieldInfo[]> FieldCache =
            new System.Collections.Concurrent.ConcurrentDictionary<Type, System.Reflection.FieldInfo[]>();

        private static System.Reflection.FieldInfo[] InstanceFields(Type type)
        {
            if (FieldCache.TryGetValue(type, out System.Reflection.FieldInfo[]? cached))
            {
                return cached;
            }

            System.Collections.Generic.List<System.Reflection.FieldInfo> all = new System.Collections.Generic.List<System.Reflection.FieldInfo>();
            System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public
                | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly;
            for (Type? t = type; t != null; t = t.BaseType)
            {
                all.AddRange(t.GetFields(flags));
            }

            System.Reflection.FieldInfo[] result = all.ToArray();
            FieldCache[type] = result;
            return result;
        }

        // Reflection objects are the runtime's, shared by the whole process, and not something the code under test allocates per call.
        private static bool Skipped(Type type)
        {
            return typeof(System.Reflection.MemberInfo).IsAssignableFrom(type)
                || typeof(System.Reflection.Assembly).IsAssignableFrom(type)
                || typeof(System.Reflection.Module).IsAssignableFrom(type)
                || type.IsPointer;
        }

        // A struct element needs a walk only when the struct can hold a reference.
        private static bool WalkElements(Type element)
        {
            if (!element.IsValueType)
            {
                return true;
            }

            return HoldsReference(element);
        }

        private static bool HoldsReference(Type valueType)
        {
            System.Reflection.FieldInfo[] fields = InstanceFields(valueType);
            for (int f = 0; f < fields.Length; f++)
            {
                Type fieldType = fields[f].FieldType;
                if (!fieldType.IsValueType)
                {
                    return true;
                }

                if (!fieldType.IsPrimitive && !fieldType.IsEnum && !fieldType.IsPointer && HoldsReference(fieldType))
                {
                    return true;
                }
            }

            return false;
        }

        // The size of a struct as the runtime lays it out in an array: Unsafe.SizeOf<T>, called through reflection for a type known only at run time.
        private static long ValueSize(Type valueType)
        {
            System.Reflection.MethodInfo sizeOf = typeof(System.Runtime.CompilerServices.Unsafe).GetMethod("SizeOf")!.MakeGenericMethod(valueType);
            return (int)sizeOf.Invoke(null, null)!;
        }

        /// <summary>
        /// How long the retained memory must stay flat before the first measured round: longer than the 1.5 s timer on which the VSTest test
        /// host sends run statistics while a test runs, so at least one send falls inside the flat stretch.
        /// </summary>
        public const int HostQuietMilliseconds = 2000;

        /// <summary>
        /// Longest the wait for the flat stretch may take before the run goes on without it.
        /// </summary>
        public const int HostQuietLimitMilliseconds = 20000;

        // Set once a flat stretch was seen in this process: the test host's one-time step is behind us for every later run.
        private static bool _hostSettled;

        /// <summary>
        /// Waits until the retained memory has stayed within <see cref="StressChecks.RoundGrowthBytes"/> for
        /// <see cref="HostQuietMilliseconds"/>, once per test process.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The memory check counts every byte the process keeps, the test host's too. The first time the VSTest test host sends run statistics
        /// it builds its JSON serialization caches (TestRunStatisticsConverter, TestObjectConverter; seen in heap dumps per round), about
        /// 300 KB that stay. When a stress test is the first test of a process (a filtered run) that send falls inside the first rounds, and the
        /// step was counted as growth in two rounds (DECB 35 tracks, 2 runs of 10 red: +200 kB, +96 kB, then flat).
        /// </para>
        /// <para>
        /// The host sends on a timer while a test runs. If the first send has not happened yet, it happens inside any stretch longer than the
        /// timer, the memory rises and the stretch starts again; so a flat stretch means the first send is done. A later send builds nothing
        /// new and leaves the memory flat. Called before the first round is measured, so the first use of the file system's own code still
        /// lands in the first measurement.
        /// </para>
        /// </remarks>
        /// <returns>
        /// A line for the run report: how long the wait took, and whether it ended on the limit instead of a flat stretch.
        /// </returns>
        public static string WaitForTestHostWarmUp()
        {
            if (_hostSettled)
            {
                return "test host already settled in this process";
            }

            System.Diagnostics.Stopwatch total = System.Diagnostics.Stopwatch.StartNew();
            System.Diagnostics.Stopwatch quiet = System.Diagnostics.Stopwatch.StartNew();
            long reference = Retained();
            while (total.ElapsedMilliseconds < HostQuietLimitMilliseconds)
            {
                System.Threading.Thread.Sleep(100);
                long now = Retained();
                if (now - reference > StressChecks.RoundGrowthBytes)
                {
                    reference = now;
                    quiet.Restart();
                }
                else if (quiet.ElapsedMilliseconds >= HostQuietMilliseconds)
                {
                    _hostSettled = true;
                    return "test host settled after " + total.ElapsedMilliseconds + " ms";
                }
            }

            return "test host did NOT settle within " + HostQuietLimitMilliseconds + " ms; the memory check below includes its step";
        }

        /// <summary>
        /// Measures what one byte array of the given length costs on the managed heap: its bytes plus the runtime's object header.
        /// </summary>
        /// <param name="length">
        /// The number of bytes in the array.
        /// </param>
        /// <returns>
        /// The bytes the runtime allocated for one such array on this thread.
        /// </returns>
        public static long ArrayCost(int length)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            byte[] array = new byte[length];
            long after = GC.GetAllocatedBytesForCurrentThread();
            GC.KeepAlive(array);
            return after - before;
        }

        /// <summary>
        /// Tells whether a file can be opened with no sharing at all, which fails while any handle to it is still open.
        /// </summary>
        /// <param name="path">
        /// The file.
        /// </param>
        /// <param name="reason">
        /// The error when it cannot be opened, otherwise an empty string.
        /// </param>
        /// <returns>
        /// True when the file could be opened alone.
        /// </returns>
        public static bool CanOpenExclusively(string path, out string reason)
        {
            try
            {
                using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    reason = string.Empty;
                    return true;
                }
            }
            catch (IOException ex)
            {
                reason = ex.Message;
                return false;
            }
        }

        /// <summary>
        /// Reads a whole file that another stream may hold open for writing.
        /// </summary>
        /// <param name="path">
        /// The file.
        /// </param>
        /// <returns>
        /// The bytes of the file.
        /// </returns>
        public static byte[] ReadShared(string path)
        {
            using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                byte[] all = new byte[stream.Length];
                stream.ReadExactly(all, 0, all.Length);
                return all;
            }
        }
    }
}
