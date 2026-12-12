//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using RetroIO.Protocols.Xmsg.Fa;
using RetroIO.Protocols.Xmsg.ListNames;
using RetroIO.Protocols.Xmsg.Node.Services;

namespace RetroIO.Protocols.Xmsg.Hosting.FileSources
{
    /// <summary>
    /// One piece of client work on a <see cref="CosmosLink"/>. Every method but
    /// <see cref="Cancel"/> runs on the link's own thread.
    /// </summary>
    internal interface ICosmosJob
    {
        /// <summary>
        /// Gets a task that ends when the job has.
        /// </summary>
        Task Completion { get; }

        /// <summary>
        /// Gets a value indicating whether the job has ended and the link may start the next.
        /// </summary>
        bool IsFinished { get; }

        /// <summary>
        /// Gets the job's own port, zero until it has one.
        /// </summary>
        ushort Port { get; }

        /// <summary>
        /// Takes a received frame; a job ignores frames that are not its own.
        /// </summary>
        /// <param name="frame">
        /// The frame.
        /// </param>
        void OnFrame(XmsgFrame frame);

        /// <summary>
        /// Takes one step: sends what is due.
        /// </summary>
        /// <param name="link">
        /// The link.
        /// </param>
        void Tick(CosmosLink link);

        /// <summary>
        /// Ends the job with an exception thrown while it ran.
        /// </summary>
        /// <param name="error">
        /// The exception.
        /// </param>
        void Fail(Exception error);

        /// <summary>
        /// Ends the job because the caller stopped waiting or the link closed. Safe from any thread.
        /// </summary>
        void Cancel();
    }

    /// <summary>
    /// The calls a file-access driver offers, the same on <c>FaReadDriver</c>,
    /// <c>FaWriteDriver</c> and <c>FaCommandDriver</c>, so one job runs any of them.
    /// </summary>
    internal sealed class FaDriverCalls
    {
        public required Func<FaClientAction> NextAction { get; init; }

        public required Func<IXmsgServerTransport, IReadOnlyList<XmsgFrame>> BuildNext { get; init; }

        public required Action<XmsgFrame> OnFrame { get; init; }

        public required Func<string> Failure { get; init; }

        public required Func<bool> Done { get; init; }

        public required Func<bool> ReleasePending { get; init; }

        public required Func<ushort> OurPort { get; init; }

        public required Action<string> Abandon { get; init; }

        public required Action<string> GiveUp { get; init; }

        /// <summary>
        /// Gets the call that says whether a file being written is open on the machine.
        /// </summary>
        public required Func<bool> FileOpen { get; init; }

        /// <summary>
        /// Gets the call that closes a file being written, or returns false when none is open.
        /// </summary>
        public required Func<bool> CloseOpenFile { get; init; }
    }

    /// <summary>
    /// Runs one file-access conversation to its end, with the connect-letter retry the file pull
    /// and push have.
    /// </summary>
    /// <remarks>
    /// <para><b>The connect letter is sent again when nothing answers</b></para>
    /// <para>
    /// Same values and the same reason as <c>FaPullRun</c>: a letter can be lost when the machine
    /// resets its sequence at the moment it arrives, and a letter sent once turns that into a hang.
    /// Once the server has answered anything, nothing is repeated.
    /// </para>
    /// <para><b>A limit on silence, never on the transfer</b></para>
    /// <para>
    /// A conversation that has not moved forward for <see cref="SilenceLimit"/> is abandoned, so a
    /// caller is never left waiting on a machine that has stopped. However long a listing or a
    /// copy takes, it goes on while it moves. Until 2026-12-02 the time counted from the start of
    /// the conversation, and a listing D100 was still answering was cut off at 120 s.
    /// </para>
    /// <para>
    /// Moving forward means the driver had something to send: a request, or the answer to a
    /// message it took. A repeat of a message already answered makes it send nothing.
    /// </para>
    /// </remarks>
    internal sealed class FaJob : ICosmosJob
    {
        /// <summary>
        /// The longest a conversation may stand still.
        /// </summary>
        public static readonly TimeSpan SilenceLimit = TimeSpan.FromSeconds(120);

        private static readonly TimeSpan ConnectRetryAfter = TimeSpan.FromSeconds(5);
        private const int MaxConnectAttempts = 4;

        private readonly FaDriverCalls _driver;
        private readonly string _what;
        private readonly TaskCompletionSource<bool> _done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Func<DateTime> _utcNow;
        private DateTime _lastProgress;
        private byte[][]? _connectFrames;
        private DateTime _connectSentUtc;
        private int _connectAttempts;
        private bool _peerAnswered;
        private volatile bool _cancelled;
        private bool _cancelTaken;
        private bool _finished;

        public FaJob(FaDriverCalls driver, string what, Func<DateTime>? utcNow = null)
        {
            _utcNow = utcNow ?? (() => DateTime.UtcNow);
            _driver = driver;
            _what = what;
        }

        public Task Completion => _done.Task;

        public bool IsFinished => _finished;

        public ushort Port => _driver.OurPort();

        public void OnFrame(XmsgFrame frame)
        {
            if (_finished)
            {
                return;
            }

            if (_connectFrames != null && frame.SubHeader != null && frame.SubHeader.DestinationPort == _driver.OurPort())
            {
                _peerAnswered = true;

                // XROUT HANDS A LETTER IT CANNOT DELIVER BACK, with its status written over the
                // service byte. Measured on D100 2026-12-01 right after its XMSG restarted:
                // "*FA-SERVER" was not registered yet, the letter came back with XRUNN (2), and
                // because no driver reads anything but the 07D2 confirmation the write sat out its
                // whole 120 s ceiling. It is a final answer, so the job ends here with the reason.
                XroutError status;
                if (IsReturnedLetter(frame, out status))
                {
                    _driver.Abandon(
                        "the machine's XROUT returned our connect letter with status " + XmsgCodeText.Explain(status)
                        + (status == XroutError.XRUNN ? " - *FA-SERVER is not registered there; is COSMOS file access running?"
                            : status == XroutError.XRBUS ? " - every seat of the file server is in use; try again when one is free."
                            : "."));
                }
            }

            // THE SERVER CAN END THE CONVERSATION ITSELF. Measured on D100 2026-12-01, once in
            // eleven listings: after our 241st walk request it sent its short acknowledgement and
            // then, in place of the entry, "0788 0002 0068 8000 002C" - the 078x "finished" family
            // that a CLIENT normally sends at the end, here from the server, with 0x002C where a
            // normal end carries 0000. What 0x002C means is NOT known. The link was healthy to the
            // end; we acknowledged the message and then waited out the whole 120 s ceiling because
            // no driver reads a finished message coming from the server. It is final, so the job
            // ends here with the bytes in the reason. Nothing is sent back: what a real client
            // answers to this has never been captured, so we do not invent an answer.
            if (frame.SubHeader != null && frame.SubHeader.DestinationPort == _driver.OurPort())
            {
                byte[] body = frame.GetBodyBytes();
                if (body.Length >= 10 && ((FaMessageType)NdEndian.GetBe16(body, 0)).IsSessionFinished())
                {
                    _driver.Abandon(
                        "the file server ended the conversation itself with message 0x"
                        + NdEndian.GetBe16(body, 0).ToString("X4") + ", last word 0x"
                        + NdEndian.GetBe16(body, 8).ToString("X4") + " (what this code means has not been found out yet): "
                        + Convert.ToHexString(body));
                }
            }

            _driver.OnFrame(frame);
        }

        /// <summary>
        /// Records the frames that carried the connect letter, so it can be sent again and so a
        /// returned copy of it can be recognised.
        /// </summary>
        /// <param name="sent">
        /// The whole datagrams, as they went to the transport.
        /// </param>
        internal void NoteConnectLetterSent(byte[][] sent)
        {
            _connectFrames = sent;
            _connectSentUtc = DateTime.UtcNow;
            _connectAttempts = 1;
        }

        private bool IsReturnedLetter(XmsgFrame frame, out XroutError status)
        {
            status = XroutError.XRSOK;
            if (_connectFrames == null || _connectFrames.Length == 0)
            {
                return false;
            }

            XmsgFrame letter = XmsgFrame.Parse(_connectFrames[0]);
            return FaConnectLetter.TryReadReturnedStatus(letter.GetBodyBytes(), frame.GetBodyBytes(), out status);
        }

        public void Tick(CosmosLink link)
        {
            if (_finished)
            {
                return;
            }

            if (_lastProgress == default)
            {
                NoteProgress();
                link.Write("[cosmos] " + _what);
            }

            if (_cancelled && !_cancelTaken)
            {
                TakeCancel();
            }

            AbandonWhenSilent();

            RetryConnectLetter(link);

            IReadOnlyList<XmsgFrame> frames = _driver.BuildNext(link.Host.ServerHost);
            if (frames.Count > 0)
            {
                NoteProgress();
                byte[][] sent = new byte[frames.Count][];
                for (int i = 0; i < frames.Count; i++)
                {
                    sent[i] = frames[i].ToArray();
                    link.Write("[tx] " + Convert.ToHexString(sent[i]));
                    link.Host.Transport.Send(new ReadOnlySpan<byte>(sent[i]));
                }

                if (!_peerAnswered && _connectFrames == null)
                {
                    NoteConnectLetterSent(sent);
                }
            }

            // Not finished while the goodbye after a refusal is still owed.
            if (_driver.ReleasePending())
            {
                return;
            }

            string failure = _driver.Failure();
            if (failure.Length > 0)
            {
                Finish(link, failure);
                return;
            }

            if (_driver.Done())
            {
                Finish(link, string.Empty);
            }
        }

        public void Fail(Exception error)
        {
            _finished = true;
            _done.TrySetException(error);
        }

        public void Cancel()
        {
            _cancelled = true;
        }

        private void Finish(CosmosLink link, string failure)
        {
            _finished = true;
            if (failure.Length == 0)
            {
                link.Write("[cosmos] done: " + _what);
                _done.TrySetResult(true);
                return;
            }

            link.Write("[cosmos] FAILED: " + _what + ": " + failure);
            _done.TrySetResult(false);
        }

        /// <summary>
        /// The conversation has started, or has just moved forward.
        /// </summary>
        internal void NoteProgress()
        {
            _lastProgress = _utcNow();
        }

        /// <summary>
        /// Puts the conversation down after the caller stopped waiting.
        /// </summary>
        /// <remarks>
        /// A file being written is closed first, and the conversation goes on until that is done:
        /// left open it can be neither rewritten nor deleted on the machine until its file server
        /// restarts (measured on D100, see FaWriteDriver.AbandonButCloseFile).
        /// </remarks>
        internal void TakeCancel()
        {
            // The close starts between two exchanges. Started while an answer is still on its way,
            // that late answer stops it: "expected the reply to ...". A machine that never answers
            // is ended by the silence limit.
            if (_driver.FileOpen() && _driver.NextAction() != FaClientAction.SendRequest)
            {
                return;
            }

            _cancelTaken = true;
            if (!_driver.CloseOpenFile())
            {
                _driver.GiveUp("the caller stopped waiting.");
            }
        }

        /// <summary>
        /// Abandons the conversation when it has stood still for longer than <see cref="SilenceLimit"/>.
        /// </summary>
        internal void AbandonWhenSilent()
        {
            if (_utcNow() - _lastProgress > SilenceLimit)
            {
                _driver.GiveUp("the conversation did not move forward for " + SilenceLimit.TotalSeconds + " s.");
            }
        }

        private void RetryConnectLetter(CosmosLink link)
        {
            if (_peerAnswered || _connectFrames == null || DateTime.UtcNow - _connectSentUtc < ConnectRetryAfter)
            {
                return;
            }

            if (_connectAttempts >= MaxConnectAttempts)
            {
                _connectFrames = null;
                _driver.Abandon("the file server did not answer any of " + MaxConnectAttempts + " connect letters; check that *FA-SERVER is running on the machine.");
                return;
            }

            _connectAttempts++;
            _connectSentUtc = DateTime.UtcNow;
            for (int i = 0; i < _connectFrames.Length; i++)
            {
                link.Host.Transport.Send(new ReadOnlySpan<byte>(_connectFrames[i]));
            }

            link.Write("[cosmos] no answer to the connect letter - sending it again (attempt " + _connectAttempts + " of " + MaxConnectAttempts + ")");
        }
    }

    /// <summary>
    /// Walks the nearest machine's name table with <see cref="ListNamesClient.Walk"/>, the one
    /// walker RetroIO has, on a worker thread. Each request is handed to the link's thread and
    /// its answer handed back.
    /// </summary>
    internal sealed class ListNamesJob : ICosmosJob, IListNamesExchange
    {
        private static readonly TimeSpan ReplyTimeout = TimeSpan.FromSeconds(10);

        private readonly CosmosLink _link;
        private readonly TaskCompletionSource<bool> _done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly object _gate = new object();
        private readonly SemaphoreSlim _flagsReady = new SemaphoreSlim(0, 1);
        private readonly SemaphoreSlim _replyReady = new SemaphoreSlim(0, 1);
        private ushort _port;
        private bool _flagsWanted;
        private ushort _flags;
        private byte[]? _request;
        private XmsgFrame? _reply;
        private bool _started;
        private volatile bool _finished;
        private Exception? _error;
        private bool _awaiting;
        private bool _returned;

        public ListNamesJob(CosmosLink link)
        {
            _link = link;
        }

        public Task Completion => _done.Task;

        public bool IsFinished => _finished;

        /// <summary>
        /// Gets our port for the walk, from the node.
        /// </summary>
        public ushort Port => _port;

        /// <summary>
        /// Gets whether the last request was handed back undelivered: the peer completed a
        /// reachability exchange while it waited (see <see cref="IListNamesExchange.LastRequestReturned"/>).
        /// </summary>
        public bool LastRequestReturned => _returned;

        public async Task<ListNamesWalkResult> RunWalkAsync(CancellationToken cancellationToken)
        {
            // The walk starts once the link thread has given the job its port.
            await Task.Run(
                async () =>
                {
                    while (!_started && !_finished)
                    {
                        await Task.Delay(10, cancellationToken).ConfigureAwait(false);
                    }
                },
                cancellationToken).ConfigureAwait(false);

            try
            {
                ushort peer = _link.PeerSystem;
                return await Task.Run(
                    () => new ListNamesClient().Walk(this, peer, _link.Config.System, peer, _link.Config.System, _port, ReplyTimeout),
                    cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _finished = true;
                _done.TrySetResult(true);
            }
        }

        // Worker thread: ask the link thread for the next Flags 1, which only it may take.
        public ushort NextFlags1()
        {
            lock (_gate)
            {
                _flagsWanted = true;
            }

            if (!_flagsReady.Wait(ReplyTimeout))
            {
                throw new TimeoutException("The COSMOS link did not hand out a datagram number.");
            }

            if (_error != null)
            {
                throw new InvalidOperationException("The name-table walk failed on the link.", _error);
            }

            return _flags;
        }

        // Worker thread: send through the link thread and wait for the answer to our port.
        public bool TryExchange(byte[] request, TimeSpan timeout, out XmsgFrame? reply)
        {
            lock (_gate)
            {
                _reply = null;
                _returned = false;
                _request = request;
            }

            reply = null;
            if (!_replyReady.Wait(timeout))
            {
                lock (_gate)
                {
                    _request = null;
                    _awaiting = false;
                }

                return false;
            }

            lock (_gate)
            {
                reply = _reply;
            }

            return reply != null;
        }

        public void OnFrame(XmsgFrame frame)
        {
            // The peer's reachability request (19h) while our request waits for its answer: the node
            // answers it with a 13h, which completes an exchange and makes both sides count from 0,
            // so the waiting request is lost and is handed back to the walk undelivered. MEASURED
            // 2026-12-12 on a fresh D100 copy, and what SINTRAN does to its own waiting datagram
            // (IListNamesExchange.LastRequestReturned).
            if (frame.Header.Subtype == SintranPacketSubtype.ReachabilityRequest && frame.Header.SourceNode == _link.PeerSystem)
            {
                lock (_gate)
                {
                    if (!_awaiting || _reply != null)
                    {
                        return;
                    }

                    _awaiting = false;
                    _returned = true;
                }

                _replyReady.Release();
                return;
            }

            if (frame.SubHeader == null || frame.SubHeader.DestinationPort != _port || frame.SubHeader.Xmcsm != XsgniWire.Xmcsm)
            {
                return;
            }

            lock (_gate)
            {
                if (_reply != null)
                {
                    return;
                }

                _awaiting = false;
                _reply = frame;
            }

            _replyReady.Release();
        }

        public void Tick(CosmosLink link)
        {
            if (!_started)
            {
                _port = link.Host.ServerHost.AllocateSessionPort();
                _started = true;
                link.Write("[cosmos] walking the name table of node " + link.PeerSystem + " from port 0x" + _port.ToString("X4"));
            }

            bool give = false;
            byte[]? send = null;
            lock (_gate)
            {
                if (_flagsWanted)
                {
                    _flagsWanted = false;
                    give = true;
                }

                if (_request != null)
                {
                    send = _request;
                    _request = null;
                }
            }

            if (give)
            {
                _flags = link.Host.ServerHost.AllocateOriginatedFlags1(link.PeerSystem);
                _flagsReady.Release();
            }

            if (send != null)
            {
                lock (_gate)
                {
                    _awaiting = true;
                }

                link.Host.Transport.Send(new ReadOnlySpan<byte>(send));
            }
        }

        public void Fail(Exception error)
        {
            _error = error;
            _finished = true;
            if (_flagsWanted)
            {
                _flagsReady.Release();
            }
        }

        public void Cancel()
        {
            _finished = true;
        }
    }
}
