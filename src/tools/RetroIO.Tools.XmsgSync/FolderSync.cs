//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;

using RetroIO.Protocols.Xmsg.Sync;

namespace RetroIO.Tools.XmsgSync
{
    /// <summary>
    /// Watches a folder and keeps it copied into a SINTRAN user's directory, remembering what was sent; optionally
    /// fetches files asked for with <c>.req</c> files.
    /// </summary>
    /// <remarks>
    /// <para><b>A port of RetroIO's SyncDaemon</b></para>
    /// The same cycle and rules as <c>SyncDaemon</c> (RetroIO.Protocols.Xmsg.Hosting): read and hash the folder on a
    /// timer, let the settle tracker hold back a file still being written, plan against the ledger, carry one
    /// transfer at a time, and save the ledger the moment it learns anything. The planner, ledger and settle tracker are
    /// RetroIO.Protocols.Xmsg.Sync's, unchanged; only the transfers go through the program port.
    /// <para><b>One folder per user, or a root of user folders</b></para>
    /// A SINTRAN user directory is flat, so a folder can only be one user. With the user <see cref="RootMarker"/> every
    /// subfolder is a user name: <c>root\SYSTEM\CHATSV.PLNC</c> goes to <c>(SYSTEM)CHATSV:PLNC</c>.
    /// <para><b>The machine's directory is not listed</b></para>
    /// As in the old daemon: a file the ledger has carried before is taken to exist there and is REPLACED; anything else
    /// is CREATED. A file deleted on the machine behind our back is the one case that gets this wrong.
    /// </remarks>
    public sealed class FolderSync
    {
        /// <summary>
        /// The user that means "this folder is a root of user folders".
        /// </summary>
        public const string RootMarker = "*";

        /// <summary>
        /// The ledger's file name in the state folder; the same name as the old daemon's.
        /// </summary>
        public const string LedgerFileName = "xmsg-sync-ledger.state";

        private readonly List<SyncFolderMapping> _mappings;
        private readonly SyncPass _pass;
        private readonly SyncRunner _runner;
        private readonly ISyncTransferAgent _agent;
        private readonly SyncLedger _ledger;
        private readonly string _ledgerPath;
        private readonly string _machine;
        private readonly string? _pullFolder;
        private readonly TimeSpan _scanEvery;
        private readonly FaProgramTransfer.LogLine? _log;
        private DateTime _lastScan = DateTime.MinValue;

        /// <summary>
        /// Initializes a new instance of the <see cref="FolderSync"/> class.
        /// </summary>
        /// <param name="folder">
        /// The folder to copy from.
        /// </param>
        /// <param name="machine">
        /// The SINTRAN machine's name.
        /// </param>
        /// <param name="user">
        /// The SINTRAN user whose directory receives the files, or <see cref="RootMarker"/>.
        /// </param>
        /// <param name="agent">
        /// Carries the transfers.
        /// </param>
        /// <param name="quietPeriod">
        /// How long a file must stop changing before it is sent.
        /// </param>
        /// <param name="scanEvery">
        /// How often the folder is read.
        /// </param>
        /// <param name="pullFolder">
        /// Where fetch requests are dropped, or null.
        /// </param>
        /// <param name="stateFolder">
        /// Where the ledger is kept.
        /// </param>
        /// <param name="log">
        /// Where progress lines go, or null.
        /// </param>
        /// <exception cref="ArgumentNullException">
        /// Thrown when a required argument is null.
        /// </exception>
        public FolderSync(
            string folder,
            string machine,
            string user,
            ISyncTransferAgent agent,
            TimeSpan quietPeriod,
            TimeSpan scanEvery,
            string? pullFolder,
            string stateFolder,
            FaProgramTransfer.LogLine? log)
        {
            if (folder == null)
            {
                throw new ArgumentNullException(nameof(folder));
            }

            if (user == null)
            {
                throw new ArgumentNullException(nameof(user));
            }

            if (stateFolder == null)
            {
                throw new ArgumentNullException(nameof(stateFolder));
            }

            _machine = machine ?? throw new ArgumentNullException(nameof(machine));
            _agent = agent ?? throw new ArgumentNullException(nameof(agent));
            _scanEvery = scanEvery;
            _pullFolder = pullFolder;
            _log = log;

            _mappings = new List<SyncFolderMapping>();
            SyncFolderMap map = new SyncFolderMap();
            if (user == RootMarker)
            {
                string[] userFolders = Directory.Exists(folder) ? Directory.GetDirectories(folder) : Array.Empty<string>();
                for (int i = 0; i < userFolders.Length; i++)
                {
                    SyncFolderMapping perUser = new SyncFolderMapping(userFolders[i], machine, Path.GetFileName(userFolders[i]).ToUpperInvariant());
                    perUser.Direction = SyncDirection.ToMachine;
                    _mappings.Add(perUser);
                    map.Add(perUser);
                }

                if (_mappings.Count == 0)
                {
                    // Loud, or it would scan nothing and look healthy (SyncDaemon constructor).
                    Say("ROOT " + folder + " HAS NO USER FOLDERS. Make a subfolder named after a SINTRAN user, such as SYSTEM, "
                        + "and drop files in it.");
                }
            }
            else
            {
                SyncFolderMapping single = new SyncFolderMapping(folder, machine, user.ToUpperInvariant());
                single.Direction = SyncDirection.ToMachine;
                _mappings.Add(single);
                map.Add(single);
            }

            // WHAT HAS ALREADY BEEN CARRIED, across restarts. Without it everything is offered again after a restart,
            // and each file the machine already has is a create SINTRAN refuses (SyncDaemon constructor).
            Directory.CreateDirectory(stateFolder);
            _ledgerPath = Path.Combine(stateFolder, LedgerFileName);
            _ledger = SyncLedgerFile.Load(_ledgerPath);
            Say("ledger: " + _ledgerPath + " (" + _ledger.Count + " file(s) already carried)");

            _runner = new SyncRunner(agent, _ledger);
            _runner.Log = Say;
            _pass = new SyncPass(new SyncPlanner(map, _ledger), new FileSettleTracker(quietPeriod.Ticks));
            _pass.Log = Say;

            Say("watching " + folder + " -> " + machine + "(" + user + "), reading it every "
                + scanEvery.TotalSeconds.ToString("F0", System.Globalization.CultureInfo.InvariantCulture)
                + " s, a file must be still for " + quietPeriod.TotalSeconds.ToString("F0", System.Globalization.CultureInfo.InvariantCulture) + " s");

            if (_pullFolder != null)
            {
                Directory.CreateDirectory(_pullFolder);
                Say("fetch requests: drop NAME.req in " + _pullFolder + " holding one file name such as (SYSTEM)CHAT:LIST. The file "
                    + "arrives as NAME beside it; the .req becomes .taken, or .failed with the reason.");
            }
        }

        /// <summary>
        /// Gets how many transfers have completed.
        /// </summary>
        public int Completed
        {
            get { return _runner.Completed; }
        }

        /// <summary>
        /// Gets how many transfers have failed.
        /// </summary>
        public int FailedCount
        {
            get { return _runner.Failed; }
        }

        /// <summary>
        /// Gets how many transfers wait.
        /// </summary>
        public int Queued
        {
            get { return _runner.Queued; }
        }

        /// <summary>
        /// Gets a value indicating whether a transfer is running.
        /// </summary>
        public bool Busy
        {
            get { return _runner.Busy; }
        }

        /// <summary>
        /// Gets the ledger.
        /// </summary>
        public SyncLedger Ledger
        {
            get { return _ledger; }
        }

        /// <summary>
        /// Does one round: reads the folder when it is due, then moves the queue and the running transfer on.
        /// </summary>
        /// <param name="nowUtc">
        /// The time now.
        /// </param>
        /// <returns>
        /// True when a transfer is running or waiting.
        /// </returns>
        public bool Step(DateTime nowUtc)
        {
            if (nowUtc - _lastScan >= _scanEvery)
            {
                _lastScan = nowUtc;
                Scan(nowUtc);
                ScanPullRequests();
            }

            int doneBefore = _runner.Completed;
            int ledgerBefore = _ledger.Revision;
            try
            {
                _runner.Pump(nowUtc);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException)
            {
                // A file that cannot be carried is a failed file; the sync goes on. MEASURED 2026-08-11: a file name
                // the open request refused threw out of Begin and stopped the whole old runner (SyncDaemon.Pump).
                Say("*** the transfer could not be built and was dropped: " + ex.Message);
            }

            // Saved the moment the ledger learns ANYTHING: a refused create teaches it a file exists without a
            // transfer completing. MEASURED 2026-08-18: that fact was lost when the old daemon only saved on a
            // completed transfer (SyncDaemon.Pump).
            if (_runner.Completed != doneBefore || _ledger.Revision != ledgerBefore)
            {
                SyncLedgerFile.Save(_ledger, _ledgerPath);
            }

            return _runner.Busy || _runner.Queued > 0;
        }

        private void Scan(DateTime nowUtc)
        {
            for (int m = 0; m < _mappings.Count; m++)
            {
                ScanOne(_mappings[m], nowUtc);
            }
        }

        private void ScanOne(SyncFolderMapping mapping, DateTime nowUtc)
        {
            List<string> unreadable = new List<string>();
            IReadOnlyList<LocalFileState> files = LocalFolderScanner.Scan(mapping.LocalFolder, mapping.Subfolders, unreadable);
            if (unreadable.Count > 0)
            {
                Say(unreadable.Count + " file(s) could not be read this pass (something else has them open); they wait for the next one");
            }

            Dictionary<string, FileSizeAndTime> stamps = new Dictionary<string, FileSizeAndTime>();
            for (int i = 0; i < files.Count; i++)
            {
                try
                {
                    FileInfo info = new FileInfo(files[i].Path);
                    stamps[files[i].Path] = new FileSizeAndTime(info.Length, info.LastWriteTimeUtc.Ticks);
                }
                catch (IOException)
                {
                    // No stamp means settled to the pass.
                }
            }

            int queued = _pass.Run(mapping, files, stamps, Array.Empty<RemoteFileState>(), _runner, nowUtc.Ticks);
            if (queued > 0)
            {
                Say(queued + " transfer(s) queued, " + _runner.Queued + " waiting");
            }
        }

        /// <summary>
        /// Turns every waiting <c>.req</c> file into a queued fetch, renaming it first so it is taken exactly once.
        /// </summary>
        /// <remarks>
        /// SyncDaemon.ScanPullRequests: renamed BEFORE it is queued, or a slow transfer would see it queued again on
        /// every pass; a bad request is renamed too, with the reason written into it.
        /// </remarks>
        private void ScanPullRequests()
        {
            if (_pullFolder == null)
            {
                return;
            }

            string[] requests;
            try
            {
                requests = Directory.GetFiles(_pullFolder, "*.req");
            }
            catch (IOException)
            {
                return;
            }

            for (int i = 0; i < requests.Length; i++)
            {
                string reqPath = requests[i];
                string spec;
                try
                {
                    spec = File.ReadAllText(reqPath).Trim();
                }
                catch (IOException)
                {
                    continue;
                }

                string target = reqPath.Substring(0, reqPath.Length - 4);
                if (spec.Length == 0)
                {
                    FailRequest(reqPath, "the request file is empty - it must hold one file name");
                    continue;
                }

                if (spec.IndexOf('\n') >= 0 || spec.IndexOf('\r') >= 0)
                {
                    FailRequest(reqPath, "one file name per request file, and this one has more than a line");
                    continue;
                }

                string taken = target + ".taken";
                try
                {
                    if (File.Exists(taken))
                    {
                        File.Delete(taken);
                    }

                    File.Move(reqPath, taken);
                }
                catch (IOException)
                {
                    continue;
                }

                // As the old daemon: the file name as written. A user group in it, D100(UTILITY).CHAT:LIST, sets the
                // reserve's user (SyncFolderMap.ToUser); without one the reserve names SYSTEM, the frame-level clients'
                // default (FaFileEndpoint).
                List<SyncAction> actions = new List<SyncAction>();
                actions.Add(new SyncAction(SyncActionKind.Pull, target, spec, "asked for by a .req file"));
                _runner.Enqueue(actions, _machine);
                Say("fetch " + spec + " -> " + target + " queued");
            }
        }

        private void FailRequest(string reqPath, string why)
        {
            Say("fetch request " + reqPath + " refused: " + why);
            try
            {
                string failed = reqPath + ".failed";
                if (File.Exists(failed))
                {
                    File.Delete(failed);
                }

                File.WriteAllText(reqPath, why + Environment.NewLine);
                File.Move(reqPath, failed);
            }
            catch (IOException)
            {
                // Said on the console; the request is refused again next pass.
            }
        }

        private void Say(string line)
        {
            _log?.Invoke(line.StartsWith("[sync]", StringComparison.Ordinal) ? line : "[sync] " + line);
        }
    }
}
