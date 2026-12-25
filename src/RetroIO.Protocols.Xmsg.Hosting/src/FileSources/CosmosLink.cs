//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using RetroIO.Protocols.Xmsg.Ethernet;
using RetroIO.Protocols.Xmsg.ListNames;
using RetroIO.Protocols.Xmsg.ListRouting;
using RetroIO.Protocols.Xmsg.Live;
using RetroIO.Protocols.Xmsg.Live.Seam;
using RetroIO.Protocols.Xmsg.Node;
using RetroIO.Protocols.Xmsg.Node.Seam;
using RetroIO.Protocols.Xmsg.Packet;
using RetroIO.Protocols.Xmsg.Node.Services;

namespace RetroIO.Protocols.Xmsg.Hosting.FileSources
{
    /// <summary>
    /// Opens a serial port by name and speed and gives its byte stream.
    /// </summary>
    /// <param name="portName">
    /// The port, such as <c>COM3</c>.
    /// </param>
    /// <param name="speed">
    /// The speed in bits per second.
    /// </param>
    /// <returns>
    /// The open port's stream; disposing it closes the port.
    /// </returns>
    public delegate System.IO.Stream SerialPortOpener(string portName, int speed);

    /// <summary>
    /// One live XMSG link to the nearest COSMOS machine, with a node of our own on it, that runs
    /// client jobs (a name-table walk, a file-access conversation) one at a time.
    /// </summary>
    /// <remarks>
    /// <para><b>One thread does all the protocol work</b></para>
    /// <para>
    /// On HDLC the LAPB adapter runs its own read loop and raises a tick on every turn; on Ethernet
    /// this class runs the loop. Every frame in, every frame out and every job step happens on that
    /// one thread, the same way the RetroXmsg runner drives its file pulls, so nothing in the node
    /// needs a lock. Callers hand work in through <see cref="RunAsync"/> and wait on the task.
    /// </para>
    /// <para><b>The datagram count at start</b></para>
    /// <para>
    /// Our outgoing count (Flags 1) toward the machine is kept in a state folder per own system
    /// number, as every RetroIO node keeps it, because a machine remembers what it expects from us
    /// across our restarts. On Ethernet the link opens a new network connection and sends the XMSG
    /// restart announcement first, which D100 answers by counting from 0 with us (measured
    /// 2026-11-21, see <c>XmsgNodeHost.AnnounceRestartAndResetOurs</c>). On HDLC the same
    /// announcement is sent once the LAPB link is up; see the COSMOS section of FILE-SOURCES.md for
    /// what D100 did with it.
    /// </para>
    /// </remarks>
    public sealed class CosmosLink : IDisposable
    {
        private const int TickMs = 20;

        // The orderly close (CloseHdlcInOrder). D100 acknowledges an I frame within about 0.1 s on
        // a healthy link (frame logs of 2026-12-13: our ns=2 at 6345, its RR nr=3 at 6422), so 5 s
        // means it is not going to; the UA wait is short because an ND is not expected to answer.
        // Shared with the XMSG node's lines.
        private static readonly TimeSpan CloseAcknowledgementLimit = XmsgNodeShutdown.CloseAcknowledgementLimit;
        private static readonly TimeSpan CloseUaLimit = XmsgNodeShutdown.CloseUaLimit;

        private readonly CosmosLinkConfig _config;
        private readonly ConcurrentQueue<ICosmosJob> _queue = new ConcurrentQueue<ICosmosJob>();
        private readonly CancellationTokenSource _stop = new CancellationTokenSource();
        private readonly TaskCompletionSource<bool> _ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly List<string> _log = new List<string>();
        private readonly ClientPortOwner _clientPorts = new ClientPortOwner();

        private XmsgNodeHost? _host;
        private LapbLayer? _lapb;
        private LapbLayerAdapter? _adapter;
        private IByteDuplex? _line;
        private EthernetLink? _ethernet;
        private Task? _loop;
        private ICosmosJob? _current;
        // Set on the link thread; read there and by HowFarItGot on the caller's thread.
        private volatile RestartAnnouncement? _announcement;
        private ushort _peer;
        private bool _announced;
        private int _ethernetOpened;
        private bool _disposed;

        private readonly SerialPortOpener? _openSerial;

        private CosmosLink(CosmosLinkConfig config, SerialPortOpener? openSerial)
        {
            _config = config;
            _openSerial = openSerial;
        }

        /// <summary>
        /// Gets the settings the link was opened with.
        /// </summary>
        public CosmosLinkConfig Config => _config;

        /// <summary>
        /// Gets the nearest machine's system number: given on Ethernet, learned from LAPB on HDLC.
        /// </summary>
        public ushort PeerSystem => _peer;

        /// <summary>
        /// Gets or sets where the link's log lines go, or null.
        /// </summary>
        public XmsgLogHandler? Log { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether an HDLC link also logs every LAPB frame, both
        /// directions, as <c>[lapb]</c> lines. Read when the link starts.
        /// </summary>
        public bool LogLapbFrames { get; set; }

        /// <summary>
        /// Opens the link and waits until a frame we originate can reach the nearest machine.
        /// </summary>
        /// <param name="config">
        /// The link settings.
        /// </param>
        /// <param name="stateFolder">
        /// The folder for the per-machine datagram count; made when missing.
        /// </param>
        /// <param name="log">
        /// Where log lines go, or null.
        /// </param>
        /// <param name="timeout">
        /// How long to wait for the link.
        /// </param>
        /// <param name="cancellationToken">
        /// Stops the wait.
        /// </param>
        /// <param name="openSerial">
        /// Opens a serial port by name and speed for the serial HDLC link, or null for the real
        /// ports of this computer (<see cref="SerialBridgeTransport.OpenPort"/>).
        /// </param>
        /// <param name="logLapbFrames">
        /// <see langword="true"/> to log every LAPB frame on an HDLC link, both directions.
        /// </param>
        /// <returns>
        /// The open link.
        /// </returns>
        /// <exception cref="TimeoutException">
        /// Thrown when the link does not come up in time.
        /// </exception>
        public static async Task<CosmosLink> OpenAsync(CosmosLinkConfig config, string stateFolder, XmsgLogHandler? log, TimeSpan timeout, CancellationToken cancellationToken, SerialPortOpener? openSerial = null, bool logLapbFrames = false)
        {
            ArgumentNullException.ThrowIfNull(config);
            ArgumentNullException.ThrowIfNull(stateFolder);
            System.IO.Directory.CreateDirectory(stateFolder);
            CosmosLink link = new CosmosLink(config, openSerial) { Log = log, LogLapbFrames = logLapbFrames };
            try
            {
                await link.StartAsync(stateFolder, cancellationToken).ConfigureAwait(false);
                Task finished = await Task.WhenAny(link._ready.Task, Task.Delay(timeout, cancellationToken)).ConfigureAwait(false);
                if (finished != link._ready.Task)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    throw new TimeoutException("The COSMOS link did not come up within " + timeout.TotalSeconds.ToString(CultureInfo.InvariantCulture)
                        + " s: " + link.HowFarItGot());
                }

                await link._ready.Task.ConfigureAwait(false);
                return link;
            }
            catch
            {
                link.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Runs one job on the link's thread and waits for it.
        /// </summary>
        /// <param name="job">
        /// The job.
        /// </param>
        /// <param name="cancellationToken">
        /// Stops the wait; the job itself is abandoned at its next step.
        /// </param>
        /// <returns>
        /// A task that ends when the job has.
        /// </returns>
        internal Task RunAsync(ICosmosJob job, CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _queue.Enqueue(job);
            if (cancellationToken.CanBeCanceled)
            {
                cancellationToken.Register(() => job.Cancel());
            }

            return job.Completion;
        }

        /// <summary>
        /// Walks the nearest machine's name table, the way SINTRAN <c>LIST-NAMES</c> does.
        /// </summary>
        /// <param name="cancellationToken">
        /// Stops the walk.
        /// </param>
        /// <returns>
        /// The walk's result.
        /// </returns>
        public Task<ListNamesWalkResult> ListNamesAsync(CancellationToken cancellationToken)
        {
            ListNamesJob job = new ListNamesJob(this);
            _queue.Enqueue(job);
            return job.RunWalkAsync(cancellationToken);
        }

        /// <summary>
        /// Gives the last log lines, newest last, for an error message.
        /// </summary>
        /// <returns>
        /// The lines.
        /// </returns>
        public string[] RecentLog()
        {
            lock (_log)
            {
                return _log.ToArray();
            }
        }

        /// <summary>
        /// Stops the link: LAPB is disconnected, the TCP connection closed.
        /// </summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            ICosmosJob? job;
            while (_queue.TryDequeue(out job))
            {
                job.Cancel();
            }

            _current?.Cancel();
            CloseHdlcInOrder();
            _stop.Cancel();
            try
            {
                if (_lapb != null)
                {
                    XmsgNodeShutdown.DisconnectLapb(_lapb, Log);
                }

                _adapter?.Stop();
                _ethernet?.Stop();
                _loop?.Wait(TimeSpan.FromSeconds(2));
            }
            catch (AggregateException)
            {
                // The loop ends by cancellation; what it threw is in the log already.
            }
            finally
            {
                _adapter?.Dispose();
                _ethernet?.Dispose();
                (_line as IDisposable)?.Dispose();
                _stop.Dispose();
            }
        }

        /// <summary>
        /// On an HDLC link that is up: waits until the nearest machine has acknowledged every I frame
        /// we sent, then sends the DISC and waits a short while for its UA, saying in the log how
        /// each wait ended.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Measured 2026-12-13 on a D100 copy (RetroIO BUGS, XMSG error 27): the close sent the DISC
        /// 2 ms after our last two I frames, before D100 had acknowledged them, and D100's XMSG died
        /// at the next link kill with one receive buffer still counted. Whether that early DISC is
        /// the cause is not proven; a close that leaves no frame half way is right either way.
        /// </para>
        /// <para>
        /// A SINTRAN XMSG link drops a DISC in RUN and never answers it (NDInsight
        /// SINTRAN/XMSG/DOC/HDLC-LINK-BRINGUP-STATES-2026-11-10.md, read from the code), so the UA
        /// wait is expected to run out against an ND; the log says so rather than hiding it.
        /// </para>
        /// </remarks>
        private void CloseHdlcInOrder()
        {
            if (_lapb == null || _adapter == null || _loop == null || _loop.IsCompleted
                || _lapb.State != LapbLayerState.Connected)
            {
                return;
            }

            // The same close, and the same log lines, as the XMSG node's lines (XmsgNodeShutdown).
            XmsgNodeShutdown.CloseLapbInOrderAsync(_adapter, _lapb, CloseAcknowledgementLimit, CloseUaLimit, Write).GetAwaiter().GetResult();
        }

        /// <summary>
        /// Says how far the link got, for the message when it does not come up in time.
        /// </summary>
        /// <remarks>
        /// C7 (Ronny, 2026-12-12): a line that never opened, a line open to a machine that never answers, and a hub
        /// that was reached but the machine never confirmed, each need a different fix.
        /// </remarks>
        /// <returns>
        /// The words.
        /// </returns>
        private string HowFarItGot()
        {
            string where = _config.Host + ":" + _config.Port.ToString(CultureInfo.InvariantCulture);
            if (_config.IsHdlc)
            {
                if (_lapb == null)
                {
                    return "the line to " + where + " was not opened.";
                }

                if (!_lapb.IsUp)
                {
                    return "the line to " + where + " is open, but LAPB never came up: the machine at the other end did not answer."
                        + " Is it running, and is its HDLC line set to this port?";
                }

                RestartAnnouncement? announcement = _announcement;
                if (announcement != null && !announcement.IsAnswered)
                {
                    return "LAPB is up to machine " + _peer.ToString(CultureInfo.InvariantCulture)
                        + ", but it never answered our XMSG restart announcement. Is XMSG running there, and is this the HDLC line XMSG uses?";
                }

                return "LAPB is up, but the machine did not give its system number.";
            }

            EthernetLink? ethernet = _ethernet;
            if (ethernet == null || !ethernet.IsBackendConnected)
            {
                return "the Ethernet hub at " + where + " was never reached. Is the hub (RetroServer's XMSG hub) running there?";
            }

            return "the hub was reached, but machine " + _config.PeerSystem.ToString(CultureInfo.InvariantCulture)
                + " never answered on it. Is it joined to the hub, and is its XMSG running?";
        }

        internal XmsgNodeHost Host => _host ?? throw new InvalidOperationException("The link is not open.");

        /// <summary>
        /// Marks one more port as ours, so the node hands the answers to it to the running job.
        /// </summary>
        /// <remarks>
        /// The link adds the running job's own <see cref="ICosmosJob.Port"/> by itself. This is for a
        /// job that holds more than one conversation at a time, which only the live measurement of a
        /// full file server does (<c>CosmosFileSourceLiveTests</c>). Call it on the link's thread,
        /// from the job's <see cref="ICosmosJob.Tick"/>.
        /// </remarks>
        /// <param name="port">
        /// The port; zero is ignored.
        /// </param>
        internal void OwnClientPort(ushort port)
        {
            _clientPorts.Add(port);
        }

        /// <summary>
        /// Gives back a port marked with <see cref="OwnClientPort"/>.
        /// </summary>
        /// <param name="port">
        /// The port.
        /// </param>
        internal void ReleaseClientPort(ushort port)
        {
            _clientPorts.Remove(port);
        }

        internal void Write(string line)
        {
            lock (_log)
            {
                _log.Add(line);
                if (_log.Count > 200)
                {
                    _log.RemoveAt(0);
                }
            }

            Log?.Invoke(line);
        }

        private async Task StartAsync(string stateFolder, CancellationToken cancellationToken)
        {
            ushort self = _config.System;
            FileResponderSequenceStore store = new FileResponderSequenceStore(
                XmsgStateFiles.PathOf(stateFolder, XmsgStateFiles.Sequence));
            List<RoutingTableEntry> routes = new TopologyConfig { Self = self, Nodes = { new TopologyNode { Id = self, Reach = "local" } } }.BuildRoutingEntries(self);

            if (_config.IsHdlc)
            {
                string id;
                if (_config.Kind == CosmosLinkKind.HdlcSerial)
                {
                    // The same HDLC byte stream as the TCP bridge, on a serial port: 8N1, no flow control.
                    SerialPortOpener open = _openSerial ?? SerialBridgeTransport.OpenPort;
                    _line = new SerialBridgeTransport(open(_config.Host, _config.Port));
                    id = "serial:" + _config.Host + ":" + _config.Port.ToString(CultureInfo.InvariantCulture);
                }
                else
                {
                    _line = _config.Kind == CosmosLinkKind.HdlcTcpClient
                        ? await TcpBridgeTransport.ConnectAsync(_config.Host, _config.Port, cancellationToken).ConfigureAwait(false)
                        : await TcpBridgeTransport.ListenAsync(_config.Port, cancellationToken).ConfigureAwait(false);
                    id = "hdlc:" + _config.Host + ":" + _config.Port.ToString(CultureInfo.InvariantCulture);
                }

                _lapb = new LapbLayer(self);
                _adapter = new LapbLayerAdapter(id, _line, _lapb) { Log = Write, LogLapbFrames = LogLapbFrames };
                _host = new XmsgNodeHost(_adapter, self, routes, store, _clientPorts);
                Wire(_host, stateFolder);
                _adapter.LoopTick += Tick;
                _adapter.Initiate();
                _loop = _adapter.RunAsync(_stop.Token, TimeSpan.FromMilliseconds(TickMs));
                return;
            }

            string spec = _config.Kind switch
            {
                CosmosLinkKind.EthernetUdp => "udp:" + _config.Host + ":" + _config.Port.ToString(CultureInfo.InvariantCulture),
                CosmosLinkKind.EthernetTcpListen => "listen:" + _config.Port.ToString(CultureInfo.InvariantCulture),
                CosmosLinkKind.EthernetAdapter => "pcap:" + _config.Host,
                _ => "tcp:" + _config.Host + ":" + _config.Port.ToString(CultureInfo.InvariantCulture),
            };
            // The adapter backend carries the Npcap dependency, so the factory gets it from here.
            AdapterEthernetBackend.Register();
            IEthernetBackend backend = EthernetBackendFactory.FromSpec(spec)
                ?? throw new InvalidOperationException("The Ethernet setting '" + spec + "' is not understood.");
            _peer = _config.PeerSystem;
            _ethernet = new EthernetLink("eth:" + _peer.ToString(CultureInfo.InvariantCulture), self, _peer, backend) { Log = Write };
            _host = new XmsgNodeHost(_ethernet, self, routes, store, _clientPorts) { DeliverInboundOnPump = true };
            Wire(_host, stateFolder);
            _ethernet.ConnectionOpened += delegate { Interlocked.Exchange(ref _ethernetOpened, 1); };
            if (!_ethernet.Start())
            {
                throw new InvalidOperationException("The Ethernet link did not start (" + spec + ").");
            }

            _loop = Task.Run(EthernetLoopAsync);
        }

        private void Wire(XmsgNodeHost host, string stateFolder)
        {
            host.ServerHost.Log = Write;
            host.Layer.Log = Write;
            host.ServerHost.SeedStore = new FileLinkSeedStore(XmsgStateFiles.PathOf(stateFolder, XmsgStateFiles.LinkSeed));
            // A block of session port words of its own, so this link does not use again the port
            // words of the link before it (SessionPortNumbers).
            host.ServerHost.StartSessionPortsAt(SessionPortNumbers.Reserve(XmsgStateFiles.PathOf(stateFolder, XmsgStateFiles.SessionPort), Write));
            // Every frame we put on the line, acknowledgements included, so the log shows both
            // directions in order. "[wire-tx]" is the transport's own record; the "[tx]" lines a
            // file-access job writes are the same frames seen from the job.
            host.Transport.Sent += delegate (byte[] bytes)
            {
                Write("[wire-tx] " + Convert.ToHexString(bytes));
            };
            host.Layer.MessageReceived += delegate (string id, XmsgPacketInfo packet)
            {
                // Every received datagram on the record, so a conversation that stops can be read
                // back frame by frame instead of guessed at.
                Write("[rx] " + Convert.ToHexString(packet.RawBytes));
                _announcement?.OnFrame(packet.Frame);
                _current?.OnFrame(packet.Frame);
            };
        }

        private async Task EthernetLoopAsync()
        {
            EthernetLink link = _ethernet!;

            // The TCP backend connects on its own thread and drops what is sent before; wait for it,
            // then open a new connection as a restarting SINTRAN does (see XmsgNodeService).
            while (!link.IsBackendConnected && !_stop.IsCancellationRequested)
            {
                await Delay().ConfigureAwait(false);
            }

            link.Reopen();
            while (!_stop.IsCancellationRequested)
            {
                if (Interlocked.Exchange(ref _ethernetOpened, 0) == 1)
                {
                    Write("[cosmos] new Ethernet connection to " + _peer + " confirmed; sending the XMSG restart first.");
                    _host!.AnnounceRestartAndResetOurs(_peer);
                    _host.ServerHost.OpenLink(_peer);
                    _ready.TrySetResult(true);
                }

                Tick();
                await Delay().ConfigureAwait(false);
            }
        }

        private async Task Delay()
        {
            try
            {
                await Task.Delay(TickMs, _stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Stopping.
            }
        }

        // One turn of the loop, always on the link's own thread.
        private void Tick()
        {
            XmsgNodeHost host = _host!;
            try
            {
                if (_config.IsHdlc && !_announced && _lapb!.IsUp && _lapb.PeerNode > 0)
                {
                    _announced = true;
                    _peer = (ushort)_lapb.PeerNode;
                    Write("[cosmos] LAPB up to node " + _peer + "; sending the XMSG restart announcement.");

                    // Our count is set by the ANSWER, not by sending: a 13h puts it to 0, an INNAK
                    // keeps it (measured 2026-12-12, see RestartAnnouncement). Until the answer is
                    // in, no job runs, so no datagram takes a count the answer then changes.
                    host.AnnounceRestart(_peer);
                    host.ServerHost.OpenLink(_peer);
                    _announcement = new RestartAnnouncement(host.ServerHost, _peer);
                }

                host.Pump();

                // On HDLC the link is ready when the machine's XMSG has answered our restart announcement:
                // only then can a frame we originate reach it, and only then does a job start (below). It
                // used to be marked ready the moment the announcement was SENT. Measured 2026-12-23 on the
                // real D100's HDLC line 1: LAPB came up, the announcement was acknowledged at link level but
                // never answered, the open returned at once, and the listing then waited for ever for a job
                // that could not start - past OpenAsync's time limit, which no longer applied.
                RestartAnnouncement? announcement = _announcement;
                if (announcement != null && announcement.IsAnswered)
                {
                    _ready.TrySetResult(true);
                }

                if ((_current == null || _current.IsFinished) && (_announcement == null || _announcement.IsAnswered))
                {
                    if (_current != null)
                    {
                        _clientPorts.Remove(_current.Port);
                    }

                    _current = null;
                    if (_queue.TryDequeue(out ICosmosJob? next))
                    {
                        _current = next;
                    }
                }

                if (_current != null)
                {
                    _current.Tick(this);

                    // The port is ours from the first frame the job builds (see ClientPortOwner).
                    _clientPorts.Add(_current.Port);
                }
            }
            catch (Exception ex)
            {
                // A job must never take the link down; it fails alone.
                Write("[cosmos] a job failed: " + ex.Message);
                if (_current != null)
                {
                    _clientPorts.Remove(_current.Port);
                    _current.Fail(ex);
                }

                _current = null;
            }
        }
    }
}
