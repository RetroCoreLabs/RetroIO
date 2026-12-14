//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.IO;

using RetroIO.Protocols.Xmsg.Sync;

using Xunit;

namespace RetroIO.Tools.XmsgSync.Tests
{
    /// <summary>
    /// The xmsg-sync program's sync loop writes the retry lines and the "[sync] WARNING:" line for a create the machine
    /// refuses for good to the program's console, the same writer its other lines go to.
    /// </summary>
    /// <remarks>
    /// The log here is a <see cref="TextWriter"/>'s WriteLine, exactly as <c>Commands.RunAsync</c> wires it: there the
    /// writer is <see cref="Console.Out"/> (Program.cs). Ronny, 2026-12-14: the warning line is enough as the warning,
    /// but it must come out on the console like the other internal logs.
    /// </remarks>
    public sealed class FolderSyncWarningTests
    {
        /// <summary>
        /// An agent whose every transfer the machine refuses with one SINTRAN error number.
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
        /// A create refused with 63 shows three retry lines and then the warning on the program's console writer.
        /// </summary>
        [Fact]
        public void ACreateRefusedForGood_ShowsTheRetriesAndTheWarningOnTheConsoleWriter()
        {
            string root = Path.Combine(Path.GetTempPath(), "xmsg-sync-warning-" + Guid.NewGuid().ToString("N"));
            string folder = Path.Combine(root, "out");
            Directory.CreateDirectory(folder);
            try
            {
                File.WriteAllText(Path.Combine(folder, "FULL.SYMB"), "no room for me");
                RefusingAgent agent = new RefusingAgent(63);
                StringWriter console = new StringWriter();
                FolderSync sync = new FolderSync(
                    folder, "D100", "SYSTEM", agent, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1), null,
                    Path.Combine(root, "state"), console.WriteLine);

                // One step a second of program time for two minutes: enough for 5 + 10 + 20 s of back-off.
                DateTime t = new DateTime(2026, 12, 14, 12, 0, 0, DateTimeKind.Utc);
                for (int i = 0; i < 120; i++)
                {
                    sync.Step(t);
                    sync.Step(t);
                    t = t.AddSeconds(1);
                }

                string said = console.ToString();
                Assert.Contains("retry 1 of 3 in 5 s", said, StringComparison.Ordinal);
                Assert.Contains("retry 2 of 3 in 10 s", said, StringComparison.Ordinal);
                Assert.Contains("retry 3 of 3 in 20 s", said, StringComparison.Ordinal);
                Assert.Contains("[sync] WARNING: ", said, StringComparison.Ordinal);
                Assert.Contains("FULL.SYMB", said, StringComparison.Ordinal);
                Assert.Equal(4, agent.Begun);
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }
    }
}
