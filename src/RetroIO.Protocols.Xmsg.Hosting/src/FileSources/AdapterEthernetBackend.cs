//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Threading;
using RetroIO.Network.Pcap;
using RetroIO.Protocols.Xmsg.Ethernet;
using NetworkBackend = RetroIO.Network.Ethernet.IEthernetBackend;

namespace RetroIO.Protocols.Xmsg.Hosting.FileSources
{
    /// <summary>
    /// COSMOS Ethernet straight on a network adapter of this computer: raw Ethernet frames sent
    /// and received through Npcap (libpcap elsewhere), by way of RetroIO's adapter backend
    /// (<see cref="PcapEthernetBackend"/>).
    /// </summary>
    /// <remarks>
    /// <para><b>What this adds</b></para>
    /// <para>
    /// The adapter backend was made for an emulated network card and hands captured frames over
    /// only when it is polled. The XMSG Ethernet link expects frames to arrive by themselves. This
    /// class polls it on a thread of its own, about once a millisecond, and passes each frame on.
    /// Sending and polling are done under one lock, because the adapter backend restarts its
    /// capture inside a poll when its filter changes, and pcap does not allow one adapter handle to
    /// be used from two threads at once.
    /// </para>
    /// <para><b>No copy per frame</b></para>
    /// <para>
    /// A frame that starts at the beginning of its buffer is passed on as it is. One that does not
    /// is copied into a buffer made once, so nothing is made per frame.
    /// </para>
    /// <para><b>When Npcap is missing</b></para>
    /// <para>
    /// <see cref="Start"/> fails with a plain message that says Npcap is needed and where to get
    /// it (<see cref="ExplainStartFailure"/>). There is no fallback to another transport.
    /// </para>
    /// <para><b>What has been tried</b></para>
    /// <para>
    /// Frames sent and received between two of these on one adapter of this computer. Not yet run
    /// against a real ND machine on Ethernet.
    /// </para>
    /// </remarks>
    public sealed class AdapterEthernetBackend : IEthernetBackend
    {
        /// <summary>
        /// The longest Ethernet frame passed on, without the frame check sequence.
        /// </summary>
        public const int MaxFrameBytes = PcapEthernetBackend.MaxFrameBytes;

        /// <summary>
        /// Where Npcap is got, for the message when it is missing.
        /// </summary>
        public const string NpcapUrl = "https://npcap.com";

        private readonly NetworkBackend _inner;
        private readonly string _description;
        private readonly object _gate = new object();
        private readonly byte[] _shifted = new byte[MaxFrameBytes];
        private Thread? _poller;
        private volatile bool _running;
        private int _disposed;
        private long _failedSends;
        private long _failedPolls;
        private volatile string _lastError = string.Empty;

        /// <summary>
        /// Initialises the backend for one adapter of this computer.
        /// </summary>
        /// <param name="adapter">
        /// The adapter: pcap's name, the system's connection name or the description; empty for
        /// the default (see <see cref="PcapEthernetBackend"/>).
        /// </param>
        public AdapterEthernetBackend(string adapter)
            : this(new PcapEthernetBackend(string.IsNullOrWhiteSpace(adapter) ? null : adapter), "adapter " + (string.IsNullOrWhiteSpace(adapter) ? "(default)" : adapter))
        {
        }

        /// <summary>
        /// Initialises the backend around any polled Ethernet backend; tests give a fake one.
        /// </summary>
        /// <param name="inner">
        /// The polled backend that reaches the wire.
        /// </param>
        /// <param name="description">
        /// A short description for logs.
        /// </param>
        public AdapterEthernetBackend(NetworkBackend inner, string description)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
            _description = description ?? string.Empty;
            _inner.OnFrameReceived += OnInnerFrame;
        }

        /// <inheritdoc/>
        public event EthernetPacketReceived? OnPacketReceived;

        /// <summary>
        /// Gets how many frames the adapter would not take.
        /// </summary>
        public long FailedSends
        {
            get { return Interlocked.Read(ref _failedSends); }
        }

        /// <summary>
        /// Gets how many times reading the captured frames failed.
        /// </summary>
        public long FailedPolls
        {
            get { return Interlocked.Read(ref _failedPolls); }
        }

        /// <summary>
        /// Gets what the last failed send or read said, or an empty string when none has failed.
        /// </summary>
        public string LastError
        {
            get { return _lastError; }
        }

        /// <inheritdoc/>
        public bool IsActive => _running && _inner.IsRunning;

        /// <inheritdoc/>
        public string Description => _description;

        /// <summary>
        /// Registers this backend as the maker for the <c>pcap:</c> spec of the XMSG Ethernet
        /// factory (<see cref="EthernetBackendFactory"/>).
        /// </summary>
        public static void Register()
        {
            EthernetBackendFactory.RegisterAdapterBackend(static name => new AdapterEthernetBackend(name));
        }

        /// <summary>
        /// Lists the adapters of this computer that a link can be put on.
        /// </summary>
        /// <returns>
        /// The adapters; empty when there are none or Npcap is not installed.
        /// </returns>
        public static PcapAdapter[] ListAdapters()
        {
            return PcapEthernetBackend.ListAdapters();
        }

        /// <summary>
        /// Turns a failure to open the adapter into a plain message. When the packet capture
        /// library itself cannot be loaded, the message says Npcap is needed and where it is got.
        /// </summary>
        /// <param name="error">
        /// What opening the adapter threw.
        /// </param>
        /// <returns>
        /// The exception to throw instead.
        /// </returns>
        public static InvalidOperationException ExplainStartFailure(Exception error)
        {
            ArgumentNullException.ThrowIfNull(error);
            if (IsLibraryMissing(error))
            {
                return new InvalidOperationException(
                    "Ethernet on a network adapter needs Npcap, and it is not installed on this computer. "
                    + "Get it from " + NpcapUrl + " and install it once as an administrator, then try again.",
                    error);
            }

            if (error is InvalidOperationException plain)
            {
                // Already a plain message from the adapter backend, with the setup advice.
                return plain;
            }

            return new InvalidOperationException("The network adapter could not be opened: " + error.Message, error);
        }

        /// <summary>
        /// Opens the adapter and starts passing frames on. Throws an InvalidOperationException
        /// with a plain message when Npcap is missing or the adapter cannot be opened.
        /// </summary>
        public void Start()
        {
            ObjectDisposedException.ThrowIf(_disposed != 0, this);
            if (_running)
            {
                return;
            }

            lock (_gate)
            {
                try
                {
                    _inner.Start();
                }
                catch (Exception e)
                {
                    throw ExplainStartFailure(e);
                }
            }

            _running = true;
            _poller = new Thread(PollLoop) { IsBackground = true, Name = "cosmos-adapter-poll" };
            _poller.Start();
        }

        /// <inheritdoc/>
        public void Stop()
        {
            if (!_running)
            {
                return;
            }

            _running = false;
            Thread? poller = _poller;
            _poller = null;
            if (poller != null && poller != Thread.CurrentThread)
            {
                poller.Join(TimeSpan.FromSeconds(2));
            }

            lock (_gate)
            {
                _inner.Stop();
            }
        }

        /// <inheritdoc/>
        public void SendPacket(byte[] data, int offset, int length)
        {
            if (!_running)
            {
                return;
            }

            lock (_gate)
            {
                try
                {
                    _inner.Send(data, offset, length);
                }
                catch (Exception e) when (e is SharpPcap.PcapException || e is InvalidOperationException)
                {
                    // Never thrown for a transport failure (see IEthernetBackend.SendPacket):
                    // the frame is lost, and COSMOS sends it again. It is counted, so a lost
                    // send can be told from a frame that did not arrive.
                    _lastError = e.Message;
                    Interlocked.Increment(ref _failedSends);
                }
            }
        }

        /// <summary>
        /// Hands every frame that has arrived to <see cref="OnPacketReceived"/> now, on the
        /// caller's thread. The poll thread calls this; tests call it directly.
        /// </summary>
        public void PollOnce()
        {
            lock (_gate)
            {
                _inner.Poll();
            }
        }

        /// <summary>
        /// Stops the backend.
        /// </summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            Stop();
            _inner.OnFrameReceived -= OnInnerFrame;
        }

        private static bool IsLibraryMissing(Exception error)
        {
            Exception? e = error;
            while (e != null)
            {
                if (e is DllNotFoundException || e is EntryPointNotFoundException || e is BadImageFormatException)
                {
                    return true;
                }

                e = e.InnerException;
            }

            return false;
        }

        private void PollLoop()
        {
            while (_running)
            {
                try
                {
                    PollOnce();
                }
                catch (Exception e) when (e is SharpPcap.PcapException || e is InvalidOperationException)
                {
                    // A capture restart failed; the next turn tries again.
                    _lastError = e.Message;
                    Interlocked.Increment(ref _failedPolls);
                }

                Thread.Sleep(1);
            }
        }

        // Called inside PollOnce, under the lock, on the poll thread.
        private void OnInnerFrame(byte[] frame, int offset, int length)
        {
            EthernetPacketReceived? handler = OnPacketReceived;
            if (handler == null || length <= 0)
            {
                return;
            }

            if (offset == 0)
            {
                handler(frame, length);
                return;
            }

            if (length > _shifted.Length)
            {
                // Longer than any Ethernet frame; the adapter backend already drops these.
                return;
            }

            Buffer.BlockCopy(frame, offset, _shifted, 0, length);
            handler(_shifted, length);
        }
    }
}
