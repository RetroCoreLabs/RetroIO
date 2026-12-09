//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;

using RetroIO.Protocols.Xmsg.Api;
using RetroIO.Protocols.Xmsg.Sync;

namespace RetroIO.Tools.XmsgSync
{
    /// <summary>
    /// Carries the folder sync's transfers through the program port, one at a time.
    /// </summary>
    /// <remarks>
    /// The port of RetroIO's <c>LiveSyncTransferAgent</c> (RetroIO.Protocols.Xmsg.Hosting), which does the same over a
    /// link of its own. The rules are its rules: the quotes follow the planner's create-or-replace decision; the user
    /// rides in the reserve request, not the open; a refused push is reported as refused, never judged by the local
    /// file; a pull that wrote no file is a failure.
    /// </remarks>
    public sealed class ProgramSyncAgent : ISyncTransferAgent
    {
        private readonly IXmsgKernel _kernel;
        private readonly FaProgramTransfer.LetterSender _letters;
        private readonly IReadOnlyDictionary<string, ushort> _passwords;
        private FaProgramTransfer? _running;
        private bool _pushing;
        private string _localPath = string.Empty;

        /// <summary>
        /// Initializes a new instance of the <see cref="ProgramSyncAgent"/> class.
        /// </summary>
        /// <param name="kernel">
        /// The XMSG calls, carried to the node.
        /// </param>
        /// <param name="letters">
        /// Sends the connect letters.
        /// </param>
        /// <param name="passwords">
        /// The folded SINTRAN password per user (upper case). A user missing from it goes with no password, which is
        /// right for the users without one and gives an honest WRONG PASSWORD for the rest (LiveSyncTransferAgent).
        /// </param>
        /// <exception cref="ArgumentNullException">
        /// Thrown when an argument is null.
        /// </exception>
        public ProgramSyncAgent(IXmsgKernel kernel, FaProgramTransfer.LetterSender letters, IReadOnlyDictionary<string, ushort> passwords)
        {
            _kernel = kernel ?? throw new ArgumentNullException(nameof(kernel));
            _letters = letters ?? throw new ArgumentNullException(nameof(letters));
            _passwords = passwords ?? throw new ArgumentNullException(nameof(passwords));
            Timeout = TimeSpan.FromSeconds(240);
        }

        /// <summary>
        /// Gets or sets where progress and failure lines go; null drops them.
        /// </summary>
        public FaProgramTransfer.LogLine? Log { get; set; }

        /// <summary>
        /// Gets or sets how long one transfer may take.
        /// </summary>
        public TimeSpan Timeout { get; set; }

        /// <inheritdoc/>
        /// <remarks>
        /// Ready whenever no transfer runs. The old agent also waited for the link to learn the machine; here the node
        /// owns the link, and a machine it does not know yet answers the connect letter with XRUNN, which the
        /// transfer waits out within its timeout.
        /// </remarks>
        public bool Ready
        {
            get { return _running == null; }
        }

        /// <inheritdoc/>
        public bool Begin(SyncTransferRequest request)
        {
            if (request == null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            if (_running != null)
            {
                return false;
            }

            // The plan names the file as a person types it, D100(SYSTEM)."NAME:TYPE"; the open carries only the name,
            // and the user goes back into the reserve request. Both were lost once each: MEASURED 2026-08-11 the
            // addressed form was refused as 27 characters, and until 2026-08-24 every push landed in SYSTEM
            // (LiveSyncTransferAgent.Begin).
            string user = SyncFolderMap.ToUser(request.FileSpec);
            FaTarget target = new FaTarget(request.Machine, user.Length > 0 ? user : "SYSTEM", SyncFolderMap.ToWireName(request.FileSpec));
            ushort word;
            if (_passwords.TryGetValue(target.User, out word))
            {
                target.PasswordWord = word;
            }

            _localPath = request.LocalPath;
            _pushing = request.IsPush;
            if (request.IsPush)
            {
                byte[] content;
                try
                {
                    content = File.ReadAllBytes(request.LocalPath);
                }
                catch (IOException)
                {
                    // Something still has it open; refusing the start leaves the ledger alone and the next pass takes it.
                    return false;
                }
                catch (UnauthorizedAccessException)
                {
                    return false;
                }

                _running = new FaPushTransfer(_kernel, _letters, target, content, request.Kind == SyncActionKind.Create);
            }
            else
            {
                _running = new FaPullTransfer(_kernel, _letters, target, request.LocalPath);
            }

            _running.Log = Log;
            _running.Timeout = Timeout;
            return true;
        }

        /// <inheritdoc/>
        /// <remarks>
        /// Each poll moves the running transfer on by one step.
        /// </remarks>
        public bool Poll(out SyncTransferResult? result)
        {
            result = null;
            if (_running == null)
            {
                return false;
            }

            _running.Step(DateTime.UtcNow);
            if (!_running.Finished)
            {
                return false;
            }

            // ASK THE TRANSFER HOW IT ENDED BEFORE LOOKING AT THE FILE. A push judged by the local file is always
            // fine; MEASURED 2026-08-18 a push refused with SINTRAN error 39 was recorded as carried and never sent
            // again (LiveSyncTransferAgent.Poll).
            string failure = _running.Failure;
            int error = _running.SintranError;
            _running = null;
            if (failure.Length > 0)
            {
                result = SyncTransferResult.Refused(failure, error);
                return true;
            }

            result = Outcome();
            return true;
        }

        /// <summary>
        /// Gets a value indicating whether a transfer is running.
        /// </summary>
        public bool Busy
        {
            get { return _running != null; }
        }

        /// <summary>
        /// Works out how a finished transfer ended from the FILE: its hash, measured (LiveSyncTransferAgent.Outcome).
        /// </summary>
        private SyncTransferResult Outcome()
        {
            if (!_pushing && !File.Exists(_localPath))
            {
                return SyncTransferResult.Failed("the transfer ended but no file was written to " + _localPath);
            }

            byte[]? hash = LocalFolderScanner.TryHash(_localPath);
            if (hash == null)
            {
                return SyncTransferResult.Failed("could not read " + _localPath + " back to record what was carried");
            }

            long length;
            try
            {
                length = new FileInfo(_localPath).Length;
            }
            catch (IOException)
            {
                length = 0;
            }

            return SyncTransferResult.Ok(hash, length);
        }
    }
}
