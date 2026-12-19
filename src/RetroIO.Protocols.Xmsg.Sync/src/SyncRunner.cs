//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;

namespace RetroIO.Protocols.Xmsg.Sync
{
    /// <summary>
    /// Carries out a plan: holds the queue, runs one transfer at a time through an
    /// <see cref="ISyncTransferAgent"/>, and records what actually completed in the ledger.
    /// </summary>
    /// <remarks>
    /// <para>This is the half that DOES; <see cref="SyncPlanner"/> is the half that DECIDES</para>
    /// <para>
    /// The planner never opens a file or sends a frame. This class never decides whether a file
    /// ought to move - it is handed actions and carries them out. Keeping the two apart is what
    /// makes both testable, and it is the reason a wrong decision and a failed transfer are
    /// diagnosed in different places instead of in one tangle.
    /// </para>
    /// <para><b>The ledger is written ONLY when a transfer really finished</b></para>
    /// <para>
    /// The ledger's whole job is to answer "have we already carried this exact content". Recording
    /// a transfer that failed would answer YES for bytes the machine never received, and the file
    /// would then be skipped for ever - a silent, permanent hole that no later pass would repair.
    /// So <see cref="SyncLedger.RecordTransfer"/> is called from exactly one place: after an
    /// outcome that says it succeeded.
    /// </para>
    /// <para><b>A failure does not stop the queue</b></para>
    /// <para>
    /// One refused name must not strand the twenty files behind it. Failures are counted and
    /// reported and the queue moves on. What a failure DOES do is leave the ledger untouched, so
    /// the next pass plans that file again - retrying is a consequence of honest bookkeeping
    /// rather than a mechanism of its own.
    /// </para>
    /// <para><b>Nothing here blocks</b></para>
    /// <para>
    /// <see cref="Pump(DateTime)"/> is called from the node's loop tick, which also serves the file server
    /// answering the machine at the other end. Waiting here would stop answering it, and a peer
    /// that is not answered times out the conversation.
    /// </para>
    /// </remarks>
    public sealed class SyncRunner
    {
        private readonly ISyncTransferAgent _agent;
        private readonly SyncLedger _ledger;
        private readonly Queue<SyncTransferRequest> _queue;

        private SyncTransferRequest? _running;

        // Paths already queued or being carried. WHY THIS EXISTS: the ledger is written only when
        // a transfer SUCCEEDS, so between a file being queued and that transfer finishing there is
        // nothing to stop the next pass queueing it again. MEASURED 2026-08-11 against D100: one
        // dropped file was queued on every scan - "1 waiting", "2 waiting", "3 waiting" - and would
        // have been carried once per scan had the link been up. The pass cannot answer this itself:
        // only the queue knows what is in the queue.
        private readonly HashSet<string> _inFlight;

        // The content each queued push had when the pass queued it, by path, so a refusal can be
        // tied to the content that was refused. Filled only by the Enqueue that is given hashes.
        private readonly Dictionary<string, byte[]> _queuedContent;

        // Creates the machine refused for good, by path, with the content that was refused and the
        // error. Such a file is not offered again until its content changes or the sync restarts
        // (this table lives only as long as the runner). Ronny, 2026-12-13.
        private readonly Dictionary<string, WaitingCreate> _waitingForChange;

        // Fetches the machine refused for good, by path. A fetch has no content on this side to watch, and the
        // machine's listing gives only a name and a type, so nothing can show the file changed: such a fetch is not
        // tried again until the sync restarts (this set lives only as long as the runner). Ronny, 2026-12-19.
        private readonly HashSet<string> _pullsWaiting;

        // Creates the machine refused for good that are waiting out a back-off before the next try.
        // Ronny, 2026-12-14: three more tries, 5 s, 10 s and 20 s apart, before the file waits for a
        // change. The path stays in _inFlight meanwhile, so a pass does not queue it a second time.
        private readonly List<RetryWait> _retryWaits;

        // How many of the three retries each refused path has used so far.
        private readonly Dictionary<string, int> _retriesUsed;

        /// <summary>
        /// The waits before the first, second and third retry of a create the machine refused for good.
        /// </summary>
        /// <remarks>
        /// Chosen 2026-12-14 on Ronny's decision (three retries, a simple growing wait): 5 s, 10 s, 20 s.
        /// </remarks>
        private static readonly TimeSpan[] RetryBackOff = new TimeSpan[]
        {
            TimeSpan.FromSeconds(5),
            TimeSpan.FromSeconds(10),
            TimeSpan.FromSeconds(20),
        };

        /// <summary>
        /// Creates a runner.
        /// </summary>
        /// <param name="agent">
        /// The thing that actually moves bytes.
        /// </param>
        /// <param name="ledger">
        /// What has been carried before. Written here, because this is where a transfer completes.
        /// </param>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="agent"/> or <paramref name="ledger"/> is null.
        /// </exception>
        public SyncRunner(ISyncTransferAgent agent, SyncLedger ledger)
        {
            _agent = agent ?? throw new ArgumentNullException(nameof(agent));
            _ledger = ledger ?? throw new ArgumentNullException(nameof(ledger));
            _queue = new Queue<SyncTransferRequest>();

            // Paths are compared the way the file system compares them.
            _inFlight = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            _queuedContent = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            _waitingForChange = new Dictionary<string, WaitingCreate>(StringComparer.OrdinalIgnoreCase);
            _pullsWaiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            _retryWaits = new List<RetryWait>();
            _retriesUsed = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Gets how many refused creates wait out a back-off before their next try.
        /// </summary>
        public int WaitingToRetry
        {
            get { return _retryWaits.Count; }
        }

        /// <summary>
        /// Raised with a line worth showing a person. Never null-checked at the call site.
        /// </summary>
        public Action<string>? Log { get; set; }

        /// <summary>
        /// Gets how many transfers are waiting, not counting one already running.
        /// </summary>
        public int Queued
        {
            get { return _queue.Count; }
        }

        /// <summary>
        /// Gets whether a transfer is running right now.
        /// </summary>
        public bool Busy
        {
            get { return _running != null; }
        }

        /// <summary>
        /// Gets how many transfers have completed successfully.
        /// </summary>
        public int Completed { get; private set; }

        /// <summary>
        /// Gets how many transfers have failed.
        /// </summary>
        public int Failed { get; private set; }

        /// <summary>
        /// SINTRAN's "File already exists" - 62 decimal, 076 octal.
        /// </summary>
        /// <remarks>
        /// Named here rather than written as a bare 62 at the point of use, because a number in a
        /// comparison is where a reader stops and has to go looking. VERIFIED 2026-08-18 against
        /// D100: a create of a file that was already there came back with it.
        /// </remarks>
        private const int SintranFileAlreadyExists = 62;

        /// <summary>
        /// SINTRAN's "Attempt to create too many files" - 63 decimal, 077 octal.
        /// </summary>
        /// <remarks>
        /// MEASURED 2026-12-12 on a private D100 copy: user SYSTEM held its 256 files (USER-STATISTICS:
        /// MAXIMUM NUMBER OF FILES 256), and every create of a new file was refused with it, about every
        /// 5 s for 10 minutes. The name is from the SINTRAN III Monitor Calls table of file system errors
        /// (ND-860228-2).
        /// </remarks>
        private const int SintranTooManyFiles = 63;

        /// <summary>
        /// SINTRAN's "Not read access" - 73 decimal, 0111 octal.
        /// </summary>
        /// <remarks>
        /// MEASURED 2026-12-18 on a private D100 copy: a read through <c>*FA-SERVER</c> of a file with access N,N,RWACD
        /// was refused with it on 4 tries of 4.
        /// </remarks>
        private const int SintranNotReadAccess = 73;

        /// <summary>
        /// SINTRAN's "Not read and write access" - 75 decimal, 0113 octal.
        /// </summary>
        /// <remarks>
        /// MEASURED 2026-12-18 on a private D100 copy: a replace through <c>*FA-SERVER</c> of a file with access
        /// N,N,RWACD was refused with it on 4 tries of 4.
        /// </remarks>
        private const int SintranNotReadAndWriteAccess = 75;

        /// <summary>
        /// SINTRAN's "Transfer error" - 97 decimal, 0141 octal.
        /// </summary>
        /// <remarks>
        /// MEASURED 2026-12-18 on a private D100 copy: a create through <c>*FA-SERVER</c> on a pack remounted read-only
        /// was refused with it on 4 tries of 4.
        /// </remarks>
        private const int SintranTransferError = 97;

        /// <summary>
        /// Gets how many files wait for a change after a create the machine refused for good.
        /// </summary>
        public int WaitingForChange
        {
            get { return _waitingForChange.Count + _pullsWaiting.Count; }
        }

        /// <summary>
        /// Says whether a file waits for a change after a create the machine refused for good, and
        /// lets it go again when its content is no longer the content that was refused.
        /// </summary>
        /// <param name="path">
        /// The file on this side.
        /// </param>
        /// <param name="hash">
        /// The file's content hash now.
        /// </param>
        /// <returns>
        /// True when the file must not be offered: its content is the one refused.
        /// </returns>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="path"/> or <paramref name="hash"/> is null.
        /// </exception>
        public bool IsWaitingForChange(string path, byte[] hash)
        {
            if (path == null) { throw new ArgumentNullException(nameof(path)); }
            if (hash == null) { throw new ArgumentNullException(nameof(hash)); }

            if (!_waitingForChange.TryGetValue(path, out WaitingCreate? waiting))
            {
                return false;
            }

            if (waiting.Content.AsSpan().SequenceEqual(hash))
            {
                return true;
            }

            _waitingForChange.Remove(path);
            Log?.Invoke($"[sync] {path} has changed since the machine refused it with SINTRAN error {waiting.Error}; sending it again.");
            return false;
        }

        /// <summary>
        /// Says whether a refused transfer is refused for good: sending the same request again cannot
        /// change the answer until something changes.
        /// </summary>
        /// <param name="kind">
        /// What was being carried.
        /// </param>
        /// <param name="sintranError">
        /// The SINTRAN error number the machine sent.
        /// </param>
        /// <param name="name">
        /// Receives the error's name for the warning, or an empty string.
        /// </param>
        /// <returns>
        /// True when the refusal is for good.
        /// </returns>
        /// <remarks>
        /// Each pair is one measured on a D100 copy to repeat on every try:
        ///  - a create refused with 63, too many files (2026-12-12), and with 97, a write-protected pack (2026-12-18).
        ///  - an overwrite refused with 75, no read and write access (2026-12-18).
        ///  - a fetch refused with 73, no read access (2026-12-18).
        /// 63 since Ronny's decision of 2026-12-13; 97, 75 and 73 since his decision of 2026-12-19. NOT in the set,
        /// because not measured repeating: 56 (not directory access), and 97 on an overwrite.
        /// </remarks>
        private static bool IsRefusedForGood(SyncActionKind kind, int sintranError, out string name)
        {
            if (kind == SyncActionKind.Create && sintranError == SintranTooManyFiles)
            {
                name = "Attempt to create too many files";
                return true;
            }

            if (kind == SyncActionKind.Create && sintranError == SintranTransferError)
            {
                name = "Transfer error";
                return true;
            }

            if (kind == SyncActionKind.Overwrite && sintranError == SintranNotReadAndWriteAccess)
            {
                name = "Not read and write access";
                return true;
            }

            if (kind == SyncActionKind.Pull && sintranError == SintranNotReadAccess)
            {
                name = "Not read access";
                return true;
            }

            name = string.Empty;
            return false;
        }

        /// <summary>
        /// Adds the transferable parts of a plan to the queue, with the content each file has now, so a
        /// create the machine refuses for good can wait for that content to change.
        /// </summary>
        /// <param name="actions">
        /// The planner's output for one mapping.
        /// </param>
        /// <param name="machine">
        /// The machine the mapping addresses.
        /// </param>
        /// <param name="contentByPath">
        /// The content hash of each local file, by path.
        /// </param>
        /// <returns>
        /// How many actions were queued.
        /// </returns>
        /// <exception cref="ArgumentNullException">
        /// Thrown when any argument is null.
        /// </exception>
        public int Enqueue(IReadOnlyList<SyncAction> actions, string machine, IReadOnlyDictionary<string, byte[]> contentByPath)
        {
            if (contentByPath == null) { throw new ArgumentNullException(nameof(contentByPath)); }

            int added = Enqueue(actions, machine);
            for (int i = 0; i < actions.Count; i++)
            {
                SyncAction action = actions[i];
                if ((action.Kind == SyncActionKind.Create || action.Kind == SyncActionKind.Overwrite)
                    && _inFlight.Contains(action.LocalPath)
                    && contentByPath.TryGetValue(action.LocalPath, out byte[]? hash))
                {
                    _queuedContent[action.LocalPath] = hash;
                }
            }

            return added;
        }

        /// <summary>
        /// Adds the transferable parts of a plan to the queue.
        /// </summary>
        /// <param name="actions">
        /// The planner's output for one mapping.
        /// </param>
        /// <param name="machine">
        /// The machine the mapping addresses.
        /// </param>
        /// <returns>
        /// How many actions were queued.
        /// </returns>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="actions"/> or <paramref name="machine"/> is null.
        /// </exception>
        /// <remarks>
        /// <para>
        /// <see cref="SyncActionKind.Skip"/> is reported and NOT queued - a skip is a decision that
        /// something will not be carried, and the person needs to see it rather than have it
        /// silently vanish between the two halves.
        /// </para>
        /// <para>
        /// <see cref="SyncActionKind.DeleteRemote"/> is reported and not queued either, for a
        /// different and blunter reason: whether the file-access delete works at all has never
        /// been proven against a real machine. Queuing it would mean pretending it had. When it is
        /// proven it becomes an ordinary case here.
        /// </para>
        /// </remarks>
        public int Enqueue(IReadOnlyList<SyncAction> actions, string machine)
        {
            if (actions == null) { throw new ArgumentNullException(nameof(actions)); }
            if (machine == null) { throw new ArgumentNullException(nameof(machine)); }

            int added = 0;
            for (int i = 0; i < actions.Count; i++)
            {
                SyncAction action = actions[i];

                switch (action.Kind)
                {
                    case SyncActionKind.Create:
                    case SyncActionKind.Overwrite:
                    case SyncActionKind.Pull:
                        // Already waiting or already going out: the next pass will see it again
                        // anyway if it still needs carrying, because a transfer only reaches the
                        // ledger once it has actually finished.
                        // A fetch the machine refused for good is not tried again until the sync restarts.
                        if (action.Kind == SyncActionKind.Pull && _pullsWaiting.Contains(action.LocalPath))
                        {
                            break;
                        }

                        if (!_inFlight.Add(action.LocalPath))
                        {
                            break;
                        }

                        _queue.Enqueue(new SyncTransferRequest(
                            action.Kind, action.LocalPath, action.FileSpec, machine));
                        added++;
                        break;

                    case SyncActionKind.Skip:
                        Log?.Invoke($"[sync] skipping {action.FileSpec}: {action.Reason}");
                        break;

                    case SyncActionKind.DeleteRemote:
                        // Deliberately not carried out - see the remarks. Saying so is the point.
                        Log?.Invoke(
                            $"[sync] {action.FileSpec} would be DELETED on {machine}, and this"
                            + " daemon does not delete: the file-access delete has never been"
                            + " proven against a real machine. Remove it by hand if that is what"
                            + " you want.");
                        break;

                    default:
                        // None, and anything added later that this does not yet understand.
                        break;
                }
            }

            return added;
        }

        /// <summary>
        /// Moves the queue along by one step. Call once per loop tick.
        /// </summary>
        /// <remarks>
        /// Starts a transfer when the agent is free and ready, and finishes one when the agent
        /// says it is over. Never both in the same tick: a transfer that completed leaves the
        /// agent to settle before the next one takes its session port and its place in the
        /// datagram sequence.
        /// </remarks>
        public void Pump()
        {
            Pump(DateTime.UtcNow);
        }

        /// <summary>
        /// Moves the queue along by one step at the given time. Call once per loop tick.
        /// </summary>
        /// <param name="nowUtc">
        /// The time now. A refused create waiting out its back-off goes back in the queue once this
        /// reaches its retry time.
        /// </param>
        public void Pump(DateTime nowUtc)
        {
            // Retries whose back-off is over go back in the queue. Backwards, so removing is safe.
            for (int i = _retryWaits.Count - 1; i >= 0; i--)
            {
                RetryWait wait = _retryWaits[i];
                if (nowUtc >= wait.DueUtc)
                {
                    _retryWaits.RemoveAt(i);
                    if (wait.Content != null)
                    {
                        _queuedContent[wait.Request.LocalPath] = wait.Content;
                    }

                    _queue.Enqueue(wait.Request);
                }
            }

            // Something running: the only question is whether it is over.
            if (_running != null)
            {
                SyncTransferResult? result;
                if (!_agent.Poll(out result) || result == null)
                {
                    return;
                }

                Finish(_running, result, nowUtc);
                _running = null;
                return;
            }

            if (_queue.Count == 0 || !_agent.Ready)
            {
                return;
            }

            SyncTransferRequest next = _queue.Dequeue();
            if (!_agent.Begin(next))
            {
                _inFlight.Remove(next.LocalPath);
                // Refused outright. Counted as a failure so the pass reports honestly, and the
                // ledger is left alone so the next pass tries again.
                Failed++;
                Log?.Invoke($"[sync] could not start {Describe(next)}");
                return;
            }

            _running = next;
            Log?.Invoke($"[sync] {Describe(next)} started");
        }

        /// <summary>
        /// Records an outcome and reports it.
        /// </summary>
        /// <param name="request">
        /// What was being carried.
        /// </param>
        /// <param name="result">
        /// How it ended.
        /// </param>
        /// <param name="nowUtc">
        /// The time now, from which a retry's back-off is counted.
        /// </param>
        private void Finish(SyncTransferRequest request, SyncTransferResult result, DateTime nowUtc)
        {
            _inFlight.Remove(request.LocalPath);
            byte[]? content;
            if (_queuedContent.TryGetValue(request.LocalPath, out content))
            {
                _queuedContent.Remove(request.LocalPath);
            }

            // The retry count belongs to one run of refusals; any other outcome ends that run.
            int retriesUsed;
            if (!_retriesUsed.TryGetValue(request.LocalPath, out retriesUsed))
            {
                retriesUsed = 0;
            }

            _retriesUsed.Remove(request.LocalPath);

            if (!result.Succeeded)
            {
                // "FILE ALREADY EXISTS" IS AN ANSWER, NOT A FAULT.
                //
                // The plan said CREATE because nothing knew the file was on the machine. The machine
                // has now said it is - SINTRAN error 62, 076 octal - which is exactly the fact the
                // planner was missing. Remember it, and the next pass plans an OVERWRITE and the
                // file goes across.
                //
                // Without this the daemon retried the same doomed create for ever, once a pass. And
                // before the refusal was read at all, this was recorded as a SUCCESS and the file
                // was silently never sent again - so this one number has now been wrong in both
                // directions.
                //
                // Not counted as a failure, because nothing has failed yet: the transfer is going to
                // be re-planned and re-run. Counting it would make a healthy first pass look broken.
                if (result.SintranError == SintranFileAlreadyExists && request.IsPush)
                {
                    _ledger.RecordRemoteExistence(request.LocalPath);
                    Log?.Invoke(
                        $"[sync] {Describe(request)}: the file is already on the machine -"
                        + " noting that and replacing it on the next pass.");
                    return;
                }

                Failed++;
                Log?.Invoke($"[sync] FAILED {Describe(request)}: {result.Reason}");

                // A transfer refused for good is not sent again until the file changes on this side or the sync
                // restarts (Ronny, 2026-12-13 for a create refused with 63; 2026-12-19 for 97, and for overwrites and
                // fetches). Before, it was sent again every pass for ever: MEASURED 2026-12-12, 88 tries in 7 minutes. A
                // push only when the content that was refused is known; without it the file is tried again as before.
                bool isPull = request.Kind == SyncActionKind.Pull;
                if ((isPull || content != null)
                    && IsRefusedForGood(request.Kind, result.SintranError, out string errorName))
                {
                    // First three more tries, 5 s, 10 s and 20 s apart (Ronny, 2026-12-14): the machine
                    // may have made room meanwhile. The path stays in flight so no pass queues it too.
                    if (retriesUsed < RetryBackOff.Length)
                    {
                        TimeSpan wait = RetryBackOff[retriesUsed];
                        retriesUsed++;
                        _retriesUsed[request.LocalPath] = retriesUsed;
                        _inFlight.Add(request.LocalPath);
                        _retryWaits.Add(new RetryWait(request, content, nowUtc + wait));
                        Log?.Invoke(
                            $"[sync] {request.LocalPath} was refused with SINTRAN error {result.SintranError}"
                            + $" ({errorName}); retry {retriesUsed} of {RetryBackOff.Length} in"
                            + $" {wait.TotalSeconds:F0} s.");
                        return;
                    }

                    string until;
                    if (isPull)
                    {
                        _pullsWaiting.Add(request.LocalPath);
                        until = "until the sync restarts (the machine's listing cannot show that the file changed).";
                    }
                    else
                    {
                        _waitingForChange[request.LocalPath] = new WaitingCreate(content!, result.SintranError);
                        until = "until the file changes on this side or the sync restarts.";
                    }

                    Log?.Invoke(
                        $"[sync] WARNING: {request.LocalPath} ({request.FileSpec} on {request.Machine}) was refused"
                        + $" with SINTRAN error {result.SintranError} ({errorName}) on the first try and on"
                        + $" {RetryBackOff.Length} retries; it is not sent again "
                        + until);
                }

                return;
            }

            Completed++;

            // The ledger remembers the CONTENT, so a file that comes back unchanged is not carried
            // again, and our own push arriving back as a listing is not mistaken for an edit.
            SyncDirection direction = request.IsPush ? SyncDirection.ToMachine : SyncDirection.FromMachine;
            _ledger.RecordTransfer(request.LocalPath, result.Hash, direction);

            Log?.Invoke($"[sync] {Describe(request)} done, {result.ByteCount} byte(s)");
        }

        /// <summary>
        /// Describes a request in one readable phrase.
        /// </summary>
        /// <param name="request">
        /// The request.
        /// </param>
        /// <returns>
        /// The description.
        /// </returns>
        private static string Describe(SyncTransferRequest request)
        {
            if (request.Kind == SyncActionKind.Pull)
            {
                return $"pull {request.FileSpec} from {request.Machine} -> {request.LocalPath}";
            }

            string verb = request.Kind == SyncActionKind.Create ? "create" : "overwrite";
            return $"{verb} {request.FileSpec} on {request.Machine} <- {request.LocalPath}";
        }

        /// <summary>
        /// A create the machine refused for good: the content refused and the error.
        /// </summary>
        private sealed class WaitingCreate
        {
            public WaitingCreate(byte[] content, int error)
            {
                Content = content;
                Error = error;
            }

            public byte[] Content { get; }

            public int Error { get; }
        }

        /// <summary>
        /// A refused create waiting out its back-off: the request, its content and when to try again.
        /// </summary>
        private sealed class RetryWait
        {
            public RetryWait(SyncTransferRequest request, byte[]? content, DateTime dueUtc)
            {
                Request = request;
                Content = content;
                DueUtc = dueUtc;
            }

            public SyncTransferRequest Request { get; }

            public byte[]? Content { get; }

            public DateTime DueUtc { get; }
        }
    }
}
