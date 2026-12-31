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
    /// An SDLC secondary station: it answers only when polled (GA27-3093-3 pages 35-42; the 3274's
    /// use of it in GA23-0061-2 pages 5-56 to 5-60).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Frames come in through <see cref="Receive"/> and go out through <see cref="FrameReady"/>, as
    /// address + control + information with no flags and no frame check: put them through
    /// <see cref="SdlcHdlcLink"/> for a byte stream, or through a bit-level sender for a real line.
    /// The answer to a poll is sent from inside <see cref="Receive"/>, at once. Line turnaround
    /// (request to send, clear to send, carrier) belongs to the line and is not modelled here.
    /// </para>
    /// <para>
    /// No clock: in SDLC the time-outs are the primary's (GA27-3093-3 page 28: "Two time outs are
    /// operated by a primary link station"). Not thread-safe; one caller at a time.
    /// </para>
    /// <para>
    /// Rules followed, with their sources:
    /// - takes frames for its own address, its group addresses and broadcast (page 24, page 43);
    /// - SNRM/SNRME: UA, counts to 0 (page 39); SNRME only with <see cref="SdlcSecondaryOptions.AllowExtended"/>;
    /// - DISC: UA in a connected mode, DM when already disconnected (GA23-0061-2 page 5-58:
    ///   "DM is sent in response to any command except Test and XID");
    /// - TEST: echoes the information field, or none if it does not fit (page 40);
    /// - XID: answers with <see cref="SdlcSecondaryOptions.Identification"/>, in any mode (page 40);
    /// - FRMR for an unknown command, a forbidden information field, a too long one, or an
    ///   invalid N(R), only in a connected mode ("command reject conditions are not present in NDM",
    ///   GA23-0061-2 page 5-57); then FRMR answers every poll until SNRM, SNRME, DISC or SIM (page 40);
    /// - an out-of-sequence I frame is not taken, but its N(R) is (page 26);
    /// - at each poll it sends every unconfirmed frame again from the poll's N(R), then new ones, up
    ///   to the window; the last carries final (page 27; Figure 24, "B sends frames 2-4 again");
    /// - after RNR it sends no I frames until an RR or REJ, or an I frame with poll (page 41);
    /// - while <see cref="Busy"/> it answers RNR and does not take I frames (page 41).
    /// </para>
    /// </remarks>
    public sealed class SdlcSecondaryStation
    {
        private readonly SdlcSecondaryOptions _options;
        private readonly SdlcAddressFilter _filter;
        private readonly SdlcSendQueue _queue;
        private readonly byte[] _out;
        private readonly byte[] _test;
        private readonly byte[] _identification;
        private SdlcSecondaryMode _mode;
        private bool _frameReject;
        private SdlcFrameReject _reject;
        private Pending _pending;
        private int _testLength;
        private byte _configureReply;
        private int _acknowledged;
        private int _outstanding;
        private int _receiveCount;
        private bool _otherBusy;
        private bool _rejectCondition;
        private bool _rejectToSend;
        private bool _wantInitialization;
        private bool _wantDisconnect;

        /// <summary>
        /// Makes a station in normal disconnected mode.
        /// </summary>
        /// <param name="options">
        /// Its settings.
        /// </param>
        /// <exception cref="ArgumentException">
        /// A setting out of range.
        /// </exception>
        public SdlcSecondaryStation(SdlcSecondaryOptions options)
        {
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _filter = new SdlcAddressFilter(options.Address, options.GroupAddresses);
            if (options.Window < 1 || options.Window > 7) throw new ArgumentException("The modulo-8 window is 1 to 7.", nameof(options));
            if (options.WindowExtended < 1 || options.WindowExtended > 127) throw new ArgumentException("The modulo-128 window is 1 to 127.", nameof(options));
            if (options.MaximumInformation < 1) throw new ArgumentException("The longest information field must be at least 1 byte.", nameof(options));
            if (options.QueueCapacity < 1) throw new ArgumentException("The queue must hold at least one field.", nameof(options));

            _queue = new SdlcSendQueue(options.QueueCapacity, options.MaximumInformation);
            _out = new byte[SdlcFrameWriter.HeaderMaximum + Math.Max(options.MaximumInformation, Math.Max(options.Identification.Length, 5))];
            _test = new byte[options.MaximumInformation];
            _identification = (byte[])options.Identification.Clone();
        }

        /// <summary>
        /// Raised for each frame to send.
        /// </summary>
        public event SdlcFrameReady? FrameReady;

        /// <summary>
        /// Raised for an information field taken in sequence.
        /// </summary>
        public event SdlcInformationReceived? InformationReceived;

        /// <summary>
        /// Raised for the information field of a UI command.
        /// </summary>
        public event SdlcInformationReceived? UnnumberedInformationReceived;

        /// <summary>
        /// Raised when an XID command arrives, before the response goes.
        /// </summary>
        public event SdlcXidReceived? XidReceived;

        /// <summary>
        /// Raised when the mode changes.
        /// </summary>
        public event SdlcSecondaryModeChanged? ModeChanged;

        /// <summary>
        /// Raised for a CFGR command. Without a handler CFGR is a command this station does not have.
        /// </summary>
        public event SdlcConfigureRequested? ConfigureRequested;

        /// <summary>
        /// Gets the station's address.
        /// </summary>
        public byte Address => _options.Address;

        /// <summary>
        /// Gets the mode.
        /// </summary>
        public SdlcSecondaryMode Mode => _mode;

        /// <summary>
        /// Gets the numbering in force: modulo 128 only in normal response mode extended.
        /// </summary>
        public SdlcModulus Modulus => _mode == SdlcSecondaryMode.NormalResponseExtended ? SdlcModulus.Modulo128 : SdlcModulus.Modulo8;

        /// <summary>
        /// Gets a value indicating whether it is in the frame reject condition.
        /// </summary>
        public bool InFrameReject => _frameReject;

        /// <summary>
        /// Gets the FRMR it sends while <see cref="InFrameReject"/>.
        /// </summary>
        public SdlcFrameReject LastFrameReject => _reject;

        /// <summary>
        /// Gets or sets a value indicating whether it has no room: it answers RNR and does not take I frames.
        /// </summary>
        public bool Busy { get; set; }

        /// <summary>
        /// Gets N(R): the number of the next I frame it expects.
        /// </summary>
        public int ReceiveCount => _receiveCount;

        /// <summary>
        /// Gets the N(S) of the oldest frame not yet confirmed.
        /// </summary>
        public int AcknowledgedCount => _acknowledged;

        /// <summary>
        /// Gets the information fields held to send, sent-but-unconfirmed included.
        /// </summary>
        public int Queued => _queue.Count;

        /// <summary>
        /// Gets the frames that were not for this station (other addresses, no station).
        /// </summary>
        public long IgnoredFrames { get; private set; }

        private bool Connected => _mode == SdlcSecondaryMode.NormalResponse || _mode == SdlcSecondaryMode.NormalResponseExtended;

        private int Window => _mode == SdlcSecondaryMode.NormalResponseExtended ? _options.WindowExtended : _options.Window;

        private int Mask => _mode == SdlcSecondaryMode.NormalResponseExtended ? 0x7F : 0x07;

        /// <summary>
        /// Queues an information field for the next poll.
        /// </summary>
        /// <param name="information">
        /// The field.
        /// </param>
        /// <returns>
        /// False when not in normal response mode, the queue is full, or the field is too long.
        /// </returns>
        public bool Send(ReadOnlySpan<byte> information)
        {
            if (!Connected) return false;
            return _queue.Enqueue(information);
        }

        /// <summary>
        /// Asks to be disconnected: the next poll in a connected mode is answered with RD (GA27-3093-3
        /// page 39; SNA sends it when the PU gets DISCONTACT, GA27-3136-5 page 4-197).
        /// </summary>
        public void RequestDisconnect() => _wantDisconnect = true;

        /// <summary>
        /// Asks for initialization: the next poll in disconnected mode is answered with RIM instead of
        /// DM. Only with <see cref="SdlcSecondaryOptions.SupportsInitialization"/>.
        /// </summary>
        /// <exception cref="InvalidOperationException">
        /// The station has no initialization mode.
        /// </exception>
        public void RequestInitialization()
        {
            if (!_options.SupportsInitialization) throw new InvalidOperationException("This station has no SIM/RIM (SupportsInitialization is off).");
            _wantInitialization = true;
        }

        /// <summary>
        /// Takes one frame from the line.
        /// </summary>
        /// <param name="frame">
        /// Address, control and information; no flags, no frame check.
        /// </param>
        public void Receive(ReadOnlySpan<byte> frame)
        {
            if (!SdlcFrame.TryDecode(frame, true, Modulus, out SdlcFrame decoded))
            {
                IgnoredFrames++;
                return;
            }

            if (!_filter.Accepts(decoded.Address))
            {
                IgnoredFrames++;
                return;
            }

            bool poll = decoded.PollFinal;
            if (decoded.Format == SdlcFormat.Unnumbered)
            {
                if (decoded.Type == SdlcFrameType.UnnumberedPoll && _options.AllowUnnumberedPoll && !poll)
                {
                    // UP without poll: an answer is optional, and is sent when frames wait to go
                    // for the first time (GA27-3093-3 page 46).
                    poll = Connected && !_otherBusy && _queue.Count > _outstanding;
                }

                Unnumbered(decoded);
            }
            else if (Connected && !_frameReject)
            {
                Numbered(decoded);
            }

            if (poll) Answer();
        }

        private void Unnumbered(SdlcFrame frame)
        {
            switch (frame.Type)
            {
                case SdlcFrameType.Snrm:
                case SdlcFrameType.Snrme:
                    if (frame.Information.Length != 0)
                    {
                        Reject(frame, SdlcFrameReject.ProhibitedInformationBit);
                        return;
                    }

                    if (frame.Type == SdlcFrameType.Snrme && !_options.AllowExtended)
                    {
                        Reject(frame, SdlcFrameReject.InvalidCommandBit);
                        return;
                    }

                    SetMode(frame.Type == SdlcFrameType.Snrme ? SdlcSecondaryMode.NormalResponseExtended : SdlcSecondaryMode.NormalResponse);
                    _pending = Pending.Acknowledge;
                    return;
                case SdlcFrameType.Disc:
                    if (frame.Information.Length != 0)
                    {
                        Reject(frame, SdlcFrameReject.ProhibitedInformationBit);
                        return;
                    }

                    // Already disconnected: no UA, the poll gets DM (GA23-0061-2 page 5-58).
                    if (_mode == SdlcSecondaryMode.Disconnected) return;
                    SetMode(SdlcSecondaryMode.Disconnected);
                    _pending = Pending.Acknowledge;
                    return;
                case SdlcFrameType.Sim:
                    if (!_options.SupportsInitialization)
                    {
                        Reject(frame, SdlcFrameReject.InvalidCommandBit);
                        return;
                    }

                    if (frame.Information.Length != 0)
                    {
                        Reject(frame, SdlcFrameReject.ProhibitedInformationBit);
                        return;
                    }

                    _wantInitialization = false;
                    SetMode(SdlcSecondaryMode.Initialization);
                    _pending = Pending.Acknowledge;
                    return;
                case SdlcFrameType.Test:
                    // The FRMR condition answers everything but a mode-setting command (page 40).
                    if (_frameReject) return;
                    _testLength = frame.Information.Length <= _test.Length ? frame.Information.Length : 0;
                    frame.Information.Slice(0, _testLength).CopyTo(_test);
                    _pending = Pending.Test;
                    return;
                case SdlcFrameType.Xid:
                    if (_frameReject) return;
                    XidReceived?.Invoke(frame.Address, frame.Information);
                    _pending = Pending.Xid;
                    return;
                case SdlcFrameType.UnnumberedInformation:
                    if (_frameReject) return;
                    UnnumberedInformationReceived?.Invoke(frame.Address, frame.Information);
                    return;
                case SdlcFrameType.UnnumberedPoll:
                    if (!_options.AllowUnnumberedPoll) Reject(frame, SdlcFrameReject.InvalidCommandBit);
                    else if (frame.Information.Length != 0) Reject(frame, SdlcFrameReject.ProhibitedInformationBit);
                    return;
                case SdlcFrameType.Configure:
                    SdlcConfigureRequested? handler = ConfigureRequested;
                    if (handler == null || frame.Information.Length != 1)
                    {
                        Reject(frame, SdlcFrameReject.InvalidCommandBit);
                        return;
                    }

                    if (_frameReject) return;
                    _configureReply = handler(frame.Information[0]);
                    _pending = Pending.Configure;
                    return;
                default:
                    // SARM, SABM, SABME and unknown codes: not implemented (FRMR bit w).
                    Reject(frame, SdlcFrameReject.InvalidCommandBit);
                    return;
            }
        }

        private void Numbered(SdlcFrame frame)
        {
            byte status = 0;
            bool supervisory = frame.Format == SdlcFormat.Supervisory;
            if (supervisory)
            {
                if (frame.Type != SdlcFrameType.ReceiveReady && frame.Type != SdlcFrameType.ReceiveNotReady && frame.Type != SdlcFrameType.Reject)
                {
                    status |= SdlcFrameReject.InvalidCommandBit;
                }

                if (frame.Information.Length != 0) status |= SdlcFrameReject.ProhibitedInformationBit;
            }
            else if (frame.Information.Length > _options.MaximumInformation)
            {
                status |= SdlcFrameReject.BufferOverrunBit;
            }

            int confirmed = (frame.ReceiveCount - _acknowledged) & Mask;
            if (confirmed > _outstanding) status |= SdlcFrameReject.InvalidNrBit;
            if (status != 0)
            {
                Reject(frame, status);
                return;
            }

            _queue.Remove(confirmed);
            _outstanding -= confirmed;
            _acknowledged = frame.ReceiveCount;

            // RNR sets the busy condition; RR or REJ (poll on or off) or an I frame with poll clears
            // it (GA27-3093-3 page 41). The 3274 manual says "an RR or I frame with the poll bit on"
            // (GA23-0061-2 page 5-57); the SDLC manual is followed here.
            if (frame.Type == SdlcFrameType.ReceiveNotReady) _otherBusy = true;
            else if (frame.Type == SdlcFrameType.ReceiveReady || frame.Type == SdlcFrameType.Reject || frame.PollFinal) _otherBusy = false;

            if (supervisory) return;

            if (frame.SendCount != _receiveCount)
            {
                // Out of sequence: not taken; its N(R) was (page 26). REJ once per condition (page 42).
                if (_options.UseReject && !_rejectCondition)
                {
                    _rejectCondition = true;
                    _rejectToSend = true;
                }

                return;
            }

            if (Busy) return;
            _receiveCount = (_receiveCount + 1) & Mask;
            _rejectCondition = false;
            _rejectToSend = false;
            InformationReceived?.Invoke(frame.Address, frame.Information);
        }

        /// <summary>
        /// Enters the frame reject condition, if it can (GA27-3093-3 page 40, Figure 19).
        /// </summary>
        private void Reject(SdlcFrame frame, byte status)
        {
            // "Command reject conditions are not present in NDM" (GA23-0061-2 page 5-57).
            if (!Connected || _frameReject) return;
            _frameReject = true;
            _reject = new SdlcFrameReject(
                frame.Control,
                (_acknowledged + _outstanding) & Mask,
                _receiveCount,
                status,
                Modulus);
        }

        private void SetMode(SdlcSecondaryMode mode)
        {
            _mode = mode;
            _frameReject = false;
            _otherBusy = false;
            _rejectCondition = false;
            _rejectToSend = false;
            _acknowledged = 0;
            _outstanding = 0;
            _receiveCount = 0;
            _wantDisconnect = false;

            // Counts go to 0, so what was queued under the old numbering is dropped, as the 3274
            // does at SNRM and DISC.
            _queue.Clear();
            ModeChanged?.Invoke(mode);
        }

        private void Answer()
        {
            Pending pending = _pending;
            _pending = Pending.None;
            byte address = _options.Address;
            if (_frameReject)
            {
                Span<byte> field = stackalloc byte[5];
                int length = _reject.Write(field);
                Emit(SdlcFrameWriter.WriteUnnumbered(_out, address, SdlcFrameType.FrameReject, true, field.Slice(0, length)));
                return;
            }

            switch (pending)
            {
                case Pending.Acknowledge:
                    Emit(SdlcFrameWriter.WriteUnnumbered(_out, address, SdlcFrameType.UnnumberedAcknowledgment, true, default));
                    return;
                case Pending.Test:
                    Emit(SdlcFrameWriter.WriteUnnumbered(_out, address, SdlcFrameType.Test, true, _test.AsSpan(0, _testLength)));
                    return;
                case Pending.Xid:
                    Emit(SdlcFrameWriter.WriteUnnumbered(_out, address, SdlcFrameType.Xid, true, _identification));
                    return;
                case Pending.Configure:
                    Span<byte> descriptor = stackalloc byte[] { _configureReply };
                    Emit(SdlcFrameWriter.WriteUnnumbered(_out, address, SdlcFrameType.Configure, true, descriptor));
                    return;
            }

            if (!Connected)
            {
                SdlcFrameType type = _wantInitialization && _mode == SdlcSecondaryMode.Disconnected ? SdlcFrameType.Rim : SdlcFrameType.DisconnectedMode;
                Emit(SdlcFrameWriter.WriteUnnumbered(_out, address, type, true, default));
                return;
            }

            if (_wantDisconnect)
            {
                Emit(SdlcFrameWriter.WriteUnnumbered(_out, address, SdlcFrameType.RequestDisconnect, true, default));
                return;
            }

            // Every unconfirmed frame again from the confirmed count, then new ones, up to the window.
            SdlcModulus modulus = Modulus;
            int frames = _otherBusy ? 0 : Math.Min(_queue.Count, Window);

            // Set before the frames go: an answer can come back from inside FrameReady.
            _outstanding = frames;
            for (int i = 0; i < frames; i++)
            {
                ReadOnlySpan<byte> information = _queue.Get(i);
                int length = SdlcFrameWriter.WriteInformation(_out, address, (_acknowledged + i) & Mask, _receiveCount, i == frames - 1, modulus, information);
                Emit(length);
            }

            if (frames != 0) return;

            SdlcFrameType status = Busy ? SdlcFrameType.ReceiveNotReady : _rejectToSend ? SdlcFrameType.Reject : SdlcFrameType.ReceiveReady;
            if (status == SdlcFrameType.Reject) _rejectToSend = false;
            Emit(SdlcFrameWriter.WriteSupervisory(_out, address, status, _receiveCount, true, modulus));
        }

        private void Emit(int length) => FrameReady?.Invoke(new ReadOnlySpan<byte>(_out, 0, length));

        private enum Pending : byte
        {
            None,
            Acknowledge,
            Test,
            Xid,
            Configure,
        }
    }
}
