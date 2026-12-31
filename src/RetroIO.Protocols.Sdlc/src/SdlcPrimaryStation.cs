//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;

namespace RetroIO.Protocols.Sdlc
{
    /// <summary>
    /// An SDLC primary station: it controls the line, gives each secondary a turn by polling it,
    /// and recovers from lost frames (GA27-3093-3 chapters 2 and 3).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Driven by the caller: <see cref="Advance"/> with the present time starts the next turn or
    /// notices a time-out; <see cref="Receive"/> takes a response frame. The time is any count
    /// that only goes up (milliseconds, line bit times, emulated nanoseconds): the station never
    /// reads a clock, starts a thread or sleeps, so the same input gives the same output.
    /// </para>
    /// <para>
    /// Two-way alternate, as on a half-duplex line: in each turn it sends one or more frames, the
    /// last with poll, then waits for the secondary's frames up to the one with final, or for the
    /// idle-detect time-out (page 29). After a time-out the same command is repeated, up to
    /// <see cref="SdlcPrimaryOptions.RetryLimit"/> times ("a response to a poll is not received; the
    /// poll is normally repeated", page 32); then the secondary is given up and reported.
    /// </para>
    /// <para>
    /// A turn, by the secondary's state: Identifying, XID with poll; Connecting, SNRM (SNRME for
    /// modulo 128) with poll; Disconnecting, DISC with poll; Connected, every unconfirmed I frame
    /// again from the last N(R) and then new ones up to the window, the last with poll, or RR with
    /// poll when there is nothing to send or the secondary said RNR (RNR with poll while
    /// <see cref="SetBusy"/> is on; REJ with poll when <see cref="SdlcPrimaryOptions.UseReject"/> is on
    /// and a frame came out of sequence).
    /// </para>
    /// <para>
    /// Choices the manuals leave open, made here and named: an FRMR or an invalid N(R) from a
    /// secondary sends the primary back to Connecting (a new SNRM resets the condition, page 40);
    /// an unexpected DM puts the secondary in Disconnected and reports it; RD is answered by DISC.
    /// Not thread-safe; one caller at a time.
    /// </para>
    /// </remarks>
    public sealed class SdlcPrimaryStation
    {
        private readonly SdlcPrimaryOptions _options;
        private readonly byte[] _out;
        private Secondary[] _secondaries = new Secondary[4];
        private int _count;
        private int _next;
        private int _polled = -1;
        private long _sentAt;
        private long _turnEnded = long.MinValue;

        /// <summary>
        /// Makes a primary station with no secondaries.
        /// </summary>
        /// <param name="options">
        /// Its settings.
        /// </param>
        /// <exception cref="ArgumentException">
        /// A setting out of range.
        /// </exception>
        public SdlcPrimaryStation(SdlcPrimaryOptions options)
        {
            _options = options ?? throw new ArgumentNullException(nameof(options));
            int modulus = (int)options.Modulus;
            if (options.Window < 1 || options.Window > modulus - 1)
            {
                throw new ArgumentException("The window is 1 to the modulus minus 1 (GA27-3093-3 page 39).", nameof(options));
            }

            if (options.ReplyTimeout <= 0) throw new ArgumentException("The reply time-out must be more than 0.", nameof(options));
            if (options.RetryLimit < 0) throw new ArgumentException("The retry limit cannot be negative.", nameof(options));
            if (options.MaximumInformation < 1) throw new ArgumentException("The longest information field must be at least 1 byte.", nameof(options));
            if (options.QueueCapacity < 1) throw new ArgumentException("The queue must hold at least one field.", nameof(options));
            _out = new byte[SdlcFrameWriter.HeaderMaximum + Math.Max(options.MaximumInformation, options.Identification.Length)];
        }

        /// <summary>
        /// Raised for each frame to send.
        /// </summary>
        public event SdlcFrameReady? FrameReady;

        /// <summary>
        /// Raised for an information field taken in sequence from a secondary.
        /// </summary>
        public event SdlcInformationReceived? InformationReceived;

        /// <summary>
        /// Raised for the information field of a UI response.
        /// </summary>
        public event SdlcInformationReceived? UnnumberedInformationReceived;

        /// <summary>
        /// Raised for an XID response.
        /// </summary>
        public event SdlcXidReceived? XidReceived;

        /// <summary>
        /// Raised when a secondary's state changes.
        /// </summary>
        public event SdlcLinkStateChanged? StateChanged;

        /// <summary>
        /// Raised for an FRMR response.
        /// </summary>
        public event SdlcFrameRejectReceived? FrameRejectReceived;

        /// <summary>
        /// Raised for a problem on a link: time-outs given up, FRMR, an invalid N(R), an unexpected DM.
        /// </summary>
        public event SdlcLinkProblem? Problem;

        /// <summary>
        /// Gets the address of the secondary whose answer it is waiting for, or -1 when the line is free.
        /// </summary>
        public int Polling => _polled < 0 ? -1 : _secondaries[_polled].Address;

        /// <summary>
        /// Gets the frames received that were not from the polled secondary, or came while nobody was polled.
        /// </summary>
        public long UnexpectedFrames { get; private set; }

        /// <summary>
        /// Adds a secondary station on the line, in <see cref="SdlcLinkState.Disconnected"/>.
        /// </summary>
        /// <param name="address">
        /// Its address.
        /// </param>
        /// <exception cref="ArgumentException">
        /// X'00', X'FF', or an address already added.
        /// </exception>
        public void AddSecondary(byte address)
        {
            if (address == SdlcAddressFilter.Broadcast || address == SdlcAddressFilter.NoStation)
            {
                throw new ArgumentException("X'00' and X'FF' cannot be a station's address (GA27-3093-3 page 24).", nameof(address));
            }

            if (Find(address) >= 0) throw new ArgumentException("Address X'" + address.ToString("X2") + "' is already on the line.", nameof(address));
            if (_count == _secondaries.Length) Array.Resize(ref _secondaries, _count * 2);
            _secondaries[_count++] = new Secondary(address, _options.QueueCapacity, _options.MaximumInformation);
        }

        /// <summary>
        /// Starts bringing a secondary on line: XID first when asked, then SNRM or SNRME.
        /// </summary>
        /// <param name="address">
        /// The secondary's address.
        /// </param>
        /// <param name="identifyFirst">
        /// Send XID before SNRM (as SNA does for a switched or unknown station).
        /// </param>
        public void Connect(byte address, bool identifyFirst)
        {
            Secondary s = Get(address);
            s.Retries = 0;
            SetState(s, identifyFirst ? SdlcLinkState.Identifying : SdlcLinkState.Connecting);
        }

        /// <summary>
        /// Starts taking a secondary off line with DISC.
        /// </summary>
        /// <param name="address">
        /// The secondary's address.
        /// </param>
        public void Disconnect(byte address)
        {
            Secondary s = Get(address);
            s.Retries = 0;
            SetState(s, SdlcLinkState.Disconnecting);
        }

        /// <summary>
        /// Gets a secondary's state.
        /// </summary>
        /// <param name="address">
        /// The secondary's address.
        /// </param>
        /// <returns>
        /// Its state.
        /// </returns>
        public SdlcLinkState GetState(byte address) => Get(address).State;

        /// <summary>
        /// Gets the number of the next I frame expected from a secondary.
        /// </summary>
        /// <param name="address">
        /// The secondary's address.
        /// </param>
        /// <returns>
        /// N(R).
        /// </returns>
        public int GetReceiveCount(byte address) => Get(address).ReceiveCount;

        /// <summary>
        /// Gets how many information fields wait for a secondary, sent-but-unconfirmed included.
        /// </summary>
        /// <param name="address">
        /// The secondary's address.
        /// </param>
        /// <returns>
        /// The count.
        /// </returns>
        public int GetQueued(byte address) => Get(address).Queue.Count;

        /// <summary>
        /// Gets a value indicating whether the secondary last said RNR.
        /// </summary>
        /// <param name="address">
        /// The secondary's address.
        /// </param>
        /// <returns>
        /// True while it is busy.
        /// </returns>
        public bool IsRemoteBusy(byte address) => Get(address).RemoteBusy;

        /// <summary>
        /// Says the primary has no room for a secondary's frames: its polls become RNR and I frames
        /// from it are not taken.
        /// </summary>
        /// <param name="address">
        /// The secondary's address.
        /// </param>
        /// <param name="busy">
        /// True while busy.
        /// </param>
        public void SetBusy(byte address, bool busy) => Get(address).LocalBusy = busy;

        /// <summary>
        /// Queues an information field for a secondary.
        /// </summary>
        /// <param name="address">
        /// The secondary's address.
        /// </param>
        /// <param name="information">
        /// The field.
        /// </param>
        /// <returns>
        /// False when the queue is full or the field is too long.
        /// </returns>
        public bool Send(byte address, ReadOnlySpan<byte> information) => Get(address).Queue.Enqueue(information);

        /// <summary>
        /// Moves time on: notices an expired reply time-out, and starts the next turn when the line
        /// is free.
        /// </summary>
        /// <param name="now">
        /// The present time, in the units of <see cref="SdlcPrimaryOptions.ReplyTimeout"/>.
        /// </param>
        public void Advance(long now)
        {
            if (_polled >= 0)
            {
                if (now - _sentAt < _options.ReplyTimeout) return;
                TimedOut(now);
            }

            if (_count == 0) return;

            // No turn has ended yet while _turnEnded is long.MinValue (and now - MinValue would overflow).
            if (_turnEnded != long.MinValue && now - _turnEnded < _options.PollInterval) return;
            for (int tried = 0; tried < _count; tried++)
            {
                int index = (_next + tried) % _count;
                Secondary s = _secondaries[index];
                if (s.State == SdlcLinkState.Disconnected || s.State == SdlcLinkState.Failed) continue;
                _next = (index + 1) % _count;
                Turn(index, now);
                return;
            }
        }

        /// <summary>
        /// Takes one response frame from the line.
        /// </summary>
        /// <param name="frame">
        /// Address, control and information; no flags, no frame check.
        /// </param>
        /// <param name="now">
        /// The present time.
        /// </param>
        public void Receive(ReadOnlySpan<byte> frame, long now)
        {
            if (_polled < 0 || frame.Length < 1 || frame[0] != _secondaries[_polled].Address)
            {
                UnexpectedFrames++;
                return;
            }

            Secondary s = _secondaries[_polled];
            SdlcModulus modulus = s.State == SdlcLinkState.Connected ? _options.Modulus : SdlcModulus.Modulo8;
            if (!SdlcFrame.TryDecode(frame, false, modulus, out SdlcFrame decoded))
            {
                UnexpectedFrames++;
                return;
            }

            switch (s.State)
            {
                case SdlcLinkState.Identifying:
                    if (decoded.Type == SdlcFrameType.Xid)
                    {
                        XidReceived?.Invoke(s.Address, decoded.Information);
                        SetState(s, SdlcLinkState.Connecting);
                    }

                    break;
                case SdlcLinkState.Connecting:
                    if (decoded.Type == SdlcFrameType.UnnumberedAcknowledgment)
                    {
                        s.ResetCounts();
                        SetState(s, SdlcLinkState.Connected);
                    }

                    // DM: "the station cannot enter NRM" (GA23-0061-2 page 5-58). Not a success:
                    // the turn ends and the retry count goes on as for a time-out.
                    if (decoded.Type == SdlcFrameType.DisconnectedMode && decoded.PollFinal)
                    {
                        EndTurn(now, false);
                        return;
                    }

                    break;
                case SdlcLinkState.Disconnecting:
                    if (decoded.Type == SdlcFrameType.UnnumberedAcknowledgment || decoded.Type == SdlcFrameType.DisconnectedMode)
                    {
                        SetState(s, SdlcLinkState.Disconnected);
                    }

                    break;
                case SdlcLinkState.Connected:
                    if (!ConnectedFrame(s, decoded))
                    {
                        EndTurn(now, true);
                        return;
                    }

                    break;
            }

            if (decoded.PollFinal) EndTurn(now, true);
        }

        /// <summary>
        /// A frame from a connected secondary. False when the turn ends here (link reset or lost).
        /// </summary>
        private bool ConnectedFrame(Secondary s, SdlcFrame frame)
        {
            int mask = (int)_options.Modulus - 1;
            switch (frame.Type)
            {
                case SdlcFrameType.Information:
                case SdlcFrameType.ReceiveReady:
                case SdlcFrameType.ReceiveNotReady:
                case SdlcFrameType.Reject:
                    break;
                case SdlcFrameType.FrameReject:
                    if (frame.TryGetFrameReject(out SdlcFrameReject reject))
                    {
                        FrameRejectReceived?.Invoke(s.Address, reject);
                        Report(s, "frame reject from the secondary: " + reject + "; sending a new SNRM");
                    }
                    else
                    {
                        Report(s, "frame reject from the secondary with a short information field; sending a new SNRM");
                    }

                    SetState(s, SdlcLinkState.Connecting);
                    return false;
                case SdlcFrameType.DisconnectedMode:
                    Report(s, "the secondary answered DM: it is in disconnected mode");
                    SetState(s, SdlcLinkState.Disconnected);
                    return false;
                case SdlcFrameType.RequestDisconnect:
                    SetState(s, SdlcLinkState.Disconnecting);
                    return true;
                case SdlcFrameType.UnnumberedInformation:
                    UnnumberedInformationReceived?.Invoke(s.Address, frame.Information);
                    return true;
                default:
                    Report(s, "the secondary sent " + frame.Describe() + ", which is not expected here; ignored");
                    return true;
            }

            int confirmed = (frame.ReceiveCount - s.Acknowledged) & mask;
            if (confirmed > s.Outstanding)
            {
                Report(s, "invalid N(R)=" + frame.ReceiveCount + " from the secondary (frames " + s.Acknowledged + " to "
                    + ((s.Acknowledged + s.Outstanding) & mask) + " are open); sending a new SNRM");
                SetState(s, SdlcLinkState.Connecting);
                return false;
            }

            s.Queue.Remove(confirmed);
            s.Outstanding -= confirmed;
            s.Acknowledged = frame.ReceiveCount;
            if (frame.Type == SdlcFrameType.ReceiveNotReady) s.RemoteBusy = true;
            else if (frame.Type == SdlcFrameType.ReceiveReady || frame.Type == SdlcFrameType.Reject || frame.PollFinal) s.RemoteBusy = false;

            if (frame.Type != SdlcFrameType.Information) return true;
            if (frame.SendCount != s.ReceiveCount)
            {
                if (_options.UseReject && !s.RejectCondition)
                {
                    s.RejectCondition = true;
                    s.RejectToSend = true;
                }

                return true;
            }

            if (s.LocalBusy) return true;
            s.ReceiveCount = (s.ReceiveCount + 1) & mask;
            s.RejectCondition = false;
            s.RejectToSend = false;
            InformationReceived?.Invoke(s.Address, frame.Information);
            return true;
        }

        private void Turn(int index, long now)
        {
            Secondary s = _secondaries[index];
            _polled = index;
            _sentAt = now;
            switch (s.State)
            {
                case SdlcLinkState.Identifying:
                    Emit(SdlcFrameWriter.WriteUnnumbered(_out, s.Address, SdlcFrameType.Xid, true, _options.Identification));
                    return;
                case SdlcLinkState.Connecting:
                    SdlcFrameType mode = _options.Modulus == SdlcModulus.Modulo128 ? SdlcFrameType.Snrme : SdlcFrameType.Snrm;
                    Emit(SdlcFrameWriter.WriteUnnumbered(_out, s.Address, mode, true, default));
                    return;
                case SdlcLinkState.Disconnecting:
                    Emit(SdlcFrameWriter.WriteUnnumbered(_out, s.Address, SdlcFrameType.Disc, true, default));
                    return;
            }

            // Connected.
            int mask = (int)_options.Modulus - 1;
            int frames = s.RemoteBusy ? 0 : Math.Min(s.Queue.Count, _options.Window);

            // Set before the frames go: an answer can come back from inside FrameReady.
            s.Outstanding = frames;
            for (int i = 0; i < frames; i++)
            {
                int length = SdlcFrameWriter.WriteInformation(_out, s.Address, (s.Acknowledged + i) & mask, s.ReceiveCount, i == frames - 1, _options.Modulus, s.Queue.Get(i));
                Emit(length);
            }

            if (frames != 0) return;
            SdlcFrameType status = s.LocalBusy ? SdlcFrameType.ReceiveNotReady : s.RejectToSend ? SdlcFrameType.Reject : SdlcFrameType.ReceiveReady;
            if (status == SdlcFrameType.Reject) s.RejectToSend = false;
            Emit(SdlcFrameWriter.WriteSupervisory(_out, s.Address, status, s.ReceiveCount, true, _options.Modulus));
        }

        /// <summary>
        /// No frame with final before the idle-detect time-out (GA27-3093-3 page 29): the turn ends, and the next turn repeats the command.
        /// </summary>
        private void TimedOut(long now) => EndTurn(now, false);

        /// <summary>
        /// The turn is over: an answer with final came (or a time-out, or DM to SNRM).
        /// </summary>
        /// <param name="now">
        /// The present time.
        /// </param>
        /// <param name="answered">
        /// False for a time-out or a refusal: counts as a retry.
        /// </param>
        private void EndTurn(long now, bool answered)
        {
            Secondary s = _secondaries[_polled];
            _polled = -1;
            _turnEnded = now;
            if (answered)
            {
                s.Retries = 0;
                return;
            }

            s.Retries++;
            if (s.Retries <= _options.RetryLimit) return;
            Report(s, "no answer after " + (_options.RetryLimit + 1) + " tries while " + Describe(s.State) + "; the secondary is given up");
            SetState(s, SdlcLinkState.Failed);
        }

        private static string Describe(SdlcLinkState state)
        {
            switch (state)
            {
                case SdlcLinkState.Identifying: return "identifying (XID)";
                case SdlcLinkState.Connecting: return "connecting (SNRM)";
                case SdlcLinkState.Connected: return "connected (polling)";
                case SdlcLinkState.Disconnecting: return "disconnecting (DISC)";
                case SdlcLinkState.Failed: return "failed";
                default: return "disconnected";
            }
        }

        private void SetState(Secondary s, SdlcLinkState state)
        {
            if (s.State == state) return;
            s.State = state;
            if (state != SdlcLinkState.Connected) s.Outstanding = 0;
            StateChanged?.Invoke(s.Address, state);
        }

        private void Report(Secondary s, string message) => Problem?.Invoke(s.Address, "SDLC primary, station X'" + s.Address.ToString("X2") + "': " + message + ".");

        private Secondary Get(byte address)
        {
            int index = Find(address);
            if (index < 0) throw new ArgumentException("Address X'" + address.ToString("X2") + "' is not on the line; add it first.", nameof(address));
            return _secondaries[index];
        }

        private int Find(byte address)
        {
            for (int i = 0; i < _count; i++)
            {
                if (_secondaries[i].Address == address) return i;
            }

            return -1;
        }

        private void Emit(int length) => FrameReady?.Invoke(new ReadOnlySpan<byte>(_out, 0, length));

        /// <summary>
        /// What the primary keeps about one secondary.
        /// </summary>
        private sealed class Secondary
        {
            public Secondary(byte address, int capacity, int maximumInformation)
            {
                Address = address;
                Queue = new SdlcSendQueue(capacity, maximumInformation);
            }

            public byte Address { get; }

            public SdlcSendQueue Queue { get; }

            public SdlcLinkState State { get; set; }

            public int Acknowledged { get; set; }

            public int Outstanding { get; set; }

            public int ReceiveCount { get; set; }

            public int Retries { get; set; }

            public bool RemoteBusy { get; set; }

            public bool LocalBusy { get; set; }

            public bool RejectCondition { get; set; }

            public bool RejectToSend { get; set; }

            /// <summary>
            /// Counts back to 0 after UA to SNRM (GA27-3093-3 page 39). Queued fields stay and are numbered from 0.
            /// </summary>
            public void ResetCounts()
            {
                Acknowledged = 0;
                Outstanding = 0;
                ReceiveCount = 0;
                RemoteBusy = false;
                RejectCondition = false;
                RejectToSend = false;
            }
        }
    }
}
