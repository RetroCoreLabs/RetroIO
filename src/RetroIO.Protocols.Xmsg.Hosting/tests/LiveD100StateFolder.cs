//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Globalization;
using System.IO;
using System.Threading;

namespace RetroIO.Protocols.Xmsg.Hosting.Tests
{
    /// <summary>
    /// The state folder the live D100 tests share: one for the whole test run, as a real
    /// RetroServer keeps one state folder for its whole life.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Until 2026-12-13 every live test made a new empty state folder unless
    /// <c>RETROIO_D100_STATE_FOLDER</c> was set, so every test started its block of session port
    /// words (RetroIO aafa67b9) at 0x0211 again and D100 saw the same port word from one test to
    /// the next. A real node never does that, and the early ends of a listing (plan item A1) were
    /// all on a repeated port word, so the default now is one folder for the run.
    /// </para>
    /// <para>
    /// The run's folder is made under the system temp folder, named by the test process, and
    /// deleted when the process ends. <c>RETROIO_D100_STATE_FOLDER</c> still names a folder to use
    /// instead, kept across runs, and that one is never deleted here.
    /// </para>
    /// </remarks>
    internal sealed class LiveD100StateFolder : IDisposable
    {
        /// <summary>
        /// The environment variable that names a state folder to keep across runs.
        /// </summary>
        public const string KeptFolderVariable = "RETROIO_D100_STATE_FOLDER";

        private static readonly Lazy<LiveD100StateFolder> _run = new Lazy<LiveD100StateFolder>(CreateForRun, LazyThreadSafetyMode.ExecutionAndPublication);

        private readonly bool _made;

        /// <summary>
        /// Initializes a new instance of the <see cref="LiveD100StateFolder"/> class.
        /// </summary>
        /// <param name="kept">
        /// A folder to use and keep, or null or blank to make a new one under the temp folder.
        /// </param>
        public LiveD100StateFolder(string? kept)
        {
            if (!string.IsNullOrWhiteSpace(kept))
            {
                Path = kept;
                _made = false;
                return;
            }

            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "retroio-d100-state-" + Environment.ProcessId.ToString(CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
            _made = true;
        }

        /// <summary>
        /// Gets the folder the live tests of this test run share.
        /// </summary>
        /// <remarks>
        /// Made on first use; deleted when the test process ends, unless it came from
        /// <see cref="KeptFolderVariable"/>.
        /// </remarks>
        public static string ForThisRun
        {
            get { return _run.Value.Path; }
        }

        /// <summary>
        /// Gets the full path of the folder.
        /// </summary>
        public string Path { get; }

        /// <summary>
        /// Gets a value indicating whether the folder was made here (and so is deleted here).
        /// </summary>
        public bool Made
        {
            get { return _made; }
        }

        /// <summary>
        /// Deletes the folder and what is in it when it was made here; a kept folder is left.
        /// </summary>
        public void Dispose()
        {
            if (_made && Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }

        private static LiveD100StateFolder CreateForRun()
        {
            LiveD100StateFolder folder = new LiveD100StateFolder(Environment.GetEnvironmentVariable(KeptFolderVariable));
            AppDomain.CurrentDomain.ProcessExit += delegate
            {
                folder.Dispose();
            };
            return folder;
        }
    }
}
