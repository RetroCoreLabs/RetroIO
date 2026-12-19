//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;

using RetroIO.Protocols.Xmsg.Sync;

using Xunit;

namespace RetroIO.Protocols.Xmsg.Sync.Tests
{
    /// <summary>
    /// One daemon cycle: what it offers the planner, and - the point of the whole class - what it
    /// holds back because somebody is still writing it.
    /// </summary>
    public sealed class SyncPassTests
    {
        /// <summary>
        /// A root folder of this machine (the system temp folder), so no drive letter is written into
        /// the tests. The paths under it are only compared as strings, never touched on disk.
        /// </summary>
        private static readonly string Root = System.IO.Path.GetTempPath().TrimEnd('\\', '/');

        /// <summary>
        /// An agent that accepts everything, so a pass can be tested without a machine.
        /// </summary>
        private sealed class AcceptingAgent : ISyncTransferAgent
        {
            public bool Ready
            {
                get { return true; }
            }

            public bool Begin(SyncTransferRequest request)
            {
                return true;
            }

            public bool Poll(out SyncTransferResult? result)
            {
                result = null;
                return false;
            }
        }

        private const long Quiet = 1000;

        private static SyncFolderMapping Mapping()
        {
            SyncFolderMapping mapping = new SyncFolderMapping(Root + "\\work", "D100", "SYSTEM");
            mapping.Direction = SyncDirection.ToMachine;
            return mapping;
        }

        /// <summary>
        /// Builds a pass, a runner and the ledger they share, with the mapping REGISTERED.
        /// </summary>
        /// <remarks>
        /// The mapping has to be in the map, not merely passed to Plan: the planner checks that the
        /// file's folder resolves back to the SAME mapping instance, so that a file cannot be
        /// carried to the wrong user's flat directory. Building the two separately is a test bug,
        /// and it produced an empty plan with no error - which is the planner behaving correctly.
        /// </remarks>
        private static SyncPass BuildPass(
            SyncFolderMapping mapping, out SyncRunner runner, out SyncLedger ledger)
        {
            ledger = new SyncLedger();
            runner = new SyncRunner(new AcceptingAgent(), ledger);

            SyncFolderMap map = new SyncFolderMap();
            map.Add(mapping);

            return new SyncPass(new SyncPlanner(map, ledger), new FileSettleTracker(Quiet));
        }

        /// <summary>
        /// A file that is still being written is NOT offered, and is offered once it stops.
        /// </summary>
        /// <remarks>
        /// The case the settle tracker exists for. Catch a save halfway and the machine gets half a
        /// source file, which fails on the far side looking like a compiler fault rather than a
        /// race here.
        /// </remarks>
        [Fact]
        public void AFileStillBeingWrittenIsHeldBackUntilItStops()
        {
            SyncRunner runner;
            SyncLedger ledger;
            SyncFolderMapping mapping = Mapping();
            SyncPass pass = BuildPass(mapping, out runner, out ledger);

            List<LocalFileState> files = new List<LocalFileState>();
            files.Add(new LocalFileState(Root + "\\work\\A.SYMB", new byte[] { 1 }));

            Dictionary<string, FileSizeAndTime> stamps = new Dictionary<string, FileSizeAndTime>();

            // First sight of the file: the clock starts, nothing is settled yet.
            stamps[Root + "\\work\\A.SYMB"] = new FileSizeAndTime(100, 5);
            int queued = pass.Run(mapping, files, stamps, Array.Empty<RemoteFileState>(), runner, 0);
            Assert.Equal(0, queued);

            // It grew, so the clock restarts even though time has passed.
            stamps[Root + "\\work\\A.SYMB"] = new FileSizeAndTime(400, 900);
            queued = pass.Run(mapping, files, stamps, Array.Empty<RemoteFileState>(), runner, 900);
            Assert.Equal(0, queued);

            // Unchanged for longer than the quiet period: now it may go.
            queued = pass.Run(mapping, files, stamps, Array.Empty<RemoteFileState>(), runner, 2500);
            Assert.Equal(1, queued);
        }

        /// <summary>
        /// A file with no size stamp is treated as settled.
        /// </summary>
        /// <remarks>
        /// Lets a caller that does not care about settling - a one-shot push, a test - use the same
        /// pass without inventing timestamps.
        /// </remarks>
        [Fact]
        public void AFileWithNoStampIsOfferedStraightAway()
        {
            SyncRunner runner;
            SyncLedger ledger;
            SyncFolderMapping mapping = Mapping();
            SyncPass pass = BuildPass(mapping, out runner, out ledger);

            List<LocalFileState> files = new List<LocalFileState>();
            files.Add(new LocalFileState(Root + "\\work\\B.SYMB", new byte[] { 2 }));

            int queued = pass.Run(
                mapping, files, new Dictionary<string, FileSizeAndTime>(),
                Array.Empty<RemoteFileState>(), runner, 0);

            Assert.Equal(1, queued);
        }

        /// <summary>
        /// A file already carried at this exact content is not queued again.
        /// </summary>
        /// <remarks>
        /// The ledger doing its job through the pass: saving a file without editing it is a normal
        /// habit and must not cost a transfer.
        /// </remarks>
        [Fact]
        public void ContentAlreadyCarriedIsNotQueuedAgain()
        {
            SyncRunner runner;
            SyncLedger ledger;
            SyncFolderMapping mapping = Mapping();
            SyncPass pass = BuildPass(mapping, out runner, out ledger);

            byte[] hash = new byte[] { 3, 3, 3 };
            ledger.RecordTransfer(Root + "\\work\\C.SYMB", hash, SyncDirection.ToMachine);

            List<LocalFileState> files = new List<LocalFileState>();
            files.Add(new LocalFileState(Root + "\\work\\C.SYMB", hash));

            int queued = pass.Run(
                mapping, files, new Dictionary<string, FileSizeAndTime>(),
                Array.Empty<RemoteFileState>(), runner, 0);

            Assert.Equal(0, queued);
        }

        /// <summary>
        /// An empty listing still lets the first pass run.
        /// </summary>
        /// <remarks>
        /// Getting a listing off the machine is a conversation, not a function call, so the first
        /// pass usually has none. Everything local then reads as needing creating, which is right.
        /// </remarks>
        [Fact]
        public void AnEmptyRemoteListingMeansEverythingLocalIsNew()
        {
            SyncRunner runner;
            SyncLedger ledger;
            SyncFolderMapping mapping = Mapping();
            SyncPass pass = BuildPass(mapping, out runner, out ledger);

            List<LocalFileState> files = new List<LocalFileState>();
            files.Add(new LocalFileState(Root + "\\work\\D.SYMB", new byte[] { 4 }));
            files.Add(new LocalFileState(Root + "\\work\\E.SYMB", new byte[] { 5 }));

            int queued = pass.Run(
                mapping, files, new Dictionary<string, FileSizeAndTime>(),
                Array.Empty<RemoteFileState>(), runner, 0);

            Assert.Equal(2, queued);
        }

        /// <summary>
        /// An agent whose every transfer the machine refuses with one SINTRAN error number, and that
        /// counts the transfers it was asked to start.
        /// </summary>
        private sealed class RefusingAgent : ISyncTransferAgent
        {
            private readonly int _error;
            private bool _running;

            public RefusingAgent(int error)
            {
                _error = error;
            }

            public int Begun { get; private set; }

            public bool Ready
            {
                get { return !_running; }
            }

            public bool Begin(SyncTransferRequest request)
            {
                Begun++;
                _running = true;
                return true;
            }

            public bool Poll(out SyncTransferResult? result)
            {
                _running = false;
                result = SyncTransferResult.Refused("the machine said no", _error);
                return true;
            }
        }

        /// <summary>
        /// A create the machine refuses with 63, too many files, is tried 3 more times, 5 s, 10 s and
        /// 20 s apart, each retry saying which try it is and the wait; only after the third retry is
        /// refused does a warning say which file, which error, and that it waits for a change. It is
        /// then not sent again until the file changes on the PC side, and once it changes it is sent.
        /// </summary>
        /// <remarks>
        /// MEASURED 2026-12-12 on a D100 copy (BUGS row "a create the machine refuses for good"): user
        /// SYSTEM held its 256 files, the create was refused with 63, and the sync sent it again about
        /// every 5 s for ever. Ronny decided 2026-12-13: wait for a change, and write a warning; and
        /// 2026-12-14: three retries with a growing wait first. The time is the one passed to Pump, so
        /// the test moves the clock and never sleeps.
        /// </remarks>
        [Fact]
        public void ACreateRefusedWithTooManyFiles_IsRetriedThreeTimes_ThenWaitsForTheFileToChange_AndSaysSo()
        {
            RetriedThreeTimesThenWaitsForAChange(63, "Attempt to create too many files", SyncDirection.ToMachine, false);
        }

        /// <summary>
        /// A create on a write-protected pack, refused with 97, is held the same way as 63.
        /// </summary>
        /// <remarks>
        /// MEASURED 2026-12-18 on a D100 copy: the create on a pack remounted read-only was refused with 97 on 4 tries
        /// of 4. Ronny decided 2026-12-19: the same handling as 63.
        /// </remarks>
        [Fact]
        public void ACreateRefusedOnAWriteProtectedPack_IsRetriedThreeTimes_ThenWaitsForTheFileToChange()
        {
            RetriedThreeTimesThenWaitsForAChange(97, "Transfer error", SyncDirection.ToMachine, false);
        }

        /// <summary>
        /// An overwrite refused with 75, no read and write access, is held the same way as 63.
        /// </summary>
        /// <remarks>
        /// MEASURED 2026-12-18 on a D100 copy: the replace of a file with access N,N,RWACD was refused with 75 on 4
        /// tries of 4. Ronny decided 2026-12-19: hold refused overwrites and fetches too.
        /// </remarks>
        [Fact]
        public void AnOverwriteRefusedWithNoWriteAccess_IsRetriedThreeTimes_ThenWaitsForTheFileToChange()
        {
            RetriedThreeTimesThenWaitsForAChange(75, "Not read and write access", SyncDirection.ToMachine, true);
        }

        /// <summary>
        /// A fetch refused with 73, no read access, is tried 3 more times and then not again until the sync restarts:
        /// the machine's listing gives only a name and a type, so there is nothing that could show the file changed.
        /// </summary>
        /// <remarks>
        /// MEASURED 2026-12-18 on a D100 copy: the read of a file with access N,N,RWACD was refused with 73 on 4 tries
        /// of 4. Ronny decided 2026-12-19: hold refused fetches too.
        /// </remarks>
        [Fact]
        public void AFetchRefusedWithNoReadAccess_IsRetriedThreeTimes_ThenWaitsUntilTheSyncRestarts()
        {
            RetriedThreeTimesThenWaitsForAChange(73, "Not read access", SyncDirection.FromMachine, true);
        }

        /// <summary>
        /// Runs one refusal through a pass: the first try, 3 retries 5 s, 10 s and 20 s apart with a line each, then a
        /// warning naming the file, the error number and name and what it waits for; then no more tries on later
        /// passes. For a push, a change of the file on the PC side sends it again.
        /// </summary>
        /// <param name="error">
        /// The SINTRAN error number the machine refuses with.
        /// </param>
        /// <param name="errorName">
        /// The error's name the warning must carry.
        /// </param>
        /// <param name="direction">
        /// <see cref="SyncDirection.ToMachine"/> for a create or an overwrite, <see cref="SyncDirection.FromMachine"/>
        /// for a fetch.
        /// </param>
        /// <param name="onTheMachine">
        /// True when the machine's listing holds the file, which makes a push an overwrite and makes a fetch possible.
        /// </param>
        private static void RetriedThreeTimesThenWaitsForAChange(int error, string errorName, SyncDirection direction, bool onTheMachine)
        {
            SyncLedger ledger = new SyncLedger();
            RefusingAgent agent = new RefusingAgent(error);
            SyncRunner runner = new SyncRunner(agent, ledger);
            List<string> lines = new List<string>();
            runner.Log = lines.Add;

            SyncFolderMapping mapping = Mapping();
            mapping.Direction = direction;
            if (direction == SyncDirection.FromMachine)
            {
                mapping.AddPullType("SYMB");
            }

            SyncFolderMap map = new SyncFolderMap();
            map.Add(mapping);
            SyncPass pass = new SyncPass(new SyncPlanner(map, ledger), new FileSettleTracker(Quiet));

            string path = Root + "\\work\\F.SYMB";
            List<LocalFileState> files = new List<LocalFileState>();
            if (direction == SyncDirection.ToMachine)
            {
                files.Add(new LocalFileState(path, new byte[] { 6 }));
            }

            RemoteFileState[] remote = onTheMachine
                ? new RemoteFileState[] { new RemoteFileState("F", "SYMB") }
                : Array.Empty<RemoteFileState>();
            Dictionary<string, FileSizeAndTime> none = new Dictionary<string, FileSizeAndTime>();

            DateTime t = new DateTime(2026, 12, 14, 12, 0, 0, DateTimeKind.Utc);
            Assert.Equal(1, pass.Run(mapping, files, none, remote, runner, t.Ticks));
            runner.Pump(t);
            runner.Pump(t);
            Assert.Equal(1, agent.Begun);
            Assert.Equal(-1, IndexOf(lines, "WARNING"));

            int[] waits = new int[] { 5, 10, 20 };
            for (int retry = 0; retry < waits.Length; retry++)
            {
                Assert.True(IndexOf(lines, $"retry {retry + 1} of 3 in {waits[retry]} s") >= 0, string.Join("\n", lines));

                // A pass during the wait does not queue it a second time.
                Assert.Equal(0, pass.Run(mapping, files, none, remote, runner, t.Ticks));

                // One second short of the wait: not sent.
                runner.Pump(t.AddSeconds(waits[retry] - 1));
                Assert.Equal(retry + 1, agent.Begun);

                // The wait is over: sent, and refused again.
                t = t.AddSeconds(waits[retry]);
                runner.Pump(t);
                runner.Pump(t);
                runner.Pump(t);
                Assert.Equal(retry + 2, agent.Begun);
            }

            int warningAt = IndexOf(lines, "WARNING");
            Assert.True(warningAt >= 0, string.Join("\n", lines));
            string warning = lines[warningAt];
            Assert.Contains(path, warning, StringComparison.Ordinal);
            Assert.Contains(error.ToString(System.Globalization.CultureInfo.InvariantCulture), warning, StringComparison.Ordinal);
            Assert.Contains(errorName, warning, StringComparison.Ordinal);
            Assert.Contains(direction == SyncDirection.ToMachine ? "until the file changes" : "until the sync restarts", warning, StringComparison.Ordinal);

            // The same state, pass after pass and long after: not sent again.
            for (int pass2 = 0; pass2 < 3; pass2++)
            {
                t = t.AddMinutes(10);
                Assert.Equal(0, pass.Run(mapping, files, none, remote, runner, t.Ticks));
                runner.Pump(t);
                runner.Pump(t);
            }

            Assert.Equal(4, agent.Begun);
            Assert.Equal(1, runner.WaitingForChange);

            if (direction == SyncDirection.ToMachine)
            {
                // The file changes on the PC side: it is sent again.
                files[0] = new LocalFileState(path, new byte[] { 7 });
                Assert.Equal(1, pass.Run(mapping, files, none, remote, runner, t.Ticks));
                runner.Pump(t);
                Assert.Equal(5, agent.Begun);
            }
        }

        private static int IndexOf(List<string> lines, string text)
        {
            for (int i = 0; i < lines.Count; i++)
            {
                if (lines[i].Contains(text, StringComparison.Ordinal))
                {
                    return i;
                }
            }

            return -1;
        }

        /// <summary>
        /// A refusal that is not known to be for good (here 56, not directory access, not measured repeating) keeps the
        /// old behaviour: the next pass sends the file again.
        /// </summary>
        [Fact]
        public void ACreateRefusedWithAnotherError_IsSentAgainOnTheNextPass()
        {
            SyncLedger ledger = new SyncLedger();
            RefusingAgent agent = new RefusingAgent(56);
            SyncRunner runner = new SyncRunner(agent, ledger);

            SyncFolderMapping mapping = Mapping();
            SyncFolderMap map = new SyncFolderMap();
            map.Add(mapping);
            SyncPass pass = new SyncPass(new SyncPlanner(map, ledger), new FileSettleTracker(Quiet));

            List<LocalFileState> files = new List<LocalFileState>();
            files.Add(new LocalFileState(Root + "\\work\\G.SYMB", new byte[] { 8 }));
            Dictionary<string, FileSizeAndTime> none = new Dictionary<string, FileSizeAndTime>();

            pass.Run(mapping, files, none, Array.Empty<RemoteFileState>(), runner, 0);
            runner.Pump();
            runner.Pump();
            Assert.Equal(1, pass.Run(mapping, files, none, Array.Empty<RemoteFileState>(), runner, 0));
            runner.Pump();
            Assert.Equal(2, agent.Begun);
        }
    }
}
