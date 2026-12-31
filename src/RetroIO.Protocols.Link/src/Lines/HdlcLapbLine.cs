//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using RetroIO.Protocols.Hdlc;
using RetroIO.Protocols.Link.Lapb;
using RetroIO.Protocols.Link.Models;
using RetroIO.Protocols.Xmsg.Hdlc;
using RetroIO.Protocols.Xmsg.Live;

namespace RetroIO.Protocols.Link.Lines
{
    /// <summary>
    /// The data link under the X.25 packet layer on one line, a serial port or a TCP connection:
    /// byte-stuffed HDLC framing and the frame check sequence, then LAPB, then X.25 packets in and out.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Bytes from the line go into <see cref="Feed"/>. Each whole frame is checked and, if valid,
    /// handed to a <see cref="LapbLayer"/> speaking the ITU-T X.25 dialect. The information field of
    /// each in-order I frame comes out of <see cref="PacketReceived"/> as one X.25 packet.
    /// <see cref="SendPacket"/> puts one X.25 packet into an I frame, and the frames the LAPB layer
    /// produces go to the write function given at construction.
    /// </para>
    /// <para>
    /// This class does not decode or answer packets. The packet layer (the X.25 engine the caller,
    /// the runtime or the switch, keeps for the line) does that, so a Call Request is seen once, by that engine, and is
    /// answered once, through <see cref="SendPacket"/>.
    /// </para>
    /// <para>
    /// Frames that X.25 clause 2.3.5.3 calls invalid are dropped without any action: a frame with a
    /// frame check sequence error (d), too short (b), aborted (f), or with an address other than A
    /// or B (e). The first three are done by the HDLC decoder, the address test is done here.
    /// </para>
    /// <para>
    /// Locking. The LAPB layer is not thread safe and calls its handlers from inside its own methods.
    /// Everything here that touches it holds one lock, and anything that leaves this class (a write to
    /// the line, a packet for the packet layer, a link state change) is queued under that lock and
    /// sent after it is released. A peer that answers inside the write call, as a loopback does,
    /// therefore reaches <see cref="Feed"/> with the lock free instead of running the LAPB layer
    /// inside itself.
    /// </para>
    /// </remarks>
    public sealed class HdlcLapbLine : IDisposable
    {
        /// <summary>
        /// LAPB address A, 11000000 in transmission order (X.25 2.4.2).
        /// </summary>
        private const byte AddressA = LapbLayer.AddressItuA;

        /// <summary>
        /// LAPB address B, 10000000 in transmission order (X.25 2.4.2).
        /// </summary>
        private const byte AddressB = LapbLayer.AddressItuB;

        private readonly ILogger _logger;
        private readonly string _name;
        private readonly HdlcLapbLineOptions _options;
        private readonly Func<byte[], bool> _write;
        private readonly Func<long> _clock;
        private readonly LapbLayer _lapb;
        private readonly HdlcDecoder _decoder;

        /// <summary>
        /// The framing policy: octet transparency (X.25 2.2.2 and 2.3.5.3). Every control octet is escaped
        /// on the way out, or only the flag and the escape, as <see cref="HdlcLapbLineOptions.EscapeControlOctets"/> says.
        /// </summary>
        private readonly HdlcFramerOptions _framing;

        private readonly object _gate = new object();
        private readonly Queue<byte[]> _outbox = new Queue<byte[]>();
        private readonly LapbStatistics _statistics = new LapbStatistics();
        private readonly Queue<FrameNote> _frameEvents = new Queue<FrameNote>();

        // What the owner is told (packets, link up or down, LAPB state, link resets), in the order it happened.
        // Until 2026-12-25 these were four queues and Flush took a link reset before any packet still waiting, so an
        // I frame and a SABM in one read reached the owner as reset-then-packet (see NoteStateChange).
        private readonly Queue<OwnerEvent> _ownerEvents = new Queue<OwnerEvent>();

        // The packets and resets of the step now running (one Feed, one Tick, one send), in order. NoteStateChange
        // moves them to _ownerEvents at the end of the step, placed against the step's link state change.
        private readonly List<OwnerEvent> _stepEvents = new List<OwnerEvent>();
        private LapbState _lastMapped = LapbState.Disconnected;
        private bool _flushing;
        private readonly Stopwatch _stopwatch = Stopwatch.StartNew();
        private bool _lastUp;
        private bool _disposed;
        private long _invalidAddressFrames;

        /// <summary>
        /// Creates the data link. It does nothing until <see cref="Start"/> or <see cref="Feed"/>.
        /// </summary>
        /// <param name="logger">
        /// The logger.
        /// </param>
        /// <param name="name">
        /// A name for log lines.
        /// </param>
        /// <param name="options">
        /// The role and the LAPB values.
        /// </param>
        /// <param name="write">
        /// Writes bytes to the line and returns whether they were taken. Called with no lock held.
        /// </param>
        /// <param name="clock">
        /// A clock in milliseconds that only ever goes up, for the LAPB timers. Null uses a
        /// stopwatch started at construction. Tests pass their own so they can move time.
        /// </param>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="logger"/>, <paramref name="name"/>, <paramref name="options"/>
        /// or <paramref name="write"/> is null.
        /// </exception>
        /// <exception cref="ArgumentException">
        /// Thrown when the role or the link set-up choice in <paramref name="options"/> is not set.
        /// </exception>
        public HdlcLapbLine(ILogger logger, string name, HdlcLapbLineOptions options, Func<byte[], bool> write, Func<long>? clock = null)
        {
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _name = name ?? throw new ArgumentNullException(nameof(name));
            _options = options ?? throw new ArgumentNullException(nameof(options));
            if (!options.IsComplete)
            {
                throw new ArgumentException("Role, InitiateLinkSetup and EscapeControlOctets must all be set; none has a default.", nameof(options));
            }
            _write = write ?? throw new ArgumentNullException(nameof(write));

            // Which octets are escaped on the way out is set per line (Ronny, 2026-12-03: each line keeps
            // what it does today). Every receiver takes both, because the decoder undoes any escaped octet.
            _framing = options.EscapeControlOctets == true
                ? HdlcFramerOptions.X25
                : HdlcFramerOptions.X25 with { SendAccm = HdlcFramerOptions.AccmNone };
            _clock = clock ?? (() => _stopwatch.ElapsedMilliseconds);

            // The node number is only written into the information field of the ND dialect's frames.
            // The ITU dialect has no information field on SABM, UA, DISC, DM or the supervisory
            // frames (X.25 2.3.4), so it is not used and is left at zero.
            _lapb = new LapbLayer(0, options.ToLapbOptions());
            _lapb.OnTransmit += OnLapbTransmit;
            _lapb.OnInformation += OnLapbInformation;
            _lapb.OnLinkFailure += OnLapbLinkFailure;
            _lapb.OnLinkReset += OnLapbLinkReset;
            _statistics.WindowSize = options.ToLapbOptions().WindowSize;

            // The decoder drops frames with a bad FCS, runts and aborts, as clause 2.3.5.3 requires
            // (DeliverCorruptFrames is off by default).
            _decoder = new HdlcDecoder(_framing);
        }

        /// <summary>
        /// Raised with one X.25 packet for each in-order I frame. Raised with no lock held.
        /// </summary>
        public event EventHandler<byte[]>? PacketReceived;

        /// <summary>
        /// Raised with true when the data link becomes usable and with false when it stops being
        /// usable. Raised with no lock held.
        /// </summary>
        public event EventHandler<bool>? LinkStateChanged;

        /// <summary>
        /// Raised when LAPB reset the link: the sequence numbers went back to zero and the frames in flight
        /// were lost, for example because the peer sent a SABM on a link that was already set up. The link
        /// may still be up after it, in which case the packet layer has lost packets and must restart
        /// (X.25 4.6.2). Raised with no lock held.
        /// </summary>
        public event EventHandler? LinkReset;

        /// <summary>
        /// Raised with each LAPB frame (address, control and information, no FCS) that the line took off the wire
        /// with a good FCS and a good address, or that was given to <see cref="InjectFrame"/>. For frame views and
        /// packet histories. Raised with no lock held.
        /// </summary>
        public event EventHandler<LapbFrameEventArgs>? FrameReceived;

        /// <summary>
        /// Raised with each LAPB frame (address, control and information, no FCS) handed to the line for sending.
        /// Raised with no lock held.
        /// </summary>
        public event EventHandler<LapbFrameEventArgs>? FrameTransmitted;

        /// <summary>
        /// Raised when <see cref="State"/> moves, with the old and the new state. Raised with no lock held.
        /// </summary>
        public event EventHandler<LapbStateChangedEventArgs>? LapbStateChanged;

        /// <summary>
        /// The link state in the three-state view of the link layer: disconnected, connecting (a SABM is out
        /// and not yet answered, or crossing SABMs are not settled), data transfer, or disconnecting.
        /// </summary>
        public LapbState State
        {
            get
            {
                lock (_gate)
                {
                    return MapState();
                }
            }
        }

        /// <summary>
        /// True when the data link is set up in both directions and packets can be sent.
        /// </summary>
        public bool IsUp
        {
            get
            {
                lock (_gate)
                {
                    return _lapb.IsUp;
                }
            }
        }

        /// <summary>
        /// The role this side plays.
        /// </summary>
        public HdlcLapbLineRole Role
        {
            get { return _options.Role.GetValueOrDefault(); }
        }

        /// <summary>
        /// How many frames were dropped because their address was neither A nor B
        /// (X.25 2.3.5.3 e).
        /// </summary>
        public long InvalidAddressFrames
        {
            get { return System.Threading.Interlocked.Read(ref _invalidAddressFrames); }
        }

        /// <summary>
        /// The HDLC decoder counters: good frames, FCS errors, runts, aborts.
        /// </summary>
        public HdlcStatistics HdlcStatistics
        {
            get
            {
                lock (_gate)
                {
                    return _decoder.Statistics;
                }
            }
        }

        /// <summary>
        /// The LAPB counters and the sequence variables V(S), V(R) and V(A), as a copy.
        /// </summary>
        /// <returns>
        /// A new object holding the values at this moment.
        /// </returns>
        public LapbStatistics GetStatistics()
        {
            lock (_gate)
            {
                return new LapbStatistics
                {
                    VS = (byte)_lapb.SendVariable,
                    VR = (byte)_lapb.ReceiveVariable,
                    VA = (byte)_lapb.AcknowledgeVariable,
                    WindowSize = _statistics.WindowSize,
                    UnackedFrameCount = _lapb.Outstanding,
                    IFramesSent = _statistics.IFramesSent,
                    IFramesReceived = _statistics.IFramesReceived,
                    SFramesSent = _statistics.SFramesSent,
                    SFramesReceived = _statistics.SFramesReceived,
                    UFramesSent = _statistics.UFramesSent,
                    UFramesReceived = _statistics.UFramesReceived,
                    Retransmissions = _lapb.Retransmissions,
                    RejectionsSent = _lapb.RejectionsSent,
                    RejectionsReceived = _lapb.RejectionsReceived,
                    T1Timeouts = _lapb.T1Timeouts,
                    T2Timeouts = _lapb.T2Timeouts,
                    LinkResets = _lapb.LinkResets,
                };
            }
        }

        /// <summary>
        /// Sets the frame counters, the LAPB counters and the HDLC decoder counters back to zero. The link state and
        /// the sequence variables are not touched, so this can be called while the link is up.
        /// </summary>
        public void ResetStatistics()
        {
            lock (_gate)
            {
                _lapb.ResetCounters();
                _decoder.ResetStatistics();
                _statistics.IFramesSent = 0;
                _statistics.IFramesReceived = 0;
                _statistics.SFramesSent = 0;
                _statistics.SFramesReceived = 0;
                _statistics.UFramesSent = 0;
                _statistics.UFramesReceived = 0;
                System.Threading.Interlocked.Exchange(ref _invalidAddressFrames, 0);
            }
        }

        /// <summary>
        /// Drops the link to disconnected without telling the peer, throws away the frames not yet written
        /// and any half frame read so far. Used when the line under it went away or was replaced by a new
        /// one, so nothing from the old line reaches the new one. The counters are kept.
        /// </summary>
        public void Reset()
        {
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                _lapb.ForceDisconnected();
                _outbox.Clear();
                _decoder.Reset();
                NoteStateChange();
            }

            Flush();
        }

        /// <summary>
        /// Sends a SABM now to set the link up (X.25 2.4.4.1), whatever the options say about who starts. For a caller
        /// that sets the link up on its own command rather than when the line opens.
        /// </summary>
        public void Connect()
        {
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                _lapb.Connect(_clock());
                NoteStateChange();
            }

            Flush();
        }

        /// <summary>
        /// Sends a DISC to end the link (X.25 2.4.4.3) and waits for the peer's answer as LAPB does; unlike
        /// <see cref="Stop"/> it does not drop the link at once, because the line stays open.
        /// </summary>
        public void Disconnect()
        {
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                _lapb.Disconnect(_clock());
                NoteStateChange();
            }

            Flush();
        }

        /// <summary>
        /// Handles one LAPB frame (address, control and information, no FCS) as if it had come off the wire with a
        /// good FCS. For tests and tools.
        /// </summary>
        /// <param name="frame">
        /// The frame.
        /// </param>
        /// <param name="length">
        /// How many octets of <paramref name="frame"/> are the frame.
        /// </param>
        public void InjectFrame(byte[] frame, int length)
        {
            if (frame == null || length < 2 || length > frame.Length)
            {
                _logger.LogWarning("HdlcLapbLine[{Name}]: injected frame too short, not used", _name);
                return;
            }

            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                HandleBody(new ReadOnlySpan<byte>(frame, 0, length));
                NoteStateChange();
            }

            Flush();
        }

        /// <summary>
        /// Writes one LAPB frame (address, control and information, no FCS) to the line as it is, with framing and
        /// FCS added, outside the LAPB state machine. For tests and tools: LAPB does not know the frame was sent.
        /// </summary>
        /// <param name="frame">
        /// The frame.
        /// </param>
        /// <param name="length">
        /// How many octets of <paramref name="frame"/> are the frame.
        /// </param>
        public void SendFrame(byte[] frame, int length)
        {
            if (frame == null || length < 2 || length > frame.Length)
            {
                _logger.LogWarning("HdlcLapbLine[{Name}]: frame to send too short, not sent", _name);
                return;
            }

            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                byte[] copy = new byte[length];
                Array.Copy(frame, 0, copy, 0, length);
                QueueForWire(copy);
            }

            Flush();
        }

        /// <summary>
        /// Starts the link. When the options say to initiate, a SABM with P=1 goes out now
        /// (X.25 2.4.4.1); otherwise nothing is sent and the peer's SABM is awaited.
        /// </summary>
        public void Start()
        {
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                if (_options.InitiateLinkSetup == true)
                {
                    _lapb.Connect(_clock());
                }

                NoteStateChange();
            }

            Flush();
        }

        /// <summary>
        /// Stops the link. A set up link is disconnected with a DISC (X.25 2.4.4.3) and then dropped
        /// without waiting for the answer, because the line is being closed.
        /// </summary>
        public void Stop()
        {
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                if (_lapb.State != LapbLayerState.Disconnected)
                {
                    _lapb.Disconnect(_clock());
                }

                // Nothing will answer the DISC once the line is closed.
                _lapb.ForceDisconnected();
                NoteStateChange();
            }

            Flush();
        }

        /// <summary>
        /// Takes bytes read from the line. A read may hold part of a frame or several frames.
        /// </summary>
        /// <param name="data">
        /// The bytes.
        /// </param>
        /// <param name="length">
        /// How many bytes of <paramref name="data"/> to use.
        /// </param>
        public void Feed(byte[] data, int length)
        {
            if (data == null || length <= 0)
            {
                return;
            }

            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                ReadOnlySpan<byte> input = new ReadOnlySpan<byte>(data, 0, Math.Min(length, data.Length));
                int offset = 0;
                while (offset < input.Length)
                {
                    HdlcDecodeStatus status = _decoder.Decode(input.Slice(offset), out int consumed);
                    offset += consumed;

                    if (status == HdlcDecodeStatus.NeedMoreData)
                    {
                        break;
                    }

                    if (status == HdlcDecodeStatus.FrameComplete)
                    {
                        HandleFrame(_decoder.Frame);
                    }
                    else
                    {
                        // BadFcs is not delivered with these options, so what is left is a runt, an
                        // overlong frame or an abort. All are dropped with no action (2.3.5.3).
                        _logger.LogDebug("HdlcLapbLine[{Name}]: frame dropped ({Status})", _name, status);
                    }
                }

                NoteStateChange();
            }

            Flush();
        }

        /// <summary>
        /// Puts one X.25 packet into an I frame.
        /// </summary>
        /// <param name="packet">
        /// The whole X.25 packet.
        /// </param>
        /// <returns>
        /// True when the packet was handed to LAPB. False when the data link is not set up.
        /// </returns>
        public bool SendPacket(byte[] packet)
        {
            if (packet == null || packet.Length == 0)
            {
                return false;
            }

            lock (_gate)
            {
                if (_disposed || !_lapb.IsUp)
                {
                    return false;
                }

                try
                {
                    _lapb.SendInformation(packet, _clock());
                }
                catch (InvalidOperationException ex)
                {
                    // The state changed between the test above and the send; the layer refuses.
                    _logger.LogDebug(ex, "HdlcLapbLine[{Name}]: packet refused, link not connected", _name);
                    return false;
                }

                NoteStateChange();
            }

            Flush();
            return true;
        }

        /// <summary>
        /// Moves the LAPB timers (T1, T2, T3) on to the time the clock gives now.
        /// </summary>
        public void Tick()
        {
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                _lapb.Tick(_clock());
                NoteStateChange();
            }

            Flush();
        }

        /// <summary>
        /// Stops using the link. The decoder buffer is returned.
        /// </summary>
        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                _decoder.Dispose();
            }
        }

        // ------------------------------------------------------------------ inside the lock

        /// <summary>
        /// Handles one frame the decoder says is whole and has a good FCS: it holds address,
        /// control, information and the two FCS octets.
        /// </summary>
        private void HandleFrame(ReadOnlySpan<byte> frameWithFcs)
        {
            // Strip the two FCS octets; the layer above wants address, control and information.
            int bodyLength = frameWithFcs.Length - 2;
            if (bodyLength < 2)
            {
                return;
            }

            byte address = frameWithFcs[0];

            // X.25 2.3.5.3 e): a frame with an address other than A or B (single link operation)
            // is invalid, and an invalid frame is discarded with no action.
            if (address != AddressA && address != AddressB)
            {
                System.Threading.Interlocked.Increment(ref _invalidAddressFrames);
                _logger.LogDebug("HdlcLapbLine[{Name}]: frame with address 0x{Address:X2} dropped (neither A nor B)", _name, address);
                return;
            }

            HandleBody(frameWithFcs.Slice(0, bodyLength));
        }

        /// <summary>
        /// Gives one frame with a good address (address, control, information) to LAPB. Called with the lock held.
        /// </summary>
        private void HandleBody(ReadOnlySpan<byte> body)
        {
            byte[] bytes = body.ToArray();
            LapbFrame frame;
            try
            {
                frame = new LapbFrame(bytes);
            }
            catch (ArgumentException ex)
            {
                _logger.LogDebug("HdlcLapbLine[{Name}]: frame LAPB cannot read dropped: {Reason}", _name, ex.Message);
                return;
            }

            CountFrame(bytes[1], received: true);
            _frameEvents.Enqueue(new FrameNote(bytes, received: true));
            _lapb.OnFrameReceived(frame, _clock());
        }

        private void OnLapbTransmit(byte[] lapbBody)
        {
            // Called from inside the layer, so only queued here. The FCS and the flags are added by
            // the encoder (X.25 2.2.7.4 and 2.2.1).
            CountFrame(lapbBody.Length > 1 ? lapbBody[1] : (byte)0, received: false);
            QueueForWire(lapbBody);
        }

        /// <summary>
        /// Frames one LAPB frame and queues it for the line, and queues the frame event. Called with the lock held.
        /// </summary>
        private void QueueForWire(byte[] lapbBody)
        {
            _frameEvents.Enqueue(new FrameNote(lapbBody, received: false));
            _outbox.Enqueue(HdlcEncoder.Encode(lapbBody, _framing));
        }

        private void OnLapbInformation(ReadOnlyMemory<byte> info)
        {
            _stepEvents.Add(OwnerEvent.ForPacket(info.ToArray()));
        }

        private void OnLapbLinkFailure(string reason)
        {
            _logger.LogWarning("HdlcLapbLine[{Name}]: data link failed: {Reason}", _name, reason);
        }

        private void OnLapbLinkReset()
        {
            _logger.LogWarning("HdlcLapbLine[{Name}]: link reset (sequence numbers back to zero, frames in flight lost)", _name);
            _stepEvents.Add(OwnerEvent.ForReset());
        }

        private void CountFrame(byte control, bool received)
        {
            LapbFrameType type = LapbFrameUtils.DetectFrameType(control);
            if (type == LapbFrameType.Information)
            {
                if (received) { _statistics.IFramesReceived++; } else { _statistics.IFramesSent++; }
            }
            else if (type == LapbFrameType.Supervisory)
            {
                if (received) { _statistics.SFramesReceived++; } else { _statistics.SFramesSent++; }
            }
            else
            {
                if (received) { _statistics.UFramesReceived++; } else { _statistics.UFramesSent++; }
            }
        }

        /// <summary>
        /// Maps the layer's state onto the link layer's three-state view. Called with the lock held.
        /// </summary>
        /// <remarks>
        /// Connected is not yet data transfer while our own SABM still waits for its UA (the layer's IsUp).
        /// X.25 2.4.5.11.1: with crossing SABMs a station enters information transfer on the UA to its SABM
        /// or when T1 runs out. The switch's LAPB station maps it the same way.
        /// </remarks>
        private LapbState MapState()
        {
            return _lapb.State switch
            {
                LapbLayerState.Connected => _lapb.IsUp ? LapbState.DataTransfer : LapbState.Connecting,
                LapbLayerState.SabmSent => LapbState.Connecting,
                LapbLayerState.DiscSent => LapbState.Disconnecting,
                _ => LapbState.Disconnected,
            };
        }

        /// <summary>
        /// Queues a link state event when <see cref="LapbLayer.IsUp"/> changed since the last look.
        /// Called with the lock held after every step that can change it.
        /// </summary>
        /// <remarks>
        /// Also moves the step's packets and resets to the owner's queue, in the order they happened. Where the link
        /// state change of the step goes among them: a link that came UP is told first, so a packet is never
        /// delivered for a link the packet layer has not been told is up (I frames are only taken in data transfer,
        /// so every packet of the step came after the link was up); a link that went DOWN is told last, after the
        /// packets that were received while it was still up.
        /// </remarks>
        private void NoteStateChange()
        {
            LapbStateChangedEventArgs? lapbState = null;
            LapbState mapped = MapState();
            if (mapped != _lastMapped)
            {
                lapbState = new LapbStateChangedEventArgs { OldState = _lastMapped, NewState = mapped };
                _lastMapped = mapped;
            }

            bool up = _lapb.IsUp;
            bool upChanged = up != _lastUp;
            _lastUp = up;

            if (upChanged && up)
            {
                QueueLinkState(lapbState, up);
            }
            else if (!upChanged && lapbState != null)
            {
                _ownerEvents.Enqueue(OwnerEvent.ForLapbState(lapbState));
            }

            for (int i = 0; i < _stepEvents.Count; i++)
            {
                // A reset counted in this same step is already said by the link going down or up: the
                // owner starts its packet layer again on that, and raising the reset as well made it
                // restart twice (2026-12-13, trunk test AOneSidedReset: FRMR_SENT seen as down, the
                // peer's SABM as up, then the reset; the DCE ended in a restart with cause 01).
                if (upChanged && _stepEvents[i].Kind == OwnerEventKind.Reset)
                {
                    continue;
                }

                _ownerEvents.Enqueue(_stepEvents[i]);
            }

            _stepEvents.Clear();

            if (upChanged && !up)
            {
                QueueLinkState(lapbState, up);
            }
        }

        /// <summary>
        /// Queues the LAPB state change, when there is one, and then the link up or down. Called with the lock held.
        /// </summary>
        private void QueueLinkState(LapbStateChangedEventArgs? lapbState, bool up)
        {
            if (lapbState != null)
            {
                _ownerEvents.Enqueue(OwnerEvent.ForLapbState(lapbState));
            }

            _ownerEvents.Enqueue(OwnerEvent.ForLinkState(up));
        }

        // ------------------------------------------------------------------ outside the lock

        /// <summary>
        /// Sends what the locked code queued: the owner's events (link up or down, LAPB state, link
        /// resets, packets) in the order they happened, the frame notes, then the frames for the wire.
        /// A packet is never delivered for a link the packet layer has not been told is up, because
        /// <see cref="NoteStateChange"/> queues a link that came up ahead of the packets of its step.
        /// Runs with the lock free.
        /// </summary>
        /// <remarks>
        /// Only one thread flushes at a time, and a call made while a flush is running (from a
        /// handler that answers a packet, or from a loopback peer that answers a write) returns at
        /// once: the running flush finds what it queued on its next turn round the loop. That keeps
        /// the packet layer from being handed packet two while it is still handling packet one, and
        /// keeps frames in the order the LAPB layer produced them.
        /// </remarks>
        private void Flush()
        {
            lock (_gate)
            {
                if (_flushing)
                {
                    return;
                }

                _flushing = true;
            }

            try
            {
                while (true)
                {
                    byte[]? bytes = null;
                    byte[]? packet = null;
                    bool hasState = false;
                    bool state = false;
                    bool linkReset = false;
                    LapbStateChangedEventArgs? lapbState = null;
                    FrameNote? frameNote = null;

                    lock (_gate)
                    {
                        // The owner's events go strictly in the order they happened. A link change or a reset at
                        // the front goes before the frame notes, as it always did; a packet at the front waits
                        // until the frame notes queued so far are out, as it always did.
                        bool ownerFirst = _ownerEvents.Count > 0
                            && (_ownerEvents.Peek().Kind != OwnerEventKind.Packet || _frameEvents.Count == 0);
                        if (ownerFirst)
                        {
                            OwnerEvent next = _ownerEvents.Dequeue();
                            switch (next.Kind)
                            {
                                case OwnerEventKind.LinkState:
                                    hasState = true;
                                    state = next.Up;
                                    break;
                                case OwnerEventKind.LapbState:
                                    lapbState = next.LapbState;
                                    break;
                                case OwnerEventKind.Reset:
                                    linkReset = true;
                                    break;
                                default:
                                    packet = next.Packet;
                                    break;
                            }
                        }
                        else if (_frameEvents.Count > 0)
                        {
                            frameNote = _frameEvents.Dequeue();
                        }
                        else if (_outbox.Count > 0)
                        {
                            bytes = _outbox.Dequeue();
                        }
                        else
                        {
                            _flushing = false;
                            return;
                        }
                    }

                    if (hasState)
                    {
                        Raise(LinkStateChanged, state);
                    }
                    else if (lapbState != null)
                    {
                        Raise(LapbStateChanged, lapbState);
                    }
                    else if (frameNote != null)
                    {
                        EventHandler<LapbFrameEventArgs>? frameHandler = frameNote.Received ? FrameReceived : FrameTransmitted;
                        if (frameHandler != null)
                        {
                            Raise(frameHandler, LapbStation.Describe(frameNote.Body, frameNote.Body.Length,
                                frameNote.Received ? FrameDirection.Receive : FrameDirection.Transmit));
                        }
                    }
                    else if (linkReset)
                    {
                        EventHandler? handler = LinkReset;
                        if (handler != null)
                        {
                            try
                            {
                                handler(this, EventArgs.Empty);
                            }
                            catch (Exception ex)
                            {
                                _logger.LogError(ex, "HdlcLapbLine[{Name}]: a link reset handler threw", _name);
                            }
                        }
                    }
                    else if (packet != null)
                    {
                        Raise(PacketReceived, packet);
                    }
                    else if (bytes != null)
                    {
                        bool taken = false;
                        try
                        {
                            taken = _write(bytes);
                        }
                        catch (Exception ex)
                        {
                            _logger.LogError(ex, "HdlcLapbLine[{Name}]: write to the line failed", _name);
                        }

                        if (!taken)
                        {
                            // LAPB recovers a lost frame with T1, so this is a log line, not a stop.
                            _logger.LogWarning("HdlcLapbLine[{Name}]: the line did not take a {Length} byte frame", _name, bytes.Length);
                        }
                    }
                }
            }
            catch
            {
                lock (_gate)
                {
                    _flushing = false;
                }

                throw;
            }
        }

        private void Raise<T>(EventHandler<T>? handler, T value)
        {
            if (handler == null)
            {
                return;
            }

            try
            {
                handler(this, value);
            }
            catch (Exception ex)
            {
                // A handler that throws must not stop the read thread of the serial port.
                _logger.LogError(ex, "HdlcLapbLine[{Name}]: an event handler threw", _name);
            }
        }

        /// <summary>
        /// One frame waiting to be shown to the frame listeners.
        /// </summary>
        /// <summary>
        /// What kind of thing the owner is told.
        /// </summary>
        private enum OwnerEventKind
        {
            Packet,
            LinkState,
            LapbState,
            Reset,
        }

        /// <summary>
        /// One thing the owner is told: a packet, the link up or down, a LAPB state change, or a link reset.
        /// </summary>
        private readonly struct OwnerEvent
        {
            private OwnerEvent(OwnerEventKind kind, byte[]? packet, bool up, LapbStateChangedEventArgs? lapbState)
            {
                Kind = kind;
                Packet = packet;
                Up = up;
                LapbState = lapbState;
            }

            public OwnerEventKind Kind { get; }

            public byte[]? Packet { get; }

            public bool Up { get; }

            public LapbStateChangedEventArgs? LapbState { get; }

            public static OwnerEvent ForPacket(byte[] packet) => new OwnerEvent(OwnerEventKind.Packet, packet, false, null);

            public static OwnerEvent ForLinkState(bool up) => new OwnerEvent(OwnerEventKind.LinkState, null, up, null);

            public static OwnerEvent ForLapbState(LapbStateChangedEventArgs lapbState) => new OwnerEvent(OwnerEventKind.LapbState, null, false, lapbState);

            public static OwnerEvent ForReset() => new OwnerEvent(OwnerEventKind.Reset, null, false, null);
        }

        private sealed class FrameNote
        {
            public FrameNote(byte[] body, bool received)
            {
                Body = body;
                Received = received;
            }

            public byte[] Body { get; }

            public bool Received { get; }
        }
    }
}
