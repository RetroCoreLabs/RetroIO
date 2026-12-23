//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Threading;

using RetroIO.Protocols.Xmsg.Node.Seam;

namespace RetroIO.Protocols.Xmsg.Plugins.Server
{
    /// <summary>
    /// Several links to the SAME peer machine, shown to the node as one link: the node sends on one
    /// link at a time, takes frames from all of them, and moves to another link when the one it
    /// sends on goes down.
    /// </summary>
    /// <remarks>
    /// <para><b>What ND's XMSG does, and where it says so</b></para>
    /// <para>
    /// The X-MESSAGE version L release notes (ND-210373L, section 1 and sections 5.7/5.8) say that
    /// when an HDLC or Megalink link is started, every other HDLC or Megalink link to the same
    /// neighbour system becomes its ALTERNATIVE link; the main link carries the traffic, and when it
    /// is stopped by fatal errors the datagrams set up for (re)transmission on it are re-routed by
    /// the link layer onto a running alternative link at once. XROUT's XSLSY answer (section 7.7)
    /// keeps ONE send and ONE receive sequence number per remote system, and one current link per
    /// system, with counts of how many WAN and LAN links reach it. So the datagram sequence belongs
    /// to the system, not to the link: that is why one node (one sequence per peer) sits on top of
    /// all the links here.
    /// </para>
    /// <para><b>What is OUR rule, not measured</b></para>
    /// <para>
    /// The sources do not say which link is the main one when an Ethernet link and HDLC lines reach
    /// the same system, whether a frame arriving on a link other than the main one is taken, or
    /// whether the main link is taken back when it comes up again. Our rule, the narrowest safe
    /// one: links are tried in the order they were added (the service adds Ethernet, then HDLC over
    /// TCP, then HDLC on a serial port); the node sends on the first one that is up and STAYS on it
    /// until it goes down (no switching back, so frames are never split over two links while both
    /// work); a frame arriving on ANY link is taken; and when the sending link goes down, the frames
    /// still waiting for it here move to the next link that is up. Frames already handed to LAPB on
    /// a line that drops are not moved (LAPB keeps them inside). Written up as unmeasured in RetroIO
    /// <c>src/BUGS.md</c>.
    /// </para>
    /// <para><b>Threads</b></para>
    /// <para>
    /// <see cref="SendData"/> may be called from the node's pump thread while links come and go on
    /// their own threads, so choosing the link and attaching or detaching one share one lock. A link
    /// that must only be touched from its own loop (the LAPB adapter) is added with
    /// <c>sendOnItsOwnThread</c>: frames for it are copied into pooled buffers and queued, and its
    /// loop sends them with <see cref="SendQueued"/>.
    /// </para>
    /// </remarks>
    public sealed class MultiPathLink : ILink
    {
        private readonly object _gate = new object();
        private readonly Path[] _paths;
        private readonly string _name;
        private int _count;
        private int _sending = -1;

        /// <summary>
        /// Initialises an empty set; add the links with <see cref="AddPath(string, XmsgLinkKind, bool, Func{bool})"/>.
        /// </summary>
        /// <param name="name">
        /// The name the node sees, for the log.
        /// </param>
        /// <param name="capacity">
        /// The most links that will be added.
        /// </param>
        public MultiPathLink(string name, int capacity)
        {
            _name = name ?? throw new ArgumentNullException(nameof(name));
            _paths = new Path[capacity];
        }

        /// <inheritdoc/>
        public event LinkPayloadReceived? PayloadReceived;

        /// <inheritdoc/>
        public event LinkStatusChanged? StatusChanged;

        /// <summary>
        /// Gets or sets where the set writes a line when the sending link changes or a frame cannot go.
        /// </summary>
        public XmsgLogHandler? Log { get; set; }

        /// <summary>
        /// Gets or sets where every frame sent and received on any path is recorded, or null (the
        /// default) to record nothing. Off costs one null test per frame.
        /// </summary>
        public XmsgFrameLog? FrameLog { get; set; }

        /// <inheritdoc/>
        public string Name
        {
            get { return _name; }
        }

        /// <summary>
        /// Gets <see cref="LinkStatus.Active"/> while at least one link is up, otherwise
        /// <see cref="LinkStatus.Starting"/>.
        /// </summary>
        public LinkStatus Status
        {
            get
            {
                lock (_gate)
                {
                    for (int i = 0; i < _count; i++)
                    {
                        if (IsUp(_paths[i]))
                        {
                            return LinkStatus.Active;
                        }
                    }
                }

                return LinkStatus.Starting;
            }
        }

        /// <summary>
        /// Gets the name of the path the next frame would go on: the one sent on now while it is up, else the first path
        /// that is up; null when none is up. Reading it chooses nothing.
        /// </summary>
        public string? NextPathName
        {
            get
            {
                lock (_gate)
                {
                    if (_sending >= 0 && IsUp(_paths[_sending]))
                    {
                        return _paths[_sending].Name;
                    }

                    for (int i = 0; i < _count; i++)
                    {
                        if (IsUp(_paths[i]))
                        {
                            return _paths[i].Name;
                        }
                    }

                    return null;
                }
            }
        }

        /// <summary>
        /// Gets the name of the link frames are sent on now, or null when none has been chosen or
        /// none is up.
        /// </summary>
        public string? SendingPathName
        {
            get
            {
                lock (_gate)
                {
                    return _sending >= 0 && IsUp(_paths[_sending]) ? _paths[_sending].Name : null;
                }
            }
        }

        /// <summary>
        /// Adds one path. Paths are tried for sending in the order they are added.
        /// </summary>
        /// <param name="name">
        /// The path in words, for the log.
        /// </param>
        /// <param name="sendOnItsOwnThread">
        /// True when frames for this path must be queued and sent by its own loop through
        /// <see cref="SendQueued"/>; false when <see cref="ILink.SendData"/> may be called from any thread.
        /// </param>
        /// <param name="isReachable">
        /// An extra test that the path can carry frames now, beside its link being
        /// <see cref="LinkStatus.Active"/>, or null for none.
        /// </param>
        /// <returns>
        /// The path's number, for <see cref="Attach"/>, <see cref="Detach"/> and <see cref="SendQueued"/>.
        /// </returns>
        public int AddPath(string name, bool sendOnItsOwnThread, Func<bool>? isReachable)
        {
            return AddPath(name, XmsgLinkKind.Other, sendOnItsOwnThread, isReachable);
        }

        /// <summary>
        /// Adds one path of a known kind, named in the frame log. Paths are tried for sending in the
        /// order they are added.
        /// </summary>
        /// <param name="name">
        /// The path in words, for the log.
        /// </param>
        /// <param name="kind">
        /// The kind of link, written in the frame log (<see cref="FrameLog"/>).
        /// </param>
        /// <param name="sendOnItsOwnThread">
        /// True when frames for this path must be queued and sent by its own loop through
        /// <see cref="SendQueued"/>; false when <see cref="ILink.SendData"/> may be called from any thread.
        /// </param>
        /// <param name="isReachable">
        /// An extra test that the path can carry frames now, beside its link being
        /// <see cref="LinkStatus.Active"/>, or null for none.
        /// </param>
        /// <returns>
        /// The path's number, for <see cref="Attach"/>, <see cref="Detach"/> and <see cref="SendQueued"/>.
        /// </returns>
        public int AddPath(string name, XmsgLinkKind kind, bool sendOnItsOwnThread, Func<bool>? isReachable)
        {
            lock (_gate)
            {
                if (_count == _paths.Length)
                {
                    throw new InvalidOperationException("No room for another path.");
                }

                _paths[_count] = new Path(name, kind, sendOnItsOwnThread, isReachable);
                _count++;
                return _count - 1;
            }
        }

        /// <summary>
        /// Gives a path for a line that comes and goes: a free path of the same kind when there is one, else a new one.
        /// </summary>
        /// <param name="name">
        /// The path's name, for the log; it replaces the old name of a path used again.
        /// </param>
        /// <param name="kind">
        /// The kind of line, for the frame log.
        /// </param>
        /// <param name="sendOnItsOwnThread">
        /// True when frames for this path are queued and sent from the line's own loop (<see cref="SendQueued"/>).
        /// </param>
        /// <returns>
        /// The path's number, for <see cref="Attach"/> and <see cref="Detach"/>.
        /// </returns>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="name"/> is null.
        /// </exception>
        /// <exception cref="InvalidOperationException">
        /// Thrown when no path is free and there is no room for another.
        /// </exception>
        public int ClaimPath(string name, XmsgLinkKind kind, bool sendOnItsOwnThread)
        {
            if (name == null)
            {
                throw new ArgumentNullException(nameof(name));
            }

            lock (_gate)
            {
                // A slot of the same kind whose line has gone is used again, so a machine that calls,
                // hangs up and calls again for a whole day does not run out of slots. Detach has
                // already moved or dropped what was waiting in it.
                for (int i = 0; i < _count; i++)
                {
                    if (_paths[i].Link == null && _paths[i].Kind == kind && _paths[i].Queue.IsEmpty)
                    {
                        _paths[i] = new Path(name, kind, sendOnItsOwnThread, null);
                        return i;
                    }
                }

                if (_count == _paths.Length)
                {
                    throw new InvalidOperationException("No room for another path.");
                }

                _paths[_count] = new Path(name, kind, sendOnItsOwnThread, null);
                _count++;
                return _count - 1;
            }
        }

        /// <summary>
        /// Gets a value indicating whether a line of a given kind is attached to this peer now.
        /// </summary>
        /// <param name="kind">
        /// The kind of line.
        /// </param>
        /// <returns>
        /// True when a path of that kind has a line attached.
        /// </returns>
        public bool HasAttached(XmsgLinkKind kind)
        {
            lock (_gate)
            {
                for (int i = 0; i < _count; i++)
                {
                    if (_paths[i].Link != null && _paths[i].Kind == kind)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        /// <summary>
        /// Puts a link on a path: its frames go up to the node from now on, and it can be chosen
        /// for sending once it is up.
        /// </summary>
        /// <param name="path">
        /// The path's number from <see cref="AddPath(string, XmsgLinkKind, bool, Func{bool})"/> or <see cref="ClaimPath"/>.
        /// </param>
        /// <param name="link">
        /// The link.
        /// </param>
        public void Attach(int path, ILink link)
        {
            if (link == null)
            {
                throw new ArgumentNullException(nameof(link));
            }

            link.PayloadReceived += OnPayloadReceived;
            link.StatusChanged += OnStatusChanged;
            lock (_gate)
            {
                _paths[path].Link = link;
            }
        }

        /// <summary>
        /// Takes the link off a path (its line closed). The frames still queued for it move to the
        /// next path that is up, or are dropped with a log line when none is.
        /// </summary>
        /// <param name="path">
        /// The path's number from <see cref="AddPath(string, XmsgLinkKind, bool, Func{bool})"/>.
        /// </param>
        public void Detach(int path)
        {
            ILink? link;
            lock (_gate)
            {
                link = _paths[path].Link;
                _paths[path].Link = null;
                if (_sending == path)
                {
                    _sending = -1;
                }
            }

            if (link != null)
            {
                link.PayloadReceived -= OnPayloadReceived;
                link.StatusChanged -= OnStatusChanged;
            }

            // Moved through SendData, so they take the same choice of path as a new frame.
            ConcurrentQueue<Pending> queue = _paths[path].Queue;
            int moved = 0;
            int lost = 0;
            while (queue.TryDequeue(out Pending pending))
            {
                bool sent = SendData(new ReadOnlySpan<byte>(pending.Buffer, 0, pending.Length));
                ArrayPool<byte>.Shared.Return(pending.Buffer);
                if (sent)
                {
                    moved++;
                }
                else
                {
                    lost++;
                }
            }

            if (moved > 0 || lost > 0)
            {
                Log?.Invoke($"[link] {_paths[path].Name} closed: {moved} waiting frame(s) moved to another path, {lost} dropped (no other path up)");
            }
        }

        /// <summary>
        /// Sends the frames queued for a path. Called by that path's own loop only.
        /// </summary>
        /// <param name="path">
        /// The path's number from <see cref="AddPath(string, XmsgLinkKind, bool, Func{bool})"/>.
        /// </param>
        /// <returns>
        /// The number of frames handed to the link.
        /// </returns>
        public int SendQueued(int path)
        {
            ILink? link;
            lock (_gate)
            {
                link = _paths[path].Link;
            }

            if (link == null || link.Status != LinkStatus.Active)
            {
                // Kept for now: they move to another path when this one is detached.
                return 0;
            }

            ConcurrentQueue<Pending> queue = _paths[path].Queue;
            int sent = 0;
            XmsgFrameLog? frameLog = FrameLog;
            while (queue.TryDequeue(out Pending pending))
            {
                // Recorded where the frame is handed to the line, so a frame moved to another path
                // is recorded once, on the path that took it.
                frameLog?.Record(_paths[path].Kind, true, new ReadOnlySpan<byte>(pending.Buffer, 0, pending.Length));
                if (link.SendData(new ReadOnlySpan<byte>(pending.Buffer, 0, pending.Length)))
                {
                    _paths[path].CountSent();
                }

                ArrayPool<byte>.Shared.Return(pending.Buffer);
                sent++;
            }

            return sent;
        }

        /// <summary>
        /// Gets the number of frames queued for a path and not yet sent.
        /// </summary>
        /// <param name="path">
        /// The path's number from <see cref="AddPath(string, XmsgLinkKind, bool, Func{bool})"/>.
        /// </param>
        /// <returns>
        /// The number of frames.
        /// </returns>
        public int QueuedFrames(int path)
        {
            return _paths[path].Queue.Count;
        }

        /// <summary>
        /// Takes a snapshot of every path: its kind, whether it is up, its link, and how many
        /// frames it has carried each way. Read by the TAD terminal's <c>xmsg</c> command.
        /// </summary>
        /// <returns>
        /// One entry per path, in the order the paths were added.
        /// </returns>
        public MultiPathCounters[] DescribePaths()
        {
            lock (_gate)
            {
                MultiPathCounters[] result = new MultiPathCounters[_count];
                for (int i = 0; i < _count; i++)
                {
                    Path path = _paths[i];
                    result[i] = new MultiPathCounters(
                        path.Name, path.Kind, IsUp(path), path.Link, path.FramesSent, path.FramesReceived);
                }

                return result;
            }
        }

        /// <inheritdoc/>
        public bool Start()
        {
            // The service starts and stops each link itself.
            return true;
        }

        /// <inheritdoc/>
        public void Stop()
        {
        }

        /// <summary>
        /// Sends one frame on the path chosen by the rule in the class remarks.
        /// </summary>
        /// <param name="payload">
        /// The frame.
        /// </param>
        /// <returns>
        /// True when a path took the frame; false when no path is up (logged).
        /// </returns>
        public bool SendData(ReadOnlySpan<byte> payload)
        {
            lock (_gate)
            {
                int chosen = ChooseLocked();
                if (chosen < 0)
                {
                    Log?.Invoke($"[link] {_name}: frame of {payload.Length} bytes not sent, no path to the peer is up");
                    return false;
                }

                Path path = _paths[chosen];
                if (!path.SendOnItsOwnThread)
                {
                    FrameLog?.Record(path.Kind, true, payload);
                    bool taken = path.Link!.SendData(payload);
                    if (taken)
                    {
                        // Counted where the frame is handed to the line, as the frame log records it.
                        path.CountSent();
                    }

                    return taken;
                }

                byte[] copy = ArrayPool<byte>.Shared.Rent(payload.Length);
                payload.CopyTo(copy);
                path.Queue.Enqueue(new Pending(copy, payload.Length));
                return true;
            }
        }

        /// <inheritdoc/>
        public void Dispose()
        {
            for (int i = 0; i < _count; i++)
            {
                ConcurrentQueue<Pending> queue = _paths[i].Queue;
                while (queue.TryDequeue(out Pending pending))
                {
                    ArrayPool<byte>.Shared.Return(pending.Buffer);
                }
            }
        }

        /// <summary>
        /// Keeps the current sending path while it is up; otherwise picks the first path that is
        /// up, and says so when that is a change. Called with the lock held.
        /// </summary>
        /// <returns>
        /// The path's number, or -1 when none is up.
        /// </returns>
        private int ChooseLocked()
        {
            if (_sending >= 0 && IsUp(_paths[_sending]))
            {
                return _sending;
            }

            int before = _sending;
            _sending = -1;
            for (int i = 0; i < _count; i++)
            {
                if (IsUp(_paths[i]))
                {
                    _sending = i;
                    break;
                }
            }

            if (_sending >= 0 && _sending != before)
            {
                Log?.Invoke(before < 0
                    ? $"[link] {_name}: sending to the peer on {_paths[_sending].Name}"
                    : $"[link] {_name}: {_paths[before].Name} is down; sending to the peer on {_paths[_sending].Name} now");
            }

            return _sending;
        }

        /// <summary>
        /// Tells whether a path can carry frames now.
        /// </summary>
        /// <param name="path">
        /// The path.
        /// </param>
        /// <returns>
        /// True when it has a link that is Active and passes the path's extra test.
        /// </returns>
        private static bool IsUp(Path path)
        {
            ILink? link = path.Link;
            return link != null && link.Status == LinkStatus.Active && (path.IsReachable == null || path.IsReachable());
        }

        /// <summary>
        /// Hands over a frame the link received before it was attached, exactly as if it had come in now.
        /// </summary>
        /// <param name="link">
        /// The attached link the frame came in on.
        /// </param>
        /// <param name="payload">
        /// The frame buffer.
        /// </param>
        /// <param name="length">
        /// The number of valid bytes.
        /// </param>
        internal void Deliver(ILink link, byte[] payload, int length)
        {
            OnPayloadReceived(link, payload, length);
        }

        /// <summary>
        /// Passes a frame from any path up to the node.
        /// </summary>
        /// <param name="link">
        /// The path's link.
        /// </param>
        /// <param name="payload">
        /// The frame buffer.
        /// </param>
        /// <param name="length">
        /// The number of valid bytes.
        /// </param>
        private void OnPayloadReceived(ILink link, byte[] payload, int length)
        {
            XmsgFrameLog? frameLog = FrameLog;
            if (frameLog != null)
            {
                frameLog.Record(KindOf(link), false, new ReadOnlySpan<byte>(payload, 0, length));
            }

            Path? from = PathOf(link);
            if (from != null)
            {
                from.CountReceived();
            }

            PayloadReceived?.Invoke(this, payload, length);
        }

        /// <summary>
        /// Finds the path a link is on.
        /// </summary>
        /// <param name="link">
        /// The link.
        /// </param>
        /// <returns>
        /// The path, or null when the link is on no path.
        /// </returns>
        private Path? PathOf(ILink link)
        {
            // Read without the lock, for the same reason as KindOf: a path slot, once filled, stays.
            int count = _count;
            for (int i = 0; i < count; i++)
            {
                Path? path = _paths[i];
                if (path != null && ReferenceEquals(path.Link, link))
                {
                    return path;
                }
            }

            return null;
        }

        /// <summary>
        /// Finds the kind of the path a link is on.
        /// </summary>
        /// <param name="link">
        /// The link.
        /// </param>
        /// <returns>
        /// The path's kind, or <see cref="XmsgLinkKind.Other"/> when the link is on no path.
        /// </returns>
        private XmsgLinkKind KindOf(ILink link)
        {
            // A few paths at most; read without the lock, because a path's kind never changes (ClaimPath reuses a slot
            // only for a link of the same kind).
            int count = _count;
            for (int i = 0; i < count; i++)
            {
                Path? path = _paths[i];
                if (path != null && ReferenceEquals(path.Link, link))
                {
                    return path.Kind;
                }
            }

            return XmsgLinkKind.Other;
        }

        /// <summary>
        /// Passes a path's status change on, naming the path in the reason.
        /// </summary>
        /// <param name="link">
        /// The path's link.
        /// </param>
        /// <param name="oldStatus">
        /// The status before.
        /// </param>
        /// <param name="newStatus">
        /// The status now.
        /// </param>
        /// <param name="reason">
        /// Why it changed.
        /// </param>
        private void OnStatusChanged(ILink link, LinkStatus oldStatus, LinkStatus newStatus, string reason)
        {
            StatusChanged?.Invoke(this, oldStatus, newStatus, link.Name + ": " + reason);
        }

        /// <summary>
        /// One frame waiting for a path's own loop.
        /// </summary>
        private readonly struct Pending
        {
            /// <summary>
            /// Initialises the entry.
            /// </summary>
            /// <param name="buffer">
            /// A pooled copy of the frame; may be longer than <paramref name="length"/>.
            /// </param>
            /// <param name="length">
            /// The number of valid bytes.
            /// </param>
            public Pending(byte[] buffer, int length)
            {
                Buffer = buffer;
                Length = length;
            }

            /// <summary>
            /// Gets the pooled copy of the frame.
            /// </summary>
            public byte[] Buffer { get; }

            /// <summary>
            /// Gets the number of valid bytes.
            /// </summary>
            public int Length { get; }
        }

        /// <summary>
        /// One path to the peer.
        /// </summary>
        private sealed class Path
        {
            /// <summary>
            /// Initialises the path, with no link on it yet.
            /// </summary>
            /// <param name="name">
            /// The path in words.
            /// </param>
            /// <param name="kind">
            /// The kind of link, for the frame log.
            /// </param>
            /// <param name="sendOnItsOwnThread">
            /// Whether frames are queued for the path's own loop.
            /// </param>
            /// <param name="isReachable">
            /// The extra test that the path can carry frames, or null.
            /// </param>
            public Path(string name, XmsgLinkKind kind, bool sendOnItsOwnThread, Func<bool>? isReachable)
            {
                Kind = kind;
                Name = name;
                SendOnItsOwnThread = sendOnItsOwnThread;
                IsReachable = isReachable;
            }

            /// <summary>
            /// Gets the path in words.
            /// </summary>
            public string Name { get; }

            /// <summary>
            /// Gets the kind of link, for the frame log.
            /// </summary>
            public XmsgLinkKind Kind { get; }

            /// <summary>
            /// Gets a value indicating whether frames are queued for the path's own loop.
            /// </summary>
            public bool SendOnItsOwnThread { get; }

            /// <summary>
            /// Gets the extra test that the path can carry frames, or null.
            /// </summary>
            public Func<bool>? IsReachable { get; }

            /// <summary>
            /// Gets or sets the link on the path now, or null while its line is closed.
            /// </summary>
            public ILink? Link { get; set; }

            /// <summary>
            /// Gets the frames waiting for the path's own loop.
            /// </summary>
            public ConcurrentQueue<Pending> Queue { get; } = new ConcurrentQueue<Pending>();

            // Frames handed to this path's line, and frames that came up from it. Counted with
            // Interlocked because sending and receiving run on different threads.
            private long _framesSent;
            private long _framesReceived;

            /// <summary>
            /// Gets the number of frames this path's line took for sending.
            /// </summary>
            public long FramesSent
            {
                get { return Interlocked.Read(ref _framesSent); }
            }

            /// <summary>
            /// Gets the number of frames that came up from this path's line.
            /// </summary>
            public long FramesReceived
            {
                get { return Interlocked.Read(ref _framesReceived); }
            }

            /// <summary>
            /// Counts one frame handed to the line.
            /// </summary>
            public void CountSent()
            {
                Interlocked.Increment(ref _framesSent);
            }

            /// <summary>
            /// Counts one frame that came up from the line.
            /// </summary>
            public void CountReceived()
            {
                Interlocked.Increment(ref _framesReceived);
            }
        }
    }
    /// <summary>
    /// A snapshot of one path of a <see cref="MultiPathLink"/>: what it is, whether it is up, and the
    /// frames it has carried.
    /// </summary>
    public readonly struct MultiPathCounters
    {
        /// <summary>
        /// Initialises the snapshot.
        /// </summary>
        /// <param name="name">
        /// The path in words.
        /// </param>
        /// <param name="kind">
        /// The kind of link.
        /// </param>
        /// <param name="up">
        /// Whether the path can carry frames now.
        /// </param>
        /// <param name="link">
        /// The link on the path, or null while its line is closed.
        /// </param>
        /// <param name="framesSent">
        /// Frames the line took for sending.
        /// </param>
        /// <param name="framesReceived">
        /// Frames that came up from the line.
        /// </param>
        public MultiPathCounters(string name, XmsgLinkKind kind, bool up, ILink? link, long framesSent, long framesReceived)
        {
            Name = name;
            Kind = kind;
            Up = up;
            Link = link;
            FramesSent = framesSent;
            FramesReceived = framesReceived;
        }

        /// <summary>
        /// Gets the path in words.
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// Gets the kind of link.
        /// </summary>
        public XmsgLinkKind Kind { get; }

        /// <summary>
        /// Gets a value indicating whether the path could carry frames when the snapshot was taken.
        /// </summary>
        public bool Up { get; }

        /// <summary>
        /// Gets the link on the path, or null while its line is closed.
        /// </summary>
        public ILink? Link { get; }

        /// <summary>
        /// Gets the number of frames the line took for sending.
        /// </summary>
        public long FramesSent { get; }

        /// <summary>
        /// Gets the number of frames that came up from the line.
        /// </summary>
        public long FramesReceived { get; }
    }
}
