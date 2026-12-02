//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

using RetroIO.Protocols.Xmsg.Api;
using RetroIO.Protocols.Xmsg.Api.Node;
using RetroIO.Protocols.Xmsg.Ethernet;
using RetroIO.Protocols.Xmsg.Hosting;
using RetroIO.Protocols.Xmsg.ListRouting;
using RetroIO.Protocols.Xmsg.Live;
using RetroIO.Protocols.Xmsg.Live.Seam;
using RetroIO.Protocols.Xmsg.Node.Seam;
using RetroIO.Protocols.Xmsg.Node.Services;
using RetroIO.Telemetry;

namespace RetroIO.Protocols.Xmsg.Plugins.Server
{
    /// <summary>
    /// Runs an XMSG node inside a server program: it joins an Ethernet segment (normally the hub the
    /// same program runs), takes an HDLC line over TCP, takes an HDLC line on a serial port, or any of these
    /// at once as several paths to its one peer (<see cref="MultiPathLink"/>), and takes connections from client and server programs over gRPC.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This makes RetroServer an XMSG machine. A SINTRAN machine on the segment reaches RetroServer's
    /// TAD terminal server and every name a connected program claimed (<c>*CHAT</c> from
    /// <c>retro-chat-server</c>, for example). A C# client program (<c>retro-chat</c>) opens its
    /// port on this node and is never an XMSG machine of its own (Ronny, 2026-11-10).
    /// </para>
    /// <para>
    /// ONE LOOP TOUCHES THE NODE. Packets from the link are queued and handled inside
    /// <c>Pump()</c> (<see cref="XmsgNodeOptions.DeliverInboundOnPump"/>), and gRPC requests are
    /// queued and done inside <see cref="PluginServerHost.Pump"/>. Both run here, one after the
    /// other, every 20 ms - the tick the runner uses, short enough for the TAD server's paired
    /// replies (TAD-Message-Formats.md 22.16). That holds for every link: an HDLC line's frames
    /// are queued for the node the same way, and the node's frames for an HDLC line are queued
    /// for the line's own loop, the one thread its LAPB may be touched from.
    /// </para>
    /// <para>
    /// LIMITS, named in RetroIO <c>src/BUGS.md</c>: one peer only (the Ethernet link binds one, and an HDLC line has one; every link that is on reaches that same peer), and
    /// the bridge's ports come from a second port allocator beside the TAD server's.
    /// </para>
    /// </remarks>
    public sealed class XmsgNodeService : BackgroundService
    {
        /// <summary>
        /// How often the node is pumped, in milliseconds.
        /// </summary>
        private const int TickMs = 20;

        /// <summary>
        /// The name the bridge server registers under on the node.
        /// </summary>
        private const string BridgeName = "*PLUGINS";

        /// <summary>
        /// How long the logged-out TAD sessions' frames get to leave at shutdown.
        /// </summary>
        private static readonly TimeSpan ShutdownGrace = TimeSpan.FromSeconds(2);

        /// <summary>
        /// How long to wait before trying an HDLC line again that could not be opened.
        /// </summary>
        private static readonly TimeSpan LineRetry = TimeSpan.FromSeconds(2);

        private readonly XmsgNodeServiceOptions _options;
        private readonly ILogger _logger;
        private readonly ILoggerFactory _loggerFactory;

        /// <summary>
        /// Datagrams held back behind the send window since start.
        /// </summary>
        private long _datagramsParked;

        /// <summary>
        /// New network connections to the peer confirmed since start; each one sends the XMSG INIT.
        /// </summary>
        private long _connectionsOpened;

        /// <summary>
        /// The name of the node's metrics and log: the .NET meter name and the source in the API.
        /// </summary>
        public const string TelemetryName = "RetroIO.XmsgNode";

        /// <summary>
        /// Initialises the service.
        /// </summary>
        /// <param name="options">
        /// The node's settings.
        /// </param>
        /// <param name="loggerFactory">
        /// Where log lines go, or null to discard them.
        /// </param>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="options"/> is null.
        /// </exception>
        public XmsgNodeService(XmsgNodeServiceOptions options, ILoggerFactory? loggerFactory)
        {
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _loggerFactory = loggerFactory ?? NullLoggerFactory.Instance;
            _logger = _loggerFactory.CreateLogger<XmsgNodeService>();

            Telemetry = new RetroTelemetry(TelemetryName, _logger);
            Telemetry.AddGauge("retroio.xmsgnode.link.up", "1", "1 once the link has heard from the peer, else 0.",
                () => PeerHeard ? 1 : 0);
            Telemetry.AddUpDownCounter("retroio.xmsgnode.programs", "{program}", "Client and server programs connected now.",
                () => ConnectedPrograms);
            Telemetry.AddCounter("retroio.xmsgnode.connections.opened", "{connection}",
                "New network connections to the peer confirmed since start.", () => Interlocked.Read(ref _connectionsOpened));
            Telemetry.AddCounter("retroio.xmsgnode.datagrams.parked", "{datagram}",
                "Datagrams held back behind the send window since start.", () => Interlocked.Read(ref _datagramsParked));
        }

        /// <summary>
        /// Gets the node's metrics and log, in the shape every RetroServer part uses.
        /// </summary>
        public RetroTelemetry Telemetry { get; }

        /// <summary>
        /// Gets a value indicating whether the link has heard from the peer.
        /// </summary>
        public bool PeerHeard { get; private set; }

        /// <summary>
        /// Gets the number of programs connected right now.
        /// </summary>
        public int ConnectedPrograms { get; private set; }

        /// <inheritdoc/>
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (_options.SystemNumber == 0 || _options.PeerSystemNumber == 0)
            {
                Telemetry.Log(LogLevel.Error, "XMSG node: the system number and the peer's system number are both required; the node is not started.");
                return;
            }

            if (string.IsNullOrEmpty(_options.StateDirectory))
            {
                Telemetry.Log(LogLevel.Error, "XMSG node: no state folder configured; the node is not started.");
                return;
            }

            // NO LINK ON: the node does not start, the same as a link setting that cannot be used.
            // A node with no way to its peer would only hold the program port open for nothing.
            if (!_options.EthernetEnabled && !_options.HdlcTcpEnabled && !_options.HdlcSerialEnabled)
            {
                Telemetry.Log(LogLevel.Error, "XMSG node: no link is switched on (Ethernet, HDLC over TCP, HDLC on a serial port); the node is not started.");
                return;
            }

            // Every link that is on is checked before anything opens: one bad setting stops the
            // node, never guessed at and never quietly left out.
            string? refused = CheckHdlcSettings();
            if (refused != null)
            {
                Telemetry.Log(LogLevel.Error, "XMSG node: " + refused + " The node is not started.",
                    new KeyValuePair<string, string>("hdlcTcpMode", _options.HdlcTcpMode ?? string.Empty));
                return;
            }

            IEthernetBackend? backend = null;
            if (_options.EthernetEnabled)
            {
                backend = EthernetBackendFactory.FromSpec(_options.Ethernet);
                if (backend == null)
                {
                    Telemetry.Log(LogLevel.Error, "XMSG node: the Ethernet setting is not understood; the node is not started.",
                        new KeyValuePair<string, string>("ethernet", _options.Ethernet ?? string.Empty));
                    return;
                }
            }

            ushort self = _options.SystemNumber;
            ushort peer = _options.PeerSystemNumber;

            // ONE NODE ON TOP OF EVERY LINK. XMSG keeps the datagram sequence per remote system,
            // not per link (MultiPathLink remarks), so the links share one node, one TAD server,
            // one file server and one program port.
            // THE FRAME LOG, when switched on: every raw frame on every link, recorded where all links
            // meet (MultiPathLink). Declared before the paths so it is closed after them.
            using XmsgFrameLog? frameLog = OpenFrameLog();
            if (_options.FrameLogEnabled && frameLog == null)
            {
                return;
            }

            using MultiPathLink paths = new MultiPathLink("peer:" + peer, 3) { Log = Log, FrameLog = frameLog };

            // The bridge: every connected program's ports and names live in its kernel and name table.
            XmsgKernelServer bridge = XmsgKernelServer.Create(self, (ushort)Environment.TickCount, BridgeName, 4);
            PluginServerHost programs = CreatePrograms(bridge);
            List<RoutingTableEntry> routes = BuildRoutes(self, peer);
            RetroIO.Protocols.Xmsg.Servers.Fa.FaServer? fileServer = CreateFileServer();

            // The paths in the order they are tried for sending: Ethernet, HDLC over TCP, HDLC on a
            // serial port. The order is our rule, not measured (MultiPathLink remarks).
            EthernetLink? ethernet = null;
            int ethernetPath = -1;
            if (backend != null)
            {
                ethernet = new EthernetLink("eth:" + peer, self, peer, backend);
                ethernet.Log = Log;
                EthernetLink carried = ethernet;

                // The hub connection is part of being up: a hub that went away cannot carry frames.
                ethernetPath = paths.AddPath("Ethernet " + _options.Ethernet, XmsgLinkKind.Ethernet, false, () => carried.IsBackendConnected);
            }

            HdlcLine? tcpLine = null;
            if (_options.HdlcTcpEnabled)
            {
                string mode = _options.HdlcTcpMode.ToLowerInvariant();
                tcpLine = new HdlcLine(mode, DescribeLine(mode));
                tcpLine.Path = paths.AddPath("HDLC " + tcpLine.Where, XmsgLinkKind.HdlcTcp, true, null);
            }

            HdlcLine? serialLine = null;
            if (_options.HdlcSerialEnabled)
            {
                serialLine = new HdlcLine(HdlcSerialWay, DescribeLine(HdlcSerialWay));
                serialLine.Path = paths.AddPath("HDLC " + serialLine.Where, XmsgLinkKind.HdlcSerial, true, null);
            }

            XmsgHostedNode node = XmsgNodeBuilder.Build(paths, self, routes, new XmsgNodeOptions
            {
                FileServer = fileServer,
                StateDirectory = _options.StateDirectory,
                Motd = _options.Motd,
                Log = Log,
                // Frames from every link are queued and handled on this service's own loop, the one
                // thread that touches the node.
                DeliverInboundOnPump = true,
                ExtraServers = new IXmsgServer[] { bridge },
            });

            // The programs' ports are drawn by the bridge's kernel, the sessions' by the node.
            bridge.Kernel.PortWordTaken = node.Host.ServerHost.OwnsPort;

            // A restart opens a NEW network connection and sends the XMSG INIT first, as a restarting
            // SINTRAN does (hub capture 2026-11-21, DOC/captures/2026-11-21-xmsg-restart-d102-over-
            // ethernet-hub.pcap). Measured live against D100 the same day: after it D100 counted from
            // 0 with us, so no saved message number is needed on Ethernet. Our own counter is set
            // to 0 too, because the peer's now is. The confirm arrives on the receive thread, so it
            // only raises a flag; the INIT is sent from the pump loop below. The counter is the
            // peer's, not the link's, so this also holds for the HDLC lines to the same peer.
            int connectionOpened = 0;
            if (ethernet != null)
            {
                // A datagram held back behind the send window is NOT sent, and nothing else says so: the
                // send call reports it as taken. Without this line a reply that never left looked, in the
                // log, exactly like a reply the peer ignored (live test from D102, 2026-11-22).
                ethernet.DatagramParked += delegate (EthernetLink parkedOn, int byteCount, int queueDepth)
                {
                    Interlocked.Increment(ref _datagramsParked);
                    Log($"[link] {parkedOn.Name}: datagram of {byteCount} bytes held back, {queueDepth} waiting ({parkedOn.ParkedDetail})");
                };

                ethernet.ConnectionOpened += delegate (EthernetLink opened)
                {
                    Interlocked.Exchange(ref connectionOpened, 1);
                };

                paths.Attach(ethernetPath, ethernet);
                if (!ethernet.Start())
                {
                    Telemetry.Log(LogLevel.Error, "XMSG node: the Ethernet link did not start; the node is not running.",
                        new KeyValuePair<string, string>("system", self.ToString()),
                        new KeyValuePair<string, string>("ethernet", _options.Ethernet ?? string.Empty));
                    ethernet.Dispose();
                    return;
                }
            }

            WebApplication web;
            try
            {
                web = await StartProgramPortAsync(programs, stoppingToken);
            }
            catch (Exception ex) when (ex is System.IO.IOException || ex is InvalidOperationException || ex is FormatException)
            {
                Telemetry.Log(LogLevel.Error, ex, "XMSG node: the port for programs could not be opened.",
                    new KeyValuePair<string, string>("system", self.ToString()),
                    new KeyValuePair<string, string>("address", _options.PluginBindAddress + ":" + _options.PluginPort));
                ethernet?.Dispose();
                return;
            }

            // The HDLC lines run on their own loops until the node stops; their own token, so they
            // stop only after the TAD users have been logged out over them.
            using CancellationTokenSource linesStop = new CancellationTokenSource();
            Task tcpTask = tcpLine != null ? RunHdlcLineLoopAsync(tcpLine, paths, peer, linesStop.Token) : Task.CompletedTask;
            Task serialTask = serialLine != null ? RunHdlcLineLoopAsync(serialLine, paths, peer, linesStop.Token) : Task.CompletedTask;

            Telemetry.Log(LogLevel.Information,
                $"XMSG node {self} is up, peer {peer}, on {DescribeLinks(tcpLine, serialLine)}. Programs connect to http://{_options.PluginBindAddress}:{_options.PluginPort}.",
                new KeyValuePair<string, string>("system", self.ToString()),
                new KeyValuePair<string, string>("peer", peer.ToString()));

            // WAIT FOR THE HUB CONNECTION BEFORE THE REOPEN. The TCP backend connects on its own
            // thread and drops every frame sent before that, so a reopen sent at once was lost, the
            // link waited for ever for a confirm with its send window at 0, and every answer to the
            // peer was held back (live test from D102, 2026-11-22: "NO ANSWER FROM REMOTE SYSTEM").
            // Checked every turn of the loop, so the HDLC lines are served meanwhile.
            bool reopened = ethernet == null;
            try
            {
                while (!stoppingToken.IsCancellationRequested)
                {
                    if (!reopened && ethernet!.IsBackendConnected)
                    {
                        ethernet.Reopen();
                        reopened = true;
                    }

                    if (Interlocked.Exchange(ref connectionOpened, 0) == 1)
                    {
                        Interlocked.Increment(ref _connectionsOpened);
                        Telemetry.Log(LogLevel.Information, $"XMSG node {self}: new connection to {peer} confirmed; sending the XMSG INIT first.",
                            new KeyValuePair<string, string>("peer", peer.ToString()));
                        node.Host.AnnounceRestartAndResetOurs(peer);
                    }

                    programs.Pump();
                    node.Host.Pump();

                    bool heard = (ethernet != null && ethernet.HasLearnedPeer)
                        || (tcpLine != null && tcpLine.Heard)
                        || (serialLine != null && serialLine.Heard);
                    if (heard && !PeerHeard)
                    {
                        Telemetry.Log(LogLevel.Information, $"XMSG node {self}: heard from {peer}; the link is up.",
                            new KeyValuePair<string, string>("peer", peer.ToString()));
                    }

                    PeerHeard = heard;
                    ConnectedPrograms = programs.CopySessions().Length;

                    try
                    {
                        // At most one tick, but at once when a program has asked something: each of
                        // a program's calls waits for this pump (see WaitForWorkAsync).
                        await programs.WaitForWorkAsync(TickMs, stoppingToken);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }
            }
            finally
            {
                // LOG THE TAD USERS OUT WHILE WE CAN STILL SEND. Stopping with sessions open left
                // D100's XMSG holding half a session and killed it (2026-08-17). The goodbyes go
                // on the path the node sends on; an HDLC line sends what is queued for it before
                // its LAPB DISC (its Stopping handler).
                if (XmsgNodeShutdown.LogOutTadSessions(node, Log) > 0 && ethernet != null
                    && string.Equals(paths.SendingPathName, "Ethernet " + _options.Ethernet, StringComparison.Ordinal))
                {
                    await XmsgNodeShutdown.WaitForEthernetQueueAsync(ethernet, ShutdownGrace, Log);
                }

                linesStop.Cancel();
                await Task.WhenAll(tcpTask, serialTask);
                ethernet?.Dispose();

                await web.StopAsync(CancellationToken.None);
                await web.DisposeAsync();
                Telemetry.Log(LogLevel.Information, $"XMSG node {self} stopped.");
            }
        }

        /// <summary>
        /// Runs one HDLC line (over TCP, dialling it or waiting for it, or on a serial port) as a path
        /// of the node, opening it again whenever it closes, until the node stops.
        /// </summary>
        /// <param name="line">
        /// The line.
        /// </param>
        /// <param name="paths">
        /// The node's paths to the peer.
        /// </param>
        /// <param name="peer">
        /// The configured peer's system number.
        /// </param>
        /// <param name="stoppingToken">
        /// Stops the line.
        /// </param>
        /// <returns>
        /// A task that ends when the line has stopped.
        /// </returns>
        /// <remarks>
        /// <para>
        /// The same layers as the COSMOS file source's HDLC link (<c>CosmosLink</c>) and the RetroXmsg
        /// runner's HDLC path: the line's byte stream, LAPB (<c>LapbLayer</c>), and the LAPB adapter,
        /// put on the node as one path of <see cref="MultiPathLink"/>. Nothing above the link knows
        /// which path carries a frame.
        /// </para>
        /// <para>
        /// THE NODE OUTLIVES THE LINE. A line that closes and opens again meets the same node, the
        /// same TAD sessions and the same datagram sequence, as ND keeps the system's sequence when a
        /// link stops (MultiPathLink remarks). Before several links, the node was built again for
        /// every line.
        /// </para>
        /// <para>
        /// NO XMSG RESTART ANNOUNCEMENT on HDLC. The RetroXmsg runner measured it against D100 over
        /// HDLC (2026-08-04): the link went down 400 ms after the announcement and the two sides were
        /// still out of step afterwards. The node relies on the datagram count it keeps in its state
        /// folder instead, which the peer remembers across our restarts.
        /// </para>
        /// </remarks>
        private async Task RunHdlcLineLoopAsync(HdlcLine line, MultiPathLink paths, ushort peer, CancellationToken stoppingToken)
        {
            ushort self = _options.SystemNumber;
            while (!stoppingToken.IsCancellationRequested)
            {
                IByteDuplex? duplex = await OpenLineAsync(line.Mode, line.Where, stoppingToken);
                if (duplex == null)
                {
                    break;
                }

                try
                {
                    await RunLineAsync(duplex, line, paths, self, peer, stoppingToken);
                }
                finally
                {
                    (duplex as IDisposable)?.Dispose();
                }

                if (!stoppingToken.IsCancellationRequested)
                {
                    Telemetry.Log(LogLevel.Warning, $"XMSG node {self}: the HDLC line {line.Where} closed; opening it again.",
                        new KeyValuePair<string, string>("peer", peer.ToString()));
                }
            }
        }

        /// <summary>
        /// Runs one open HDLC line as a path of the node until the line closes or the node stops.
        /// </summary>
        /// <param name="duplex">
        /// The open line's byte stream.
        /// </param>
        /// <param name="line">
        /// The line.
        /// </param>
        /// <param name="paths">
        /// The node's paths to the peer.
        /// </param>
        /// <param name="self">
        /// Our system number.
        /// </param>
        /// <param name="peer">
        /// The configured peer's system number.
        /// </param>
        /// <param name="stoppingToken">
        /// Stops the line.
        /// </param>
        /// <returns>
        /// A task that ends when the line has closed or the node stops.
        /// </returns>
        private async Task RunLineAsync(
            IByteDuplex duplex,
            HdlcLine line,
            MultiPathLink paths,
            ushort self,
            ushort peer,
            CancellationToken stoppingToken)
        {
            LapbLayer lapb = new LapbLayer(self);
            using LapbLayerAdapter adapter = new LapbLayerAdapter("hdlc:" + line.Where, duplex, lapb) { Log = Log };
            line.Heard = false;
            adapter.StatusChanged += delegate (ILink changed, LinkStatus oldStatus, LinkStatus newStatus, string reason)
            {
                Log($"[link] {changed.Name}: {oldStatus} -> {newStatus} ({reason})");
            };

            // Every turn of the adapter's loop, on its own thread: the frames the node queued for
            // this line go to LAPB here, the one thread LAPB may be touched from.
            adapter.LoopTick += delegate
            {
                paths.SendQueued(line.Path);

                if (!line.Heard && lapb.IsUp && lapb.PeerNode > 0)
                {
                    line.Heard = true;
                    Interlocked.Increment(ref _connectionsOpened);
                    Telemetry.Log(LogLevel.Information, $"XMSG node {self}: LAPB is up to {lapb.PeerNode} on {line.Where}; the line is up.",
                        new KeyValuePair<string, string>("peer", lapb.PeerNode.ToString()));
                    if (lapb.PeerNode != peer)
                    {
                        // The routes name the configured peer, so frames for the machine really on
                        // the line are not routed to it. Said, not corrected: the setting is wrong.
                        Telemetry.Log(LogLevel.Warning,
                            $"XMSG node {self}: the machine on the HDLC line {line.Where} is {lapb.PeerNode}, but the peer setting is {peer}. Set the peer's system number to {lapb.PeerNode}.",
                            new KeyValuePair<string, string>("peer", peer.ToString()));
                    }
                }
            };

            // On the way down, while the line can still carry it: the frames still queued for this
            // line (the TAD users' logouts when the node stops), then goodbye at the link layer. The
            // adapter sends both before it ends (its closing flush). The TAD users are NOT logged
            // out when only this line closes: the node and its sessions live on over another path.
            adapter.Stopping += delegate
            {
                paths.SendQueued(line.Path);
                XmsgNodeShutdown.DisconnectLapb(lapb, Log);
            };

            paths.Attach(line.Path, adapter);
            adapter.Initiate();
            try
            {
                await adapter.RunAsync(stoppingToken, TimeSpan.FromMilliseconds(TickMs));
            }
            catch (OperationCanceledException)
            {
                // The node is stopping.
            }
            catch (System.IO.IOException ex)
            {
                Telemetry.Log(LogLevel.Warning, ex, $"XMSG node {self}: the HDLC line {line.Where} failed.",
                    new KeyValuePair<string, string>("peer", peer.ToString()));
            }
            finally
            {
                // Off the node before the adapter goes: what was still queued for it moves to
                // another path that is up.
                line.Heard = false;
                paths.Detach(line.Path);
            }
        }

        /// <summary>
        /// Opens an HDLC line, trying again every few seconds until it opens or the node stops.
        /// </summary>
        /// <param name="mode">
        /// The way of the line, in lower case: <c>tcp_client</c>, <c>tcp_server</c> or the serial way.
        /// </param>
        /// <param name="where">
        /// The line in words, for the log.
        /// </param>
        /// <param name="token">
        /// Stops the trying.
        /// </param>
        /// <returns>
        /// The open line, or null when the node stopped first.
        /// </returns>
        /// <remarks>
        /// A machine is often started after RetroServer, so a line that cannot be opened yet is said
        /// once and tried again, as the Ethernet backend keeps dialling its hub.
        /// </remarks>
        private async Task<IByteDuplex?> OpenLineAsync(string mode, string where, CancellationToken token)
        {
            bool told = false;
            while (!token.IsCancellationRequested)
            {
                try
                {
                    if (mode == HdlcSerialWay)
                    {
                        // The same HDLC byte stream as over TCP, on a cable: 8N1, no flow control.
                        RetroIO.Protocols.Xmsg.Hosting.FileSources.SerialPortOpener open =
                            _options.SerialPortOpener ?? SerialBridgeTransport.OpenPort;
                        return new SerialBridgeTransport(open(_options.SerialPort!, _options.SerialSpeed));
                    }

                    if (mode == XmsgNodeServiceOptions.HdlcTcpConnect)
                    {
                        return await TcpBridgeTransport.ConnectAsync(_options.HdlcHost, _options.HdlcPort, token);
                    }

                    if (!told)
                    {
                        Log($"XMSG node: waiting for the HDLC line to connect to {where}.");
                        told = true;
                    }

                    return await TcpBridgeTransport.ListenAsync(_options.HdlcPort, token);
                }
                catch (OperationCanceledException)
                {
                    return null;
                }
                catch (Exception ex) when (ex is System.Net.Sockets.SocketException || ex is System.IO.IOException || ex is UnauthorizedAccessException)
                {
                    if (!told)
                    {
                        Telemetry.Log(LogLevel.Warning, ex, $"XMSG node: the HDLC line {where} could not be opened; trying again every {LineRetry.TotalSeconds:0} s.",
                            new KeyValuePair<string, string>("line", where));
                        told = true;
                    }
                }

                try
                {
                    await Task.Delay(LineRetry, token);
                }
                catch (OperationCanceledException)
                {
                    return null;
                }
            }

            return null;
        }

        /// <summary>
        /// Checks the settings of the HDLC lines that are switched on.
        /// </summary>
        /// <returns>
        /// Null when they are usable, or why not in plain words.
        /// </returns>
        private string? CheckHdlcSettings()
        {
            if (_options.HdlcSerialEnabled)
            {
                if (string.IsNullOrWhiteSpace(_options.SerialPort))
                {
                    return "the HDLC line on a serial port is switched on, but no port is set.";
                }

                if (Array.IndexOf(SerialBridgeTransport.Speeds, _options.SerialSpeed) < 0)
                {
                    return "the serial speed " + _options.SerialSpeed + " is not one of " + string.Join(", ", SerialBridgeTransport.Speeds) + ".";
                }
            }

            if (!_options.HdlcTcpEnabled)
            {
                return null;
            }

            string mode = (_options.HdlcTcpMode ?? string.Empty).ToLowerInvariant();
            if (mode != XmsgNodeServiceOptions.HdlcTcpConnect && mode != XmsgNodeServiceOptions.HdlcTcpWait)
            {
                return "the way of the HDLC line over TCP is not understood (tcp_client or tcp_server).";
            }

            if (_options.HdlcPort < 1 || _options.HdlcPort > 65535)
            {
                return "the HDLC TCP port must be 1 to 65535.";
            }

            if (mode == XmsgNodeServiceOptions.HdlcTcpConnect && string.IsNullOrWhiteSpace(_options.HdlcHost))
            {
                return "the HDLC line is dialled over TCP, but no host is set.";
            }

            return null;
        }

        /// <summary>
        /// Says where an HDLC line is, for the log.
        /// </summary>
        /// <param name="mode">
        /// The way of the line, in lower case.
        /// </param>
        /// <returns>
        /// The line in words.
        /// </returns>
        private string DescribeLine(string mode)
        {
            if (mode == HdlcSerialWay)
            {
                return "serial " + _options.SerialPort + " at " + _options.SerialSpeed + " bits per second";
            }

            if (mode == XmsgNodeServiceOptions.HdlcTcpConnect)
            {
                return "tcp " + _options.HdlcHost + ":" + _options.HdlcPort;
            }

            return "tcp port " + _options.HdlcPort + " on 127.0.0.1 (waiting)";
        }

        /// <summary>
        /// Says which links are on, for the start-up line.
        /// </summary>
        /// <param name="tcpLine">
        /// The HDLC line over TCP, or null.
        /// </param>
        /// <param name="serialLine">
        /// The HDLC line on a serial port, or null.
        /// </param>
        /// <returns>
        /// The links in words.
        /// </returns>
        private string DescribeLinks(HdlcLine? tcpLine, HdlcLine? serialLine)
        {
            System.Text.StringBuilder text = new System.Text.StringBuilder(128);
            if (_options.EthernetEnabled)
            {
                text.Append("Ethernet ").Append(_options.Ethernet);
            }

            if (tcpLine != null)
            {
                text.Append(text.Length > 0 ? " and " : string.Empty).Append("HDLC ").Append(tcpLine.Where);
            }

            if (serialLine != null)
            {
                text.Append(text.Length > 0 ? " and " : string.Empty).Append("HDLC ").Append(serialLine.Where);
            }

            return text.ToString();
        }

        /// <summary>
        /// Makes the host the connected programs' requests are done in.
        /// </summary>
        /// <param name="bridge">
        /// The programs' server on the node.
        /// </param>
        /// <returns>
        /// The host.
        /// </returns>
        private PluginServerHost CreatePrograms(XmsgKernelServer bridge)
        {
            return new PluginServerHost(bridge, new XroutDirectory())
            {
                Token = _options.ProgramToken,
                // The programs' log lines go into the same logging as RetroServer's own lines.
                Logs = _loggerFactory,
                LogMinimum = _options.ProgramLogMinimum,
            };
        }

        /// <summary>
        /// Builds the routes: ourselves, and the one peer as a neighbour on link 1.
        /// </summary>
        /// <param name="self">
        /// Our system number.
        /// </param>
        /// <param name="peer">
        /// The peer's system number.
        /// </param>
        /// <returns>
        /// The routes.
        /// </returns>
        private static List<RoutingTableEntry> BuildRoutes(ushort self, ushort peer)
        {
            TopologyConfig topology = new TopologyConfig { Self = self };
            topology.Nodes.Add(new TopologyNode { Id = self, Reach = "local" });
            topology.Nodes.Add(new TopologyNode { Id = peer, Reach = "neighbour", Link = 1 });
            return topology.BuildRoutingEntries(self);
        }

        /// <summary>
        /// Makes the file server, when the host built a store for it.
        /// </summary>
        /// <returns>
        /// The file server, or null for none.
        /// </returns>
        /// <remarks>
        /// A store that cannot be read is reported and the node runs without the file server rather
        /// than not at all.
        /// </remarks>
        private RetroIO.Protocols.Xmsg.Servers.Fa.FaServer? CreateFileServer()
        {
            if (_options.FilePacks == null && _options.FileStore == null)
            {
                return null;
            }

            try
            {
                RetroIO.Protocols.Xmsg.Ndfs.FaPackSet packs = _options.FilePacks
                    ?? RetroIO.Protocols.Xmsg.Ndfs.FaPackSet.Single(_options.FileStore!);
                return XmsgNodeBuilder.CreateFileServer(packs, 0, _options.StateDirectory!, Log);
            }
            catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException)
            {
                Telemetry.Log(LogLevel.Error, ex, "XMSG node: the file server's files could not be read; the file server is OFF.",
                    new KeyValuePair<string, string>("location", _options.FileStore != null ? _options.FileStore.Location : "packs"));
                return null;
            }
        }

        /// <summary>
        /// Opens the gRPC port client and server programs connect to.
        /// </summary>
        /// <param name="programs">
        /// The host that does their requests.
        /// </param>
        /// <param name="token">
        /// Cancels the start.
        /// </param>
        /// <returns>
        /// The running web host.
        /// </returns>
        /// <remarks>
        /// Its own small web host, HTTP/2 only and without TLS: gRPC needs HTTP/2, and an endpoint
        /// that also offers HTTP/1 without TLS can only ever give HTTP/1. Kept apart from the
        /// management API so neither one's address settings change the other.
        /// </remarks>
        private async Task<WebApplication> StartProgramPortAsync(PluginServerHost programs, CancellationToken token)
        {
            WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(kestrel =>
                kestrel.Listen(IPAddress.Parse(_options.PluginBindAddress), _options.PluginPort,
                    listen => listen.Protocols = HttpProtocols.Http2));
            builder.Services.AddGrpc();
            builder.Services.AddSingleton(programs);

            WebApplication web = builder.Build();
            web.MapGrpcService<PluginConnectionService>();
            await web.StartAsync(token);
            return web;
        }

        /// <summary>
        /// Gives the file the frame log goes to: <see cref="XmsgNodeServiceOptions.FrameLogPath"/>, taken
        /// inside the state folder when it is relative, or <c>xmsg-frames.log</c> there when it is empty.
        /// </summary>
        /// <param name="options">
        /// The node's settings.
        /// </param>
        /// <returns>
        /// The file path.
        /// </returns>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="options"/> is null.
        /// </exception>
        public static string FrameLogFile(XmsgNodeServiceOptions options)
        {
            if (options == null)
            {
                throw new ArgumentNullException(nameof(options));
            }

            string file = string.IsNullOrWhiteSpace(options.FrameLogPath) ? "xmsg-frames.log" : options.FrameLogPath.Trim();
            return System.IO.Path.IsPathRooted(file) ? file : System.IO.Path.Combine(options.StateDirectory ?? string.Empty, file);
        }

        /// <summary>
        /// Opens the frame log when it is switched on.
        /// </summary>
        /// <returns>
        /// The log; null when it is off, or when it could not be opened (logged as an error, and the
        /// node then does not start, so a recording that was asked for is never silently missing).
        /// </returns>
        private XmsgFrameLog? OpenFrameLog()
        {
            if (!_options.FrameLogEnabled)
            {
                return null;
            }

            string file = FrameLogFile(_options);
            try
            {
                XmsgFrameLog frameLog = new XmsgFrameLog(file, _options.FrameLogMaxBytes, _options.FrameLogFiles, Log);
                Telemetry.Log(LogLevel.Information, "XMSG node: recording every frame on every link to " + frameLog.FilePath + ".",
                    new KeyValuePair<string, string>("frameLog", frameLog.FilePath));
                return frameLog;
            }
            catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
            {
                Telemetry.Log(LogLevel.Error, ex, "XMSG node: the frame log could not be opened; the node is not started.",
                    new KeyValuePair<string, string>("frameLog", file));
                return null;
            }
        }

        /// <inheritdoc/>
        public override void Dispose()
        {
            // The meter goes with the service, so a stopped node leaves no instruments behind.
            Telemetry.Dispose();
            base.Dispose();
        }

        /// <summary>
        /// Sends one of the node's own lines to the log.
        /// </summary>
        /// <param name="message">
        /// The line.
        /// </param>
        private void Log(string message)
        {
            Telemetry.Log(LogLevel.Information, message);
        }

        /// <summary>
        /// The way of the HDLC line on a serial port, inside the service.
        /// </summary>
        private const string HdlcSerialWay = "serial";

        /// <summary>
        /// One HDLC line of the node: how it is reached, its path on the node, and whether its
        /// LAPB has come up to the peer.
        /// </summary>
        private sealed class HdlcLine
        {
            /// <summary>
            /// Initialises the line.
            /// </summary>
            /// <param name="mode">
            /// The way of the line, in lower case.
            /// </param>
            /// <param name="where">
            /// The line in words.
            /// </param>
            public HdlcLine(string mode, string where)
            {
                Mode = mode;
                Where = where;
            }

            /// <summary>
            /// Gets the way of the line, in lower case.
            /// </summary>
            public string Mode { get; }

            /// <summary>
            /// Gets the line in words.
            /// </summary>
            public string Where { get; }

            /// <summary>
            /// Gets or sets the line's path number on the node.
            /// </summary>
            public int Path { get; set; }

            /// <summary>
            /// Gets or sets a value indicating whether LAPB is up to the peer on the open line.
            /// Written on the line's loop, read on the node's.
            /// </summary>
            public bool Heard
            {
                get { return Volatile.Read(ref _heard); }
                set { Volatile.Write(ref _heard, value); }
            }

            private bool _heard;
        }
    }
}
