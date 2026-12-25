//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using RetroIO.Protocols.Xmsg.Fa;
using RetroIO.Protocols.Xmsg.Hosting.FileSources;
using RetroIO.Protocols.Xmsg.Servers.Fa;

namespace RetroIO.Protocols.Xmsg.Hosting.Tests
{
    /// <summary>
    /// A measurement job: opens one file-access conversation after another to a real file server,
    /// holds each one open, and stops at the first connect letter that is not confirmed, so the
    /// answer a full server gives is recorded.
    /// </summary>
    /// <remarks>
    /// <para><b>Why it exists</b></para>
    /// BUGS.md, "FaServer full": what a SINTRAN file server sends when every conversation seat is
    /// in use has never been captured, so our own server answers nothing. This job makes that
    /// answer happen on a private D100 copy.
    /// <para><b>How a conversation is held</b></para>
    /// Each conversation is a <see cref="FaCommandDriver"/> for deleting a file that does not
    /// exist. It is stepped until it is connected and its first request is due
    /// (<see cref="FaClientAction.SendRequest"/>), and then left alone, so it keeps its seat. Once
    /// the server has refused one (or stayed silent), every held conversation is stepped to its end:
    /// the delete is refused with NO SUCH FILE and the driver sends its goodbye, which gives the seat
    /// back.
    /// <para><b>What counts as the answer</b></para>
    /// Every frame addressed to the port of the conversation that was not confirmed is kept in
    /// <see cref="RefusalFrames"/>, as hex, in the order it came. No meaning is put on them here.
    /// </remarks>
    internal sealed class HoldManyFaConversationsJob : ICosmosJob
    {
        private static readonly TimeSpan AnswerLimit = TimeSpan.FromSeconds(60);
        private static readonly TimeSpan EndLimit = TimeSpan.FromSeconds(180);

        private readonly Func<FaReadSource> _newEndpoint;
        private readonly int _most;
        private readonly List<FaCommandDriver> _held = new List<FaCommandDriver>();
        private readonly TaskCompletionSource<bool> _done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        private FaCommandDriver? _trying;
        private byte[]? _tryingLetter;
        private DateTime _tryingSince;
        private DateTime _endingSince;
        private bool _ending;
        private bool _finished;
        private volatile bool _cancelled;

        /// <summary>
        /// Initializes a new instance of the <see cref="HoldManyFaConversationsJob"/> class.
        /// </summary>
        /// <param name="newEndpoint">
        /// Makes the server address and user for one more conversation.
        /// </param>
        /// <param name="most">
        /// The most conversations to hold; reaching it ends the measurement without a refusal.
        /// </param>
        public HoldManyFaConversationsJob(Func<FaReadSource> newEndpoint, int most)
        {
            _newEndpoint = newEndpoint;
            _most = most;
        }

        /// <summary>
        /// Gets how many conversations the server confirmed and this job held at once.
        /// </summary>
        public int HeldCount => _held.Count;

        /// <summary>
        /// Gets the frames sent to the conversation that was not confirmed, as hex.
        /// </summary>
        public List<string> RefusalFrames { get; } = new List<string>();

        /// <summary>
        /// Gets what ended the opening: refused, silent, or the limit reached.
        /// </summary>
        public string Outcome { get; private set; } = string.Empty;

        /// <summary>
        /// Gets the XROUT status when the connect letter came back undelivered, otherwise null.
        /// </summary>
        public XroutError? ReturnedStatus { get; private set; }

        /// <summary>
        /// Gets the held conversations that did not end cleanly, with the reason.
        /// </summary>
        public List<string> UncleanEnds { get; } = new List<string>();

        /// <inheritdoc/>
        public Task Completion => _done.Task;

        /// <inheritdoc/>
        public bool IsFinished => _finished;

        /// <inheritdoc/>
        public ushort Port => 0;

        /// <inheritdoc/>
        public void OnFrame(XmsgFrame frame)
        {
            if (_finished || frame.SubHeader == null)
            {
                return;
            }

            ushort port = frame.SubHeader.DestinationPort;
            if (_trying != null && _trying.OurPort == port)
            {
                // Kept before the driver reads it: if this is the refusal, it is the measurement.
                RefusalFrames.Add(Convert.ToHexString(frame.ToArray()));
                XroutError status;
                if (_tryingLetter != null && FaConnectLetter.TryReadReturnedStatus(XmsgFrame.Parse(_tryingLetter).GetBodyBytes(), frame.GetBodyBytes(), out status))
                {
                    ReturnedStatus = status;
                }

                _trying.OnFrame(frame);
                return;
            }

            for (int i = 0; i < _held.Count; i++)
            {
                if (_held[i].OurPort == port)
                {
                    _held[i].OnFrame(frame);
                    return;
                }
            }
        }

        /// <inheritdoc/>
        public void Tick(CosmosLink link)
        {
            if (_finished)
            {
                return;
            }

            if (_cancelled && !_ending)
            {
                Outcome = "cancelled";
                StartEnding();
            }

            if (_ending)
            {
                TickEnding(link);
                return;
            }

            TickOpening(link);
        }

        /// <inheritdoc/>
        public void Fail(Exception error)
        {
            _finished = true;
            _done.TrySetException(error);
        }

        /// <inheritdoc/>
        public void Cancel()
        {
            _cancelled = true;
        }

        private void TickOpening(CosmosLink link)
        {
            if (_trying == null)
            {
                if (_held.Count >= _most)
                {
                    Outcome = "limit of " + _most + " reached, every one confirmed";
                    StartEnding();
                    return;
                }

                _trying = FaCommandDriver.ForDelete(_newEndpoint());
                _tryingLetter = null;
                _tryingSince = DateTime.UtcNow;
                RefusalFrames.Clear();
            }

            FaClientAction next = _trying.NextAction();
            if (next == FaClientAction.SendRequest)
            {
                // Confirmed and owed nothing: hold it and open the next one.
                link.Write("[measure] conversation " + (_held.Count + 1) + " confirmed on port 0x" + _trying.OurPort.ToString("X4"));
                _held.Add(_trying);
                _trying = null;
                return;
            }

            if (next == FaClientAction.Failed || next == FaClientAction.Done)
            {
                Outcome = "refused: " + _trying.Failure;
                link.Write("[measure] conversation " + (_held.Count + 1) + " not confirmed: " + _trying.Failure);
                StartEnding();
                return;
            }

            if (next == FaClientAction.Wait)
            {
                if (DateTime.UtcNow - _tryingSince > AnswerLimit)
                {
                    Outcome = "silent: no confirmation in " + AnswerLimit.TotalSeconds + " s";
                    link.Write("[measure] conversation " + (_held.Count + 1) + " got no confirmation in " + AnswerLimit.TotalSeconds + " s");
                    StartEnding();
                }

                return;
            }

            Send(link, _trying);
        }

        private void StartEnding()
        {
            _ending = true;
            _endingSince = DateTime.UtcNow;
        }

        private void TickEnding(CosmosLink link)
        {
            // The conversation that was not confirmed: its goodbye, if it owes one, goes too.
            if (_trying != null)
            {
                if (_trying.ReleasePending)
                {
                    Send(link, _trying);
                }
            }

            bool allDone = true;
            for (int i = 0; i < _held.Count; i++)
            {
                FaCommandDriver d = _held[i];
                if (d.Done || (d.Failure.Length > 0 && !d.ReleasePending))
                {
                    continue;
                }

                allDone = false;
                Send(link, d);
            }

            if (allDone || DateTime.UtcNow - _endingSince > EndLimit)
            {
                for (int i = 0; i < _held.Count; i++)
                {
                    FaCommandDriver d = _held[i];

                    // The delete of a file that is not there is refused with NO SUCH FILE (46); any
                    // other end is written down.
                    if (!d.Done && !(d.SintranError == 46 && !d.ReleasePending))
                    {
                        UncleanEnds.Add("port 0x" + d.OurPort.ToString("X4") + ": " + (d.Failure.Length > 0 ? d.Failure : "did not end in " + EndLimit.TotalSeconds + " s"));
                    }

                    link.ReleaseClientPort(d.OurPort);
                }

                if (_trying != null)
                {
                    link.ReleaseClientPort(_trying.OurPort);
                }

                _finished = true;
                _done.TrySetResult(true);
            }
        }

        private void Send(CosmosLink link, FaCommandDriver driver)
        {
            IReadOnlyList<XmsgFrame> frames = driver.BuildNext(link.Host.ServerHost);

            // The port is ours from the first frame the driver builds (see ClientPortOwner).
            link.OwnClientPort(driver.OurPort);
            for (int i = 0; i < frames.Count; i++)
            {
                byte[] bytes = frames[i].ToArray();
                if (driver == _trying && _tryingLetter == null)
                {
                    _tryingLetter = bytes;
                }

                link.Write("[tx] " + Convert.ToHexString(bytes));
                link.Host.Transport.Send(new ReadOnlySpan<byte>(bytes));
            }
        }
    }
}
