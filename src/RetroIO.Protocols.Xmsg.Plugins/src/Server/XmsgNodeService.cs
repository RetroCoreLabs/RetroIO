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
using RetroIO.Protocols.Xmsg.ListNames;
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
    /// TAD terminal server and every name a connected program claimed. A client program opens its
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
    public sealed class XmsgNodeService : RetroModule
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

        /// <summary>
        /// How many paths each machine may have: Ethernet, an HDLC line dialled over TCP, an HDLC line on a serial port,
        /// and one HDLC line that called the listener.
        /// </summary>
        private const int PathsPerMachine = 4;

        /// <summary>
        /// The most machines the Ethernet hub may give links to (EthernetHubMachines remarks).
        /// </summary>
        private const int MaxEthernetMachines = 256;

        /// <summary>
        /// How often a running node asks whether the COSMOS file server is switched on (FollowFileServerSwitch). The
        /// ask reads the settings file, so it is not done every 20 ms tick.
        /// </summary>
        private static readonly TimeSpan FileServerCheckEvery = TimeSpan.FromSeconds(1);

        /// <summary>
        /// Machines that have come up on the Ethernet hub since start (EthernetHubMachines.MachineAdded).
        /// </summary>
        private int _hubMachines;

        private readonly RetroIO.Security.Firewall.FirewallEngine? _firewall;
        /// <summary>
        /// The node's settings, made again at each start when <see cref="_makeOptions"/> is set.
        /// </summary>
        private XmsgNodeServiceOptions _options;

        /// <summary>
        /// Makes the settings again at each start, or null when they were given once.
        /// </summary>
        private readonly Func<XmsgNodeServiceOptions>? _makeOptions;

        /// <summary>
        /// Machines that came up on an HDLC line, queued by the line's thread for the node's loop (AddNeighbours).
        /// </summary>
        private readonly System.Collections.Concurrent.ConcurrentQueue<ushort> _newMachines = new System.Collections.Concurrent.ConcurrentQueue<ushort>();

        /// <summary>
        /// The machines that have a line to the HDLC listener up now; a second line claiming one of them is refused.
        /// </summary>
        private readonly HashSet<ushort> _listenerMachines = new HashSet<ushort>();

        /// <summary>
        /// The machines the list of HDLC lines lets dial in, or null when the list names none (then the older
        /// listener takes any machine). Set at start, read by every line.
        /// </summary>
        private volatile List<ushort>? _dialInMachines;

        /// <summary>
        /// How the HDLC listener's lines are carried: plain TCP, or TLS when the list's dial-in lines say <c>tls</c>. Set
        /// at start.
        /// </summary>
        private XmsgLinkSecurity _listenerSecurity;

        /// <summary>
        /// The node's certificate, loaded at start when the TLS listener or the TLS program port needs it; else null.
        /// </summary>
        private System.Security.Cryptography.X509Certificates.X509Certificate2? _certificate;

        /// <summary>
        /// Machines on the Ethernet hub, other than the configured peer, whose link confirmed a new connection; queued by
        /// the hub's thread for the node's loop, which sends them the XMSG INIT.
        /// </summary>
        private readonly System.Collections.Concurrent.ConcurrentQueue<ushort> _hubConnectionsOpened = new System.Collections.Concurrent.ConcurrentQueue<ushort>();

        /// <summary>
        /// Machines whose HDLC line just came up, to be sent the restart announcement on the node's thread when
        /// <see cref="XmsgNodeServiceOptions.HdlcAnnounceRestart"/> is on.
        /// </summary>
        private readonly System.Collections.Concurrent.ConcurrentQueue<ushort> _hdlcLinesUp = new System.Collections.Concurrent.ConcurrentQueue<ushort>();

        /// <summary>
        /// Lines to the HDLC listener whose LAPB is up to a machine now.
        /// </summary>
        private int _listenerLinesUp;

        /// <summary>
        /// The node's links to every machine while it runs, for <see cref="Routes"/>; null when it is not running.
        /// </summary>
        private volatile PeerLinkTable? _machines;

        /// <summary>
        /// The machines reached through a neighbour, machine then neighbour, as read at start. Never changed after.
        /// </summary>
        private List<KeyValuePair<ushort, ushort>> _reachedThrough = new List<KeyValuePair<ushort, ushort>>();

        /// <summary>
        /// The names of far machines from the setting RemoteNames, read at start.
        /// </summary>
        private XmsgRemoteNames _remoteNames = XmsgRemoteNames.Empty;
        private readonly ILogger _logger;
        private readonly ILoggerFactory _loggerFactory;

        /// <summary>
        /// Datagrams held back behind the send window since start.
        /// </summary>
        private long _datagramsParked;

        /// <summary>
        /// Completed with the bound port of each listener once it is open (see <see cref="ProgramPortOpened"/>,
        /// <see cref="HdlcListenerPortOpened"/> and <see cref="ConsolePortOpened"/>).
        /// </summary>
        private TaskCompletionSource<int> _programPortOpened = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        private TaskCompletionSource<int> _hdlcListenerPortOpened = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        private TaskCompletionSource<int> _consolePortOpened = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>
        /// The program port's endpoint settings, kept so the bound port can be read after start.
        /// </summary>
        private ListenOptions? _programEndpoint;

        /// <summary>
        /// New network connections to the peer confirmed since start; each one sends the XMSG INIT.
        /// </summary>
        private long _connectionsOpened;

        // What one run holds, ended by the stop.
        private CancellationTokenSource? _runStop;
        private Task _runTask = Task.CompletedTask;

        // The last reason the file server's packs could not be made that was logged, so it is said once, not each second.
        private string _lastPacksProblem = string.Empty;

        /// <summary>
        /// The name of the node's metrics and log: the .NET meter name and the source in the API.
        /// </summary>
        public new const string TelemetryName = "RetroIO.XmsgNode";

        /// <summary>
        /// Initialises the service.
        /// </summary>
        /// <param name="options">
        /// The node's settings.
        /// </param>
        /// <param name="loggerFactory">
        /// Where log lines go, or null to discard them.
        /// </param>
        /// <param name="firewall">
        /// RetroServer's firewall, asked about every caller of the HDLC listener before its line is taken; null for
        /// none (a test, or a host with no firewall).
        /// </param>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="options"/> is null.
        /// </exception>
        public XmsgNodeService(XmsgNodeServiceOptions options, ILoggerFactory? loggerFactory, RetroIO.Security.Firewall.FirewallEngine? firewall = null)
            : this(options, null, loggerFactory, firewall)
        {
        }

        /// <summary>
        /// Initialises the service with settings that are made again at every start.
        /// </summary>
        /// <param name="makeOptions">
        /// Makes the node's settings; called at each start only (never here), so a settings file that cannot be read fails
        /// that start with the reason. Until the first start the node holds empty settings, which nothing reads.
        /// </param>
        /// <param name="loggerFactory">
        /// Where log lines go, or null to discard them.
        /// </param>
        /// <param name="firewall">
        /// RetroServer's firewall, or null for none.
        /// </param>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="makeOptions"/> is null.
        /// </exception>
        /// <remarks>
        /// RetroServer switches the node on and off while it runs (one service object, started again). Settings saved
        /// while it was off apply at the next switch-on only when they are read again then.
        /// </remarks>
        public XmsgNodeService(Func<XmsgNodeServiceOptions> makeOptions, ILoggerFactory? loggerFactory, RetroIO.Security.Firewall.FirewallEngine? firewall = null)
            : this(new XmsgNodeServiceOptions(), makeOptions ?? throw new ArgumentNullException(nameof(makeOptions)), loggerFactory, firewall)
        {
        }

        private XmsgNodeService(XmsgNodeServiceOptions options, Func<XmsgNodeServiceOptions>? makeOptions, ILoggerFactory? loggerFactory, RetroIO.Security.Firewall.FirewallEngine? firewall)
            : base("XMSG node", MakeTelemetry(loggerFactory))
        {
            _makeOptions = makeOptions;
            _firewall = firewall;
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _loggerFactory = loggerFactory ?? NullLoggerFactory.Instance;
            _logger = _loggerFactory.CreateLogger<XmsgNodeService>();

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
        /// Gets the TLS certificate the current run loaded (TLS lines or the program port), or null. Each run loads its
        /// own and closes it when it ends.
        /// </summary>
        public System.Security.Cryptography.X509Certificates.X509Certificate2? TlsCertificate => _certificate;

        /// <summary>
        /// Gets a value indicating whether the link has heard from the peer.
        /// </summary>
        public bool PeerHeard { get; private set; }

        /// <summary>
        /// Gets the number of programs connected right now.
        /// </summary>
        public int ConnectedPrograms { get; private set; }

        /// <summary>
        /// Gets a task that gives the TCP port the program port is listening on, once it is open.
        /// </summary>
        /// <remarks>
        /// With <see cref="XmsgNodeServiceOptions.PluginPort"/> set to 0 the system picks a free port when the node
        /// binds it, and this is the only way to learn which one. Taking a "free" port beforehand and handing it to
        /// the node does not work: another program can take it in between. The task never completes when the port
        /// could not be opened.
        /// </remarks>
        public Task<int> ProgramPortOpened
        {
            get { return _programPortOpened.Task; }
        }

        /// <summary>
        /// Gets a task that gives the TCP port the HDLC listener (dial-in lines) is listening on, once it is open.
        /// </summary>
        /// <remarks>
        /// With <see cref="XmsgNodeServiceOptions.HdlcPort"/> set to 0 for a node that only listens, the system picks
        /// a free port when the listener binds it, and this gives it. The task never completes when the node has no
        /// HDLC listener.
        /// </remarks>
        public Task<int> HdlcListenerPortOpened
        {
            get { return _hdlcListenerPortOpened.Task; }
        }

        /// <summary>
        /// Gets a task that gives the TCP port the login console is listening on, once it is open.
        /// </summary>
        /// <remarks>
        /// The console is off when <see cref="XmsgNodeServiceOptions.ConsolePort"/> is 0, so a test that wants a
        /// console on a port the system picks cannot use 0; it sets <see cref="XmsgNodeServiceOptions.ConsoleAnyPort"/>
        /// and reads the port here. The task never completes when the console is not started.
        /// </remarks>
        public Task<int> ConsolePortOpened
        {
            get { return _consolePortOpened.Task; }
        }

        /// <summary>
        /// Runs one start of the node: from the settings read now up to the end of its pump loop. Completes
        /// <paramref name="started"/> once the node is up, or ends early (logging why) when it cannot start.
        /// </summary>
        /// <param name="stoppingToken">
        /// Ends the run (the stop).
        /// </param>
        /// <param name="started">
        /// Completed when the node is up.
        /// </param>
        /// <returns>
        /// Completes when the run has ended and closed what it opened.
        /// </returns>
        private async Task RunAsync(CancellationToken stoppingToken, TaskCompletionSource started)
        {
            if (_makeOptions != null)
            {
                // The settings as saved now, not as they were when the host was built.
                _options = _makeOptions() ?? throw new InvalidOperationException("The node's settings could not be made.");
            }

            // What could not be used while the settings were made, and was left at its default (RetroServer used to
            // write these on the console, where nobody running it as a service sees them).
            for (int i = 0; i < _options.SettingsWarnings.Count; i++)
            {
                Telemetry.Log(LogLevel.Warning, "XMSG node: " + _options.SettingsWarnings[i]);
            }

            // Only our own number is needed. The peer's is optional (Ronny, 2026-12-25): a machine on an HDLC line says
            // its own number in its link start (SABM, UA and RR carry it in their first two bytes; measured in the
            // D100-D102 recording of 2026-07-05), and a machine on the Ethernet hub is learned when it addresses us.
            if (_options.SystemNumber == 0)
            {
                Telemetry.Log(LogLevel.Error, "XMSG node: the node's own system number is required; the node is not started.");
                return;
            }

            if (string.IsNullOrEmpty(_options.StateDirectory))
            {
                Telemetry.Log(LogLevel.Error, "XMSG node: no state folder configured; the node is not started.");
                return;
            }

            // THE LIST OF HDLC LINES (dial in / dial out), read first: a list that cannot be read, or that names a
            // link security nothing carries, stops the node with the reason (XmsgHdlcLinks remarks).
            if (!XmsgHdlcLinks.TryParse(_options.HdlcLinks, out List<XmsgHdlcLink> hdlcLinks, out string? linksError))
            {
                Telemetry.Log(LogLevel.Error, "XMSG node: the list of HDLC lines: " + linksError + " The node is not started.",
                    new KeyValuePair<string, string>("hdlcLinks", _options.HdlcLinks ?? string.Empty));
                return;
            }

            _dialInMachines = null;
            List<XmsgHdlcLink> dialOut = new List<XmsgHdlcLink>();
            for (int i = 0; i < hdlcLinks.Count; i++)
            {
                if (hdlcLinks[i].Direction == XmsgHdlcLinkDirection.DialIn)
                {
                    _dialInMachines ??= new List<ushort>();
                    _dialInMachines.Add(hdlcLinks[i].Machine);
                }
                else
                {
                    dialOut.Add(hdlcLinks[i]);
                }
            }

            // TLS AND WHO MAY CALL FROM ANOTHER COMPUTER, checked before anything opens (XmsgLinkSecurity, Phase F).
            string? securityRefused = CheckSecurity(hdlcLinks, dialOut);
            if (securityRefused != null)
            {
                Telemetry.Log(LogLevel.Error, "XMSG node: " + securityRefused + " The node is not started.");
                return;
            }

            // NO LINK ON: the node does not start, the same as a link setting that cannot be used.
            // A node with no way to its peer would only hold the program port open for nothing.
            if (!_options.EthernetEnabled && !_options.HdlcTcpEnabled && !_options.HdlcSerialEnabled && hdlcLinks.Count == 0)
            {
                Telemetry.Log(LogLevel.Error, "XMSG node: no link is switched on (Ethernet, HDLC over TCP, HDLC on a serial port, the list of HDLC lines); the node is not started.");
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
            if (!XmsgReachedThrough.TryParse(_options.ReachedThrough, self, out List<KeyValuePair<ushort, ushort>> reachedThrough, out string? throughError))
            {
                Telemetry.Log(LogLevel.Error, "XMSG node: machines reached through a neighbour: " + throughError + " The node is not started.",
                    new KeyValuePair<string, string>("reachedThrough", _options.ReachedThrough ?? string.Empty));
                return;
            }

            if (!XmsgRemoteNames.TryParse(_options.RemoteNames, out XmsgRemoteNames remoteNames, out string? namesError))
            {
                Telemetry.Log(LogLevel.Error, "XMSG node: names of far machines: " + namesError + " The node is not started.",
                    new KeyValuePair<string, string>("remoteNames", _options.RemoteNames ?? string.Empty));
                return;
            }

            _remoteNames = remoteNames;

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

            // ONE NODE, MANY MACHINES. The table hands each datagram to the links of the machine its
            // SINTRAN header names (PeerLinkTable remarks); the configured peer's links are the first
            // entry, and every machine that calls the HDLC listener gets its own.
            using PeerLinkTable machines = new PeerLinkTable("node:" + self) { Log = Log, FrameLog = frameLog, LocalSystem = self };

            // NO PEER NUMBER SET (0): no machine is made up front. Every machine gets its entry when its link says who it
            // is: an HDLC line from its link start (RunCalledLineAsync), the Ethernet hub when the machine addresses us.
            MultiPathLink? paths = peer != 0 ? machines.GetOrAddPeer(peer, PathsPerMachine) : null;
            for (int i = 0; i < reachedThrough.Count; i++)
            {
                machines.SetRoute(reachedThrough[i].Key, reachedThrough[i].Value);
            }

            _reachedThrough = reachedThrough;

            // The bridge: every connected program's ports and names live in its kernel and name table.
            // The kernel seeds the random part of its port words from SINTRAN's clock cell ATIM2, the 20 ms count
            // since the node started, as the real XMSG kernel does (XmsgRandomGenerator, XmsgSintranClock).
            XmsgKernelServer bridge = XmsgKernelServer.Create(self, new XmsgSintranClock().ReadAtim2, BridgeName, 4);
            PluginServerHost programs = CreatePrograms(bridge);
            XmsgTadGateway gateway = new XmsgTadGateway(self);
            // The routes are one list the node keeps reading (its name table holds it), refilled on the
            // node's own loop when a machine first comes up on a line (AddNeighbours).
            List<ushort> neighbours = new List<ushort>();
            if (peer != 0)
            {
                neighbours.Add(peer);
            }

            List<RoutingTableEntry> routes = BuildRoutes(self, neighbours, reachedThrough);
            RetroIO.Protocols.Xmsg.Servers.Fa.FaServer? fileServer = CreateFileServer(out RetroIO.Protocols.Xmsg.Ndfs.FaPackSet? servedPacks);

            // The paths in the order they are tried for sending: Ethernet, HDLC over TCP, HDLC on a
            // serial port. The order is our rule, not measured (MultiPathLink remarks).
            // ONE HUB CONNECTION FOR EVERY MACHINE ON IT. The hub object owns the backend; the configured
            // peer's link and every machine that addresses us later share it (EthernetHubMachines remarks).
            using EthernetHubMachines? hub = backend == null
                ? null
                : new EthernetHubMachines(backend, self, machines, PathsPerMachine, MaxEthernetMachines, "Ethernet " + _options.Ethernet) { Log = Log };
            EthernetLink? ethernet = null;
            int ethernetPath = -1;
            if (hub != null && paths != null)
            {
                ethernet = hub.AddConfigured(peer);
                EthernetLink carried = ethernet;

                // The hub connection is part of being up: a hub that went away cannot carry frames.
                ethernetPath = paths.AddPath("Ethernet " + _options.Ethernet, XmsgLinkKind.Ethernet, false, () => carried.IsBackendConnected);
            }

            HdlcLine? tcpLine = null;
            bool oldListener = _options.HdlcTcpEnabled
                && string.Equals(_options.HdlcTcpMode, XmsgNodeServiceOptions.HdlcTcpWait, StringComparison.OrdinalIgnoreCase);

            // A dial-in entry in the list also needs the listener, whatever the older single line is set to.
            bool hdlcListener = oldListener || _dialInMachines != null;
            if (_options.HdlcTcpEnabled && !oldListener)
            {
                string mode = _options.HdlcTcpMode.ToLowerInvariant();
                tcpLine = new HdlcLine(mode, DescribeLine(mode));
                if (paths != null)
                {
                    tcpLine.Path = paths.AddPath("HDLC " + tcpLine.Where, XmsgLinkKind.HdlcTcp, true, null);
                }
            }

            if (hdlcListener && paths != null)
            {
                // The configured peer's place for a line that calls the listener, kept in the sending order
                // (Ethernet, HDLC over TCP, serial). A call from that peer takes this free path (ClaimPath);
                // without it the call would get a path behind the serial line.
                paths.AddPath("HDLC " + DescribeLine(XmsgNodeServiceOptions.HdlcTcpWait), XmsgLinkKind.HdlcTcp, true, null);
            }

            HdlcLine? serialLine = null;
            if (_options.HdlcSerialEnabled)
            {
                serialLine = new HdlcLine(HdlcSerialWay, DescribeLine(HdlcSerialWay));
                if (paths != null)
                {
                    serialLine.Path = paths.AddPath("HDLC " + serialLine.Where, XmsgLinkKind.HdlcSerial, true, null);
                }
            }

            XmsgHostedNode node = XmsgNodeBuilder.Build(machines, self, routes, new XmsgNodeOptions
            {
                FileServer = fileServer,
                StateDirectory = _options.StateDirectory,
                Motd = _options.Motd,
                // Ronny, 2026-12-09: a SINTRAN user's CONNECT-TO logs in with the same check as the console
                // (RetroServer's users, and the XMSG console right), never a fixed SYSTEM/SYSTEM. With no user
                // store nobody can log in.
                TadUsers = new RetroIO.Protocols.Xmsg.Servers.Tad.TadUserDirectory(TadLoginCheck),
                Log = Log,
                // Frames from every link are queued and handled on this service's own loop, the one
                // thread that touches the node.
                DeliverInboundOnPump = true,
                // The console's gateway: one terminal session per console user, run on this loop.
                ExtraServers = new IXmsgServer[] { bridge, gateway },
            });

            // A program's letter to a name on another machine names that machine as XROUT knows it
            // (D100); the node's own name table holds those names, as XROUT's does.
            programs.FindSystem = (string systemName) => FindSystemByName(node.Host.NameTable, systemName);
            // The machine is on the route table (its name is in the name table), so its link may be
            // opened before it has spoken, as the console gateway does.
            programs.OpenLink = (ushort machine) => node.Host.ServerHost.OpenLink(machine);

            // The console opens the link to a machine on the route table before its first frame, so it
            // can reach a machine that has not addressed us yet; called on this loop (DrainPending).
            gateway.OpenLink = (ushort machine) =>
            {
                XmsgNodeRoute[] known = Routes();
                for (int i = 0; i < known.Length; i++)
                {
                    if (known[i].System == machine)
                    {
                        node.Host.ServerHost.OpenLink(machine);
                        return true;
                    }
                }

                return false;
            };

            // The TAD terminal's "xmsg" command reads the link counters of every machine. The TAD server
            // runs on this loop, as the table's machines are added on it.
            node.TadServer.XmsgStatistics = machines.FormatStatisticsReport;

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

                paths!.Attach(ethernetPath, ethernet);
                hub!.Start();
                if (!ethernet.Start())
                {
                    Telemetry.Log(LogLevel.Error, "XMSG node: the Ethernet link did not start; the node is not running.",
                        new KeyValuePair<string, string>("system", self.ToString()),
                        new KeyValuePair<string, string>("ethernet", _options.Ethernet ?? string.Empty));
                    return;
                }
            }
            else if (hub != null)
            {
                // No peer number: the hub connection only, and a link for each machine that addresses us (below).
                // Nothing is sent to a machine until it has spoken first, because the node has no list of the
                // machines on the segment yet (RetroIO PLAN, "Ethernet: the machines reachable on the segment").
                hub.Start();
            }

            if (hub != null)
            {
                // Every other machine that addresses us gets its own link on the same hub. Its routes and
                // its XMSG INIT are done on the node's loop, as for a machine on the HDLC listener.
                hub.MachineAdded += delegate (ushort system, EthernetLink link)
                {
                    link.DatagramParked += delegate (EthernetLink parkedOn, int byteCount, int queueDepth)
                    {
                        Interlocked.Increment(ref _datagramsParked);
                        Log($"[link] {parkedOn.Name}: datagram of {byteCount} bytes held back, {queueDepth} waiting ({parkedOn.ParkedDetail})");
                    };
                    Interlocked.Increment(ref _hubMachines);
                    _newMachines.Enqueue(system);
                };
                hub.ConnectionOpened += delegate (ushort system, EthernetLink link)
                {
                    if (system != peer)
                    {
                        _hubConnectionsOpened.Enqueue(system);
                    }
                };
                hub.StartLearning();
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
                return;
            }

            // The login console, when it is switched on (a port) and has a way to check passwords.
            using CancellationTokenSource consoleStop = new CancellationTokenSource();
            Task consoleTask = StartConsole(self, gateway, consoleStop.Token);

            // The HDLC lines run on their own loops until the node stops; their own token, so they
            // stop only after the TAD users have been logged out over them.
            using CancellationTokenSource linesStop = new CancellationTokenSource();
            // With a peer number the line is a path of that peer (RunHdlcLineLoopAsync); without one the line learns its
            // machine from the link start, as a line that calls the listener does (RunLearnedLineLoopAsync).
            Task tcpTask = tcpLine == null ? Task.CompletedTask
                : paths != null ? RunHdlcLineLoopAsync(tcpLine, paths, peer, linesStop.Token) : RunLearnedLineLoopAsync(tcpLine, machines, linesStop.Token);
            Task serialTask = serialLine == null ? Task.CompletedTask
                : paths != null ? RunHdlcLineLoopAsync(serialLine, paths, peer, linesStop.Token) : RunLearnedLineLoopAsync(serialLine, machines, linesStop.Token);
            Task listenerTask = hdlcListener ? RunHdlcListenerAsync(machines, linesStop.Token) : Task.CompletedTask;

            // One loop per dial-out line in the list, each dialling its machine again whenever its line closes.
            Task[] dialOutTasks = new Task[dialOut.Count];
            for (int i = 0; i < dialOut.Count; i++)
            {
                dialOutTasks[i] = RunDialOutLineAsync(dialOut[i], machines, linesStop.Token);
            }

            // Shown by Routes() from here until the node stops.
            _machines = machines;
            Telemetry.Log(LogLevel.Information,
                $"XMSG node {self} is up, {(peer != 0 ? "peer " + peer : "machines learned from their links")}, on {DescribeLinks(tcpLine, serialLine, hdlcListener, dialOut)}. Programs connect to {(_options.PluginTlsEnabled ? "https" : "http")}://{_options.PluginBindAddress}:{_programEndpoint!.IPEndPoint!.Port}.",
                new KeyValuePair<string, string>("system", self.ToString()),
                new KeyValuePair<string, string>("peer", peer.ToString()));
            started.TrySetResult();

            // WAIT FOR THE HUB CONNECTION BEFORE THE REOPEN. The TCP backend connects on its own
            // thread and drops every frame sent before that, so a reopen sent at once was lost, the
            // link waited for ever for a confirm with its send window at 0, and every answer to the
            // peer was held back (live test from D102, 2026-11-22: "NO ANSWER FROM REMOTE SYSTEM").
            // Checked every turn of the loop, so the HDLC lines are served meanwhile.
            bool reopened = ethernet == null;

            // When the file server is next asked whether it is switched on (FollowFileServerSwitch).
            DateTime nextFileServerCheck = DateTime.UtcNow + FileServerCheckEvery;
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

                    while (_hubConnectionsOpened.TryDequeue(out ushort opened))
                    {
                        Interlocked.Increment(ref _connectionsOpened);
                        Telemetry.Log(LogLevel.Information, $"XMSG node {self}: new connection to {opened} on the Ethernet hub confirmed; sending the XMSG INIT first.",
                            new KeyValuePair<string, string>("peer", opened.ToString()));
                        node.Host.AnnounceRestartAndResetOurs(opened);
                    }

                    while (_hdlcLinesUp.TryDequeue(out ushort lineUp))
                    {
                        Telemetry.Log(LogLevel.Information, $"XMSG node {self}: HDLC line to {lineUp} is up; sending the XMSG restart announcement (HdlcAnnounceRestart is on).",
                            new KeyValuePair<string, string>("peer", lineUp.ToString()));
                        // Our count is set by D100's ANSWER, not by sending: a 13h puts it to 0, an
                        // INNAK keeps it (measured 2026-12-12; zeroing on send put a second node
                        // behind D100 and its connect letters went unanswered).
                        node.Host.AnnounceRestartResetOnAnswer(lineUp);
                    }

                    AddNeighbours(node, self, neighbours, routes);
                    FollowFileServerSwitch(node, ref servedPacks, ref nextFileServerCheck);
                    programs.Pump();
                    node.Host.Pump();

                    bool heard = (ethernet != null && ethernet.HasLearnedPeer)
                        || (tcpLine != null && tcpLine.Heard)
                        || (serialLine != null && serialLine.Heard)
                        || Volatile.Read(ref _listenerLinesUp) > 0
                        || Volatile.Read(ref _hubMachines) > 0;
                    if (heard && !PeerHeard)
                    {
                        Telemetry.Log(LogLevel.Information, peer != 0 ? $"XMSG node {self}: heard from {peer}; the link is up." : $"XMSG node {self}: a machine has come up on a link.",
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
                if (XmsgNodeShutdown.LogOutTadSessions(node, Log) > 0 && ethernet != null && paths != null
                    && string.Equals(paths.SendingPathName, "Ethernet " + _options.Ethernet, StringComparison.Ordinal))
                {
                    await XmsgNodeShutdown.WaitForEthernetQueueAsync(ethernet, ShutdownGrace, Log);
                }

                consoleStop.Cancel();
                await consoleTask;

                _machines = null;
                linesStop.Cancel();
                await Task.WhenAll(tcpTask, serialTask, listenerTask);
                await Task.WhenAll(dialOutTasks);
                hub?.Dispose();

                await web.StopAsync(CancellationToken.None);
                await web.DisposeAsync();
                Telemetry.Log(LogLevel.Information, $"XMSG node {self} stopped.");
            }
        }

        /// <summary>
        /// Starts the login console when <see cref="XmsgNodeServiceOptions.ConsolePort"/> is set and a
        /// login check is given; otherwise does nothing.
        /// </summary>
        /// <param name="self">
        /// This node's system number.
        /// </param>
        /// <param name="gateway">
        /// The node's console gateway, which <c>connect</c> opens its terminal sessions through.
        /// </param>
        /// <param name="token">
        /// Stops the console.
        /// </param>
        /// <returns>
        /// A task that completes when the console has stopped (at once when it was not started).
        /// </returns>
        private Task StartConsole(ushort self, XmsgTadGateway gateway, CancellationToken token)
        {
            if (_options.ConsolePort == 0 && !_options.ConsoleAnyPort)
            {
                return Task.CompletedTask;
            }

            if (_options.ConsoleLogin == null)
            {
                Telemetry.Log(LogLevel.Error,
                    "XMSG node: the console is not started - it has no way to check passwords.",
                    new KeyValuePair<string, string>("system", self.ToString()));
                return Task.CompletedTask;
            }

            XmsgConsole console = new XmsgConsole(self, _options.ConsoleLogin, Routes, () => DateTime.Now)
            {
                Opener = gateway.Open,
                RemoteNames = _remoteNames,
            };
            RetroIO.Protocols.Telnet.TelnetListener listener = new RetroIO.Protocols.Telnet.TelnetListener(
                IPAddress.Parse(_options.ConsoleBindAddress), _options.ConsoleAnyPort ? 0 : _options.ConsolePort, console.RunAsync, _options.ConsoleMaxUsers);
            try
            {
                listener.Start();
                _consolePortOpened.TrySetResult(listener.LocalEndPoint.Port);
            }
            catch (InvalidOperationException ex)
            {
                listener.Dispose();
                Telemetry.Log(LogLevel.Error, ex, "XMSG node: the console could not be started.",
                    new KeyValuePair<string, string>("address", _options.ConsoleBindAddress + ":" + _options.ConsolePort));
                return Task.CompletedTask;
            }

            Telemetry.Log(LogLevel.Information,
                $"XMSG node {self}: console on telnet {_options.ConsoleBindAddress}:{listener.LocalEndPoint.Port}.");
            return RunConsoleAsync(listener, token);
        }

        private static async Task RunConsoleAsync(RetroIO.Protocols.Telnet.TelnetListener listener, CancellationToken token)
        {
            using (listener)
            {
                await listener.RunAsync(token);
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
        /// THE XMSG RESTART ANNOUNCEMENT on HDLC is sent when LAPB comes up, unless
        /// <see cref="XmsgNodeServiceOptions.HdlcAnnounceRestart"/> is off (on by default since 2026-12-07;
        /// the measurements are in its remarks). Without it a node that lost its counters is not answered
        /// by D100. The RetroXmsg runner saw the link go down 400 ms after an announcement on 2026-08-04;
        /// that was not seen again on 2026-12-06.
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
        /// Runs one of the node's own HDLC lines (over TCP dialled, or on a serial port) when no peer number is set:
        /// opens it, learns the machine from its link start, and opens it again whenever it closes, until the node stops.
        /// </summary>
        /// <param name="line">
        /// The line.
        /// </param>
        /// <param name="machines">
        /// The node's links to its machines.
        /// </param>
        /// <param name="stoppingToken">
        /// Stops the line.
        /// </param>
        /// <returns>
        /// A task that ends when the line has stopped.
        /// </returns>
        /// <remarks>
        /// The machine is known by what it says, as for a line that calls the listener (RunCalledLineAsync): its SABM, UA
        /// and RR carry its system number in their first two bytes. Measured on the wire in the D100-D102 recording
        /// <c>2026-07-05-1629-tad-three-connect-sessions-with-d102-reboot-d100-d102.pcapng</c> (X25Emulator/pcap):
        /// <c>01 3F 00 64</c> is D100's SABM, <c>01 3F 00 66</c> D102's, and their UA and RR carry the same numbers.
        /// </remarks>
        private async Task RunLearnedLineLoopAsync(HdlcLine line, PeerLinkTable machines, CancellationToken stoppingToken)
        {
            ushort self = _options.SystemNumber;
            while (!stoppingToken.IsCancellationRequested)
            {
                IByteDuplex? duplex = await OpenLineAsync(line.Mode, line.Where, stoppingToken);
                if (duplex == null)
                {
                    break;
                }

                // RunCalledLineAsync disposes the line when it ends.
                await RunCalledLineAsync(duplex, line.Where, 0, machines, stoppingToken, NothingToCount, true);
                if (!stoppingToken.IsCancellationRequested)
                {
                    Telemetry.Log(LogLevel.Warning, $"XMSG node {self}: the HDLC line {line.Where} closed; opening it again.",
                        new KeyValuePair<string, string>("line", line.Where));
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
                    if (_options.HdlcAnnounceRestart)
                    {
                        _hdlcLinesUp.Enqueue((ushort)lapb.PeerNode);
                    }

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
                // On a stop the link is closed in order first: the DISC waits for the peer's
                // acknowledgements, as CosmosLink's does (XmsgNodeShutdown.RunHdlcLineAsync).
                await XmsgNodeShutdown.RunHdlcLineAsync(adapter, lapb, stoppingToken, TimeSpan.FromMilliseconds(TickMs), Log);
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
        /// Waits for HDLC lines on the listener port and runs every caller as a line of its own, until the node stops.
        /// </summary>
        /// <param name="machines">
        /// The node's links to its machines.
        /// </param>
        /// <param name="stoppingToken">
        /// Stops the listener and every line on it.
        /// </param>
        /// <returns>
        /// A task that ends when the listener and all its lines have stopped.
        /// </returns>
        /// <remarks>
        /// <para>
        /// The listener used to take ONE caller and stop listening (<c>TcpBridgeTransport.ListenAsync</c>), so only one
        /// emulator could reach the node over HDLC. Now it keeps accepting, up to
        /// <see cref="XmsgNodeServiceOptions.HdlcMaxLines"/> lines at once (RetroServer plan, Phase 5). A caller over the
        /// limit is closed at once, and the log says so.
        /// </para>
        /// <para>
        /// It listens on <see cref="XmsgNodeServiceOptions.HdlcBindAddress"/>, 127.0.0.1 by default. Another address is
        /// allowed only with TLS and RetroServer's users (checked at start), and then a line from another computer must
        /// log in before its first HDLC byte (<see cref="XmsgHdlcLogin"/>; RunListenerLineAsync).
        /// </para>
        /// </remarks>
        private async Task RunHdlcListenerAsync(PeerLinkTable machines, CancellationToken stoppingToken)
        {
            ushort self = _options.SystemNumber;
            System.Net.Sockets.TcpListener? listener = null;
            bool told = false;
            while (listener == null && !stoppingToken.IsCancellationRequested)
            {
                try
                {
                    // The address was checked at start (CheckSecurity): anything but loopback only with TLS and a login.
                    listener = new System.Net.Sockets.TcpListener(IPAddress.Parse(_options.HdlcBindAddress), _options.HdlcPort);
                    listener.Start();
                    _hdlcListenerPortOpened.TrySetResult(((IPEndPoint)listener.LocalEndpoint).Port);
                }
                catch (System.Net.Sockets.SocketException ex)
                {
                    listener = null;
                    if (!told)
                    {
                        Telemetry.Log(LogLevel.Warning, ex, $"XMSG node {self}: the HDLC listener on port {_options.HdlcPort} could not be opened; trying again every {LineRetry.TotalSeconds:0} s.",
                            new KeyValuePair<string, string>("port", _options.HdlcPort.ToString()));
                        told = true;
                    }

                    try
                    {
                        await Task.Delay(LineRetry, stoppingToken);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                }
            }

            if (listener == null)
            {
                return;
            }

            Log($"XMSG node {self}: waiting for HDLC lines on {DescribeLine(XmsgNodeServiceOptions.HdlcTcpWait)}.");
            List<Task> lines = new List<Task>();
            int open = 0;
            try
            {
                while (!stoppingToken.IsCancellationRequested)
                {
                    System.Net.Sockets.TcpClient client;
                    try
                    {
                        client = await listener.AcceptTcpClientAsync(stoppingToken);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (System.Net.Sockets.SocketException ex)
                    {
                        Telemetry.Log(LogLevel.Warning, ex, $"XMSG node {self}: a call to the HDLC listener failed.");
                        continue;
                    }

                    string where = "tcp from " + (client.Client.RemoteEndPoint?.ToString() ?? "?");
                    if (_firewall != null && client.Client.RemoteEndPoint is IPEndPoint caller)
                    {
                        // The firewall is asked first, as for every other RetroServer listener (TNFS, Econet).
                        RetroIO.Security.Firewall.FirewallDecision decision = _firewall.CheckAccess(caller.Address.ToString());
                        if (!decision.IsAllowed)
                        {
                            Telemetry.Log(LogLevel.Warning, $"XMSG node {self}: HDLC line {where} refused by the firewall: {decision.Reason}",
                                new KeyValuePair<string, string>("line", where));
                            client.Dispose();
                            continue;
                        }
                    }

                    if (Volatile.Read(ref open) >= _options.HdlcMaxLines)
                    {
                        Telemetry.Log(LogLevel.Warning, $"XMSG node {self}: HDLC line {where} refused, {_options.HdlcMaxLines} lines are open already.",
                            new KeyValuePair<string, string>("line", where));
                        client.Dispose();
                        continue;
                    }

                    Interlocked.Increment(ref open);
                    lines.Add(RunListenerLineAsync(client, where, machines, stoppingToken, () => Interlocked.Decrement(ref open)));

                    // Forget the lines that have ended, so the list does not grow for ever.
                    for (int i = lines.Count - 1; i >= 0; i--)
                    {
                        if (lines[i].IsCompleted)
                        {
                            lines.RemoveAt(i);
                        }
                    }
                }
            }
            finally
            {
                listener.Stop();
                await Task.WhenAll(lines);
            }
        }

        /// <summary>
        /// Takes one call to the HDLC listener: brings TLS up when the listener speaks TLS, reads the login before the
        /// first HDLC byte when one is sent or needed, and then runs the line.
        /// </summary>
        /// <param name="client">
        /// The call; disposed when the line ends.
        /// </param>
        /// <param name="where">
        /// The line in words, for the log.
        /// </param>
        /// <param name="machines">
        /// The node's links to its machines.
        /// </param>
        /// <param name="stoppingToken">
        /// Stops the line.
        /// </param>
        /// <param name="ended">
        /// Called once when the line has ended.
        /// </param>
        /// <returns>
        /// A task that ends when the line has ended.
        /// </returns>
        /// <remarks>
        /// <para>
        /// A plain line is run at once, exactly as before TLS existed: the start checks keep a plain listener on
        /// loopback, where no login is needed.
        /// </para>
        /// <para>
        /// On a TLS line the node reads the first byte (<see cref="XmsgHdlcLogin"/> remarks): a login is checked with
        /// RetroServer's users and answered; any other byte is given back as the first HDLC byte, which only a line
        /// from 127.0.0.1 may do. TLS and the login must be done within
        /// <see cref="XmsgNodeServiceOptions.HdlcIdleSeconds"/> seconds.
        /// </para>
        /// </remarks>
        private async Task RunListenerLineAsync(System.Net.Sockets.TcpClient client, string where, PeerLinkTable machines, CancellationToken stoppingToken, Action ended)
        {
            await Task.Yield();
            if (_listenerSecurity == XmsgLinkSecurity.Plain)
            {
                await RunCalledLineAsync(new TcpBridgeTransport(client), where, 0, machines, stoppingToken, ended);
                return;
            }

            ushort self = _options.SystemNumber;
            bool fromOtherComputer = !XmsgTls.IsLoopback((client.Client.RemoteEndPoint as IPEndPoint)?.Address);
            System.Net.Security.SslStream tls = new System.Net.Security.SslStream(client.GetStream(), false);
            XmsgStreamLine line = new XmsgStreamLine(tls, client);
            string? refused = null;
            using (CancellationTokenSource setup = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken))
            {
                setup.CancelAfter(TimeSpan.FromSeconds(_options.HdlcIdleSeconds));
                try
                {
                    await tls.AuthenticateAsServerAsync(
                        new System.Net.Security.SslServerAuthenticationOptions { ServerCertificate = _certificate }, setup.Token);
                    byte[] first = new byte[1];
                    int got = await tls.ReadAsync(first, setup.Token);
                    if (got == 0)
                    {
                        refused = "closed before its first byte";
                    }
                    else if (first[0] == XmsgHdlcLogin.Mark)
                    {
                        Tuple<int, string, string>? login = await XmsgHdlcLogin.ReadLoginAfterMarkAsync(tls, setup.Token);
                        XmsgConsole.LoginCheck? check = _options.ConsoleLogin;

                        // C7 (Ronny, 2026-12-12): the answer says which reason it is. Sent only after the login mark.
                        byte answer;
                        if (login == null)
                        {
                            answer = XmsgHdlcLogin.Refused;
                        }
                        else if (login.Item1 == 0)
                        {
                            answer = XmsgHdlcLogin.VersionNotKnown;
                        }
                        else if (check == null)
                        {
                            answer = XmsgHdlcLogin.NoLoginSetUp;
                        }
                        else
                        {
                            answer = check(login.Item2, login.Item3) ? XmsgHdlcLogin.Accepted : XmsgHdlcLogin.WrongNameOrPassword;
                        }

                        await tls.WriteAsync(XmsgHdlcLogin.EncodeAnswer(answer), setup.Token);
                        await tls.FlushAsync(setup.Token);
                        if (answer == XmsgHdlcLogin.Accepted)
                        {
                            Log($"XMSG node {self}: HDLC line {where} logged in as '{login!.Item2}'.");
                        }
                        else
                        {
                            refused = login == null ? "sent bytes that are not a login"
                                : $"login as '{login.Item2}' refused: {XmsgHdlcLogin.Describe(answer)}";
                        }
                    }
                    else if (fromOtherComputer)
                    {
                        refused = "is from another computer and did not log in before its first HDLC byte";
                    }
                    else
                    {
                        line.KeepByte(first[0]);
                    }
                }
                catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
                {
                    refused = $"did not finish TLS and the login in {_options.HdlcIdleSeconds} s";
                }
                catch (OperationCanceledException)
                {
                    refused = string.Empty;
                }
                catch (Exception ex) when (ex is System.Security.Authentication.AuthenticationException || ex is System.IO.IOException)
                {
                    refused = "failed in TLS or the login: " + ex.Message;
                }
            }

            if (refused != null)
            {
                if (refused.Length > 0)
                {
                    Telemetry.Log(LogLevel.Warning, $"XMSG node {self}: HDLC line {where} {refused}; the line is closed.",
                        new KeyValuePair<string, string>("line", where));
                }

                line.Dispose();
                ended();
                return;
            }

            await RunCalledLineAsync(line, where, 0, machines, stoppingToken, ended);
        }

        /// <summary>
        /// Runs one HDLC line that called the listener: it joins the machine its LAPB names, and ends when it closes, when
        /// the node stops, or when it stays silent too long.
        /// </summary>
        /// <param name="duplex">
        /// The line's byte stream; disposed when the line ends.
        /// </param>
        /// <param name="where">
        /// The line in words, for the log.
        /// </param>
        /// <param name="dialledMachine">
        /// For a line the node dialled from its list, the machine the list names there; a line whose LAPB names
        /// another is closed. 0 for a line that called the listener.
        /// </param>
        /// <param name="machines">
        /// The node's links to its machines.
        /// </param>
        /// <param name="stoppingToken">
        /// Stops the line.
        /// </param>
        /// <param name="ended">
        /// Called once when the line has ended.
        /// </param>
        /// <param name="ownLine">
        /// True for the node's own single line over TCP or on a serial port when no peer number is set
        /// (RunLearnedLineLoopAsync): the node starts LAPB, the list's dial-in rule does not apply, and the XMSG restart
        /// announcement is sent when LAPB comes up if <see cref="XmsgNodeServiceOptions.HdlcAnnounceRestart"/> is on, as
        /// on that line with a peer number (RunLineAsync).
        /// </param>
        /// <returns>
        /// A task that ends when the line has ended.
        /// </returns>
        /// <remarks>
        /// <para><b>A machine is known by what it says, not by its socket</b></para>
        /// <para>
        /// The line belongs to no machine until LAPB is up and has told us the machine's system number
        /// (<c>LapbLayer.PeerNode</c>). Only then is it put on that machine's links, and only then can the node send on
        /// it (RetroServer plan, "A peer is identified by what it says").
        /// </para>
        /// <para><b>Two lines claiming one machine</b></para>
        /// <para>
        /// A second line whose LAPB names a machine that already has a line to the listener up is refused and closed:
        /// two emulators set to the same system number would otherwise share one datagram sequence and break each other.
        /// </para>
        /// <para><b>Silent lines</b></para>
        /// <para>
        /// A line whose LAPB is not up after <see cref="XmsgNodeServiceOptions.HdlcIdleSeconds"/> seconds is closed, so
        /// a caller that never speaks HDLC cannot hold one of the listener's places for ever.
        /// </para>
        /// <para><b>The list of HDLC lines</b></para>
        /// <para>
        /// When <see cref="XmsgNodeServiceOptions.HdlcLinks"/> names dial-in machines, a caller whose LAPB names a
        /// machine not among them is closed. A line the node dialled from the list must name the machine the list
        /// gives for it, or it is closed. The same code runs both kinds, so a dial-out line joins its machine exactly
        /// as a dial-in line does, and a datagram between two of them is passed on by the table (PeerLinkTable).
        /// </para>
        /// <para><b>Who sends the first SABM</b></para>
        /// <para>
        /// On a line the node dialled, the node does, at once. On a line that called the listener, the caller does and
        /// the node answers it. So two of our nodes linked to each other come up: the one that dials starts the link.
        /// </para>
        /// </remarks>
        private async Task RunCalledLineAsync(
            IByteDuplex duplex,
            string where,
            ushort dialledMachine,
            PeerLinkTable machines,
            CancellationToken stoppingToken,
            Action ended,
            bool ownLine = false)
        {
            await Task.Yield();
            ushort self = _options.SystemNumber;
            using CancellationTokenSource lineStop = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            LapbLayer lapb = new LapbLayer(self);
            MultiPathLink? links = null;
            int path = -1;
            ushort machine = 0;
            bool counted = false;
            DateTime giveUpAt = DateTime.UtcNow.AddSeconds(_options.HdlcIdleSeconds);
            try
            {
                using LapbLayerAdapter adapter = new LapbLayerAdapter("hdlc:" + where, duplex, lapb) { Log = Log };
                adapter.StatusChanged += delegate (ILink changed, LinkStatus oldStatus, LinkStatus newStatus, string reason)
                {
                    Log($"[link] {changed.Name}: {oldStatus} -> {newStatus} ({reason})");
                };

                // Frames that arrive before the line is joined to its machine (below) are kept and handed over,
                // in order, when it is. LAPB has already acknowledged them, so the machine never sends them again.
                // Found 2026-12-23 on GitHub Actions: a dialled machine's XMSG restart announcement came in the
                // same read as the link start, was delivered before the join, and was dropped; the machine then
                // waited for the answer for ever. Both events run on the adapter's own loop thread, so no lock.
                List<byte[]> early = new List<byte[]>();
                adapter.PayloadReceived += delegate (ILink from, byte[] payload, int length)
                {
                    if (links == null)
                    {
                        early.Add(new ReadOnlySpan<byte>(payload, 0, length).ToArray());
                    }
                };

                adapter.LoopTick += delegate
                {
                    if (links == null && !lineStop.IsCancellationRequested)
                    {
                        if (lapb.IsUp && lapb.PeerNode > 0)
                        {
                            if (lapb.PeerNode > ushort.MaxValue)
                            {
                                Telemetry.Log(LogLevel.Warning, $"XMSG node {self}: the machine on HDLC line {where} says it is {lapb.PeerNode}, which is no system number; the line is closed.");
                                lineStop.Cancel();
                                return;
                            }

                            ushort named = (ushort)lapb.PeerNode;
                            if (named == self)
                            {
                                Telemetry.Log(LogLevel.Warning, $"XMSG node {self}: the machine on HDLC line {where} says it is {named}, our own number; the line is closed.");
                                lineStop.Cancel();
                                return;
                            }

                            if (dialledMachine != 0 && named != dialledMachine)
                            {
                                Telemetry.Log(LogLevel.Warning, $"XMSG node {self}: the machine on the dialled HDLC line {where} says it is machine {named}, but the list names {dialledMachine}; the line is closed.",
                                    new KeyValuePair<string, string>("peer", named.ToString()));
                                lineStop.Cancel();
                                return;
                            }

                            List<ushort>? dialIn = _dialInMachines;
                            if (dialledMachine == 0 && !ownLine && dialIn != null && !dialIn.Contains(named))
                            {
                                Telemetry.Log(LogLevel.Warning, $"XMSG node {self}: HDLC line {where} says it is machine {named}, which is not a dial-in line in the list; the line is closed.",
                                    new KeyValuePair<string, string>("peer", named.ToString()));
                                lineStop.Cancel();
                                return;
                            }

                            lock (_listenerMachines)
                            {
                                if (!_listenerMachines.Add(named))
                                {
                                    Telemetry.Log(LogLevel.Warning,
                                        $"XMSG node {self}: HDLC line {where} says it is machine {named}, which already has a line here; the second line is refused and closed.",
                                        new KeyValuePair<string, string>("peer", named.ToString()));
                                    lineStop.Cancel();
                                    return;
                                }
                            }

                            machine = named;
                            links = machines.GetOrAddPeer(named, PathsPerMachine);
                            path = links.ClaimPath("HDLC " + where, XmsgLinkKind.HdlcTcp, true);
                            links.Attach(path, adapter);
                            for (int i = 0; i < early.Count; i++)
                            {
                                links.Deliver(adapter, early[i], early[i].Length);
                            }

                            early.Clear();
                            counted = true;
                            Interlocked.Increment(ref _listenerLinesUp);
                            Interlocked.Increment(ref _connectionsOpened);
                            _newMachines.Enqueue(named);
                            Telemetry.Log(LogLevel.Information, $"XMSG node {self}: LAPB is up to {named} on {where}; the line is up.",
                                new KeyValuePair<string, string>("peer", named.ToString()));
                            if (ownLine && _options.HdlcAnnounceRestart)
                            {
                                // Queued for the node's loop, as RunLineAsync does; after _newMachines, so the
                                // machine is on the routes when the announcement is built.
                                _hdlcLinesUp.Enqueue(named);
                            }
                        }
                        else if (DateTime.UtcNow >= giveUpAt)
                        {
                            Telemetry.Log(LogLevel.Warning, $"XMSG node {self}: HDLC line {where} did not bring LAPB up in {_options.HdlcIdleSeconds} s; it is closed.",
                                new KeyValuePair<string, string>("line", where));
                            lineStop.Cancel();
                            return;
                        }
                    }

                    if (links != null)
                    {
                        links.SendQueued(path);
                    }
                };

                adapter.Stopping += delegate
                {
                    if (links != null)
                    {
                        links.SendQueued(path);
                    }

                    XmsgNodeShutdown.DisconnectLapb(lapb, Log);
                };

                // WHO STARTS LAPB. A line the node dialled gets our SABM at once, as the older single line
                // (RunLineAsync) and the COSMOS file source (CosmosLink) have always sent it toward D100. A line that
                // called the listener is left to the caller, who starts it (real SINTRAN sends its own SABM when its
                // line starts). Before 2026-12-09 a dialled line waited too, so two of our nodes linked to each other
                // both waited for ever. A SABM crossing the far end's own is handled by LapbLayer (measured on D100,
                // 2026-11-09). The SABM that kills a SINTRAN machine's XMSG is a different one - bringing a dead link
                // back after N2 - and LapbLayer never sends it.
                if (dialledMachine != 0 || ownLine)
                {
                    adapter.Initiate();
                }

                try
                {
                    // On a stop the link is closed in order first: the DISC waits for the peer's
                    // acknowledgements, as CosmosLink's does (XmsgNodeShutdown.RunHdlcLineAsync).
                    await XmsgNodeShutdown.RunHdlcLineAsync(adapter, lapb, lineStop.Token, TimeSpan.FromMilliseconds(TickMs), Log);
                }
                catch (OperationCanceledException)
                {
                    // The node is stopping, or the line was closed above.
                }
                catch (System.IO.IOException ex)
                {
                    Telemetry.Log(LogLevel.Warning, ex, $"XMSG node {self}: HDLC line {where} failed.");
                }
                finally
                {
                    if (links != null)
                    {
                        links.Detach(path);
                    }
                }
            }
            finally
            {
                if (counted)
                {
                    Interlocked.Decrement(ref _listenerLinesUp);
                    lock (_listenerMachines)
                    {
                        _listenerMachines.Remove(machine);
                    }

                    if (!stoppingToken.IsCancellationRequested)
                    {
                        Telemetry.Log(LogLevel.Warning, $"XMSG node {self}: HDLC line {where} to {machine} closed.",
                            new KeyValuePair<string, string>("peer", machine.ToString()));
                    }
                }

                (duplex as IDisposable)?.Dispose();
                ended();
            }
        }

        /// <summary>
        /// Runs one dial-out line of the list: dials the machine's host and port, runs the line until it closes, and
        /// dials again, until the node stops.
        /// </summary>
        /// <param name="link">
        /// The line from the list.
        /// </param>
        /// <param name="machines">
        /// The node's links to its machines.
        /// </param>
        /// <param name="stoppingToken">
        /// Stops the line.
        /// </param>
        /// <returns>
        /// A task that ends when the node stops.
        /// </returns>
        /// <remarks>
        /// A machine is often started after RetroServer, so a dial that fails is said once and tried again every
        /// few seconds (as <see cref="OpenLineAsync"/> does for the older single line). The line is plain TCP, or TLS
        /// with the far end's certificate checked and, when <see cref="XmsgNodeServiceOptions.HdlcLoginUser"/> is set,
        /// the login sent before the first HDLC byte (<see cref="DialTlsAsync"/>).
        /// </remarks>
        private async Task RunDialOutLineAsync(XmsgHdlcLink link, PeerLinkTable machines, CancellationToken stoppingToken)
        {
            ushort self = _options.SystemNumber;
            string where = "tcp " + link.Host + ":" + link.Port + " (dial out to " + link.Machine + ")";
            string told = string.Empty;
            while (!stoppingToken.IsCancellationRequested)
            {
                IByteDuplex? duplex = null;
                try
                {
                    if (link.Security == XmsgLinkSecurity.Tls)
                    {
                        duplex = await DialTlsAsync(link, where, stoppingToken);
                    }
                    else
                    {
                        duplex = await TcpBridgeTransport.ConnectAsync(link.Host, link.Port, stoppingToken);
                    }
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (System.Security.Authentication.AuthenticationException ex)
                {
                    // Said every time: a refused certificate is a setting to fix, not a machine still starting.
                    Telemetry.Log(LogLevel.Warning, ex, $"XMSG node {self}: the HDLC line {where} was not opened: the far end's certificate is refused"
                        + (link.Pin != null ? " (it is not the pinned one)." : " (not trusted, or not for this host name)."),
                        new KeyValuePair<string, string>("peer", link.Machine.ToString()));
                }
                catch (LoginRefusedException ex)
                {
                    // C7 (Ronny, 2026-12-12): said every time, as a refused certificate is: a refused login is a setting
                    // to fix (the user, the password, or the user's right on the far node), not a machine still starting.
                    Telemetry.Log(LogLevel.Warning, $"XMSG node {self}: {ex.Message} Check HdlcLoginUser and its password, and that the user may use XMSG on the far node; trying again every {LineRetry.TotalSeconds:0} s.",
                        new KeyValuePair<string, string>("peer", link.Machine.ToString()));
                    told = string.Empty;
                }
                catch (Exception ex) when (ex is System.Net.Sockets.SocketException || ex is System.IO.IOException)
                {
                    // Told once per reason, with the reason: a far end that is down is said once, and said again when the
                    // reason changes.
                    if (told != ex.Message)
                    {
                        Telemetry.Log(LogLevel.Warning, ex, $"XMSG node {self}: the HDLC line {where} could not be dialled: {ex.Message} Trying again every {LineRetry.TotalSeconds:0} s.",
                            new KeyValuePair<string, string>("peer", link.Machine.ToString()));
                        told = ex.Message;
                    }
                }

                if (duplex != null)
                {
                    told = string.Empty;
                    await RunCalledLineAsync(duplex, where, link.Machine, machines, stoppingToken, NothingToCount);
                }

                try
                {
                    await Task.Delay(LineRetry, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }

        /// <summary>
        /// The far node answered the dial-out line's login with a refusal.
        /// </summary>
        private sealed class LoginRefusedException : System.IO.IOException
        {
            /// <summary>
            /// Creates the exception.
            /// </summary>
            /// <param name="message">
            /// What was refused, and on which line.
            /// </param>
            public LoginRefusedException(string message)
                : base(message)
            {
            }
        }

        /// <summary>
        /// Dials a TLS dial-out line: TCP, TLS with the far end's certificate checked (or compared with the pin), and the
        /// login when the node has one.
        /// </summary>
        /// <param name="link">
        /// The line from the list.
        /// </param>
        /// <param name="where">
        /// The line in words, for the log.
        /// </param>
        /// <param name="token">
        /// Stops the dial.
        /// </param>
        /// <returns>
        /// The line, ready for its first HDLC byte.
        /// </returns>
        /// <exception cref="System.Security.Authentication.AuthenticationException">
        /// Thrown when the certificate is refused.
        /// </exception>
        /// <exception cref="System.IO.IOException">
        /// Thrown when the far node refuses the login.
        /// </exception>
        private async Task<IByteDuplex> DialTlsAsync(XmsgHdlcLink link, string where, CancellationToken token)
        {
            XmsgStreamLine line = await XmsgTls.DialAsync(link.Host, link.Port, link.Pin, token);
            if (string.IsNullOrEmpty(_options.HdlcLoginUser))
            {
                return line;
            }

            Tuple<byte, string> answer;
            try
            {
                using CancellationTokenSource wait = CancellationTokenSource.CreateLinkedTokenSource(token);
                wait.CancelAfter(TimeSpan.FromSeconds(_options.HdlcIdleSeconds));
                byte[] login = XmsgHdlcLogin.Encode(_options.HdlcLoginUser, _options.HdlcLoginPassword ?? string.Empty);
                await line.Stream.WriteAsync(login, wait.Token);
                await line.Stream.FlushAsync(wait.Token);
                answer = await XmsgHdlcLogin.ReadAnswerAsync(line.Stream, wait.Token);
            }
            catch
            {
                line.Dispose();
                throw;
            }

            if (answer.Item1 != XmsgHdlcLogin.Accepted)
            {
                line.Dispose();
                throw new LoginRefusedException($"the far node refused the login as '{_options.HdlcLoginUser}' on {where}: {answer.Item2}.");
            }

            return line;
        }

        /// <summary>
        /// The end-of-line call for a dial-out line, which holds none of the listener's places.
        /// </summary>
        private static void NothingToCount()
        {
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
        /// Checks the TLS and login settings of the HDLC listener, the dial-out lines and the program port, and loads the
        /// certificate when one is needed.
        /// </summary>
        /// <param name="links">
        /// The list of HDLC lines.
        /// </param>
        /// <param name="dialOut">
        /// The list's dial-out lines.
        /// </param>
        /// <returns>
        /// Null when they are usable, or why not in plain words.
        /// </returns>
        /// <remarks>
        /// The rules (RetroServer PLAN-XMSG-X25.md, Phase F: "no login on 127.0.0.1; TLS and login only for connections
        /// from other machines"): the listener's dial-in lines are all plain or all TLS, because one port speaks one
        /// way; a listener or program port on an address other than loopback needs TLS, a certificate and RetroServer's
        /// users, or another computer could reach it with no password or send one in the clear.
        /// </remarks>
        private string? CheckSecurity(List<XmsgHdlcLink> links, List<XmsgHdlcLink> dialOut)
        {
            _listenerSecurity = XmsgLinkSecurity.Plain;
            bool anyIn = false;
            for (int i = 0; i < links.Count; i++)
            {
                if (links[i].Direction != XmsgHdlcLinkDirection.DialIn)
                {
                    continue;
                }

                if (anyIn && links[i].Security != _listenerSecurity)
                {
                    return "the list of HDLC lines: the dial-in lines must all be 'plain' or all 'tls', because they share one listening port.";
                }

                _listenerSecurity = links[i].Security;
                anyIn = true;
            }

            if (!string.IsNullOrEmpty(_options.HdlcLoginUser)
                && System.Text.Encoding.UTF8.GetByteCount(_options.HdlcLoginUser) > XmsgHdlcLogin.MaxUserBytes)
            {
                return "HdlcLoginUser is longer than " + XmsgHdlcLogin.MaxUserBytes + " bytes.";
            }

            if (System.Text.Encoding.UTF8.GetByteCount(_options.HdlcLoginPassword ?? string.Empty) > XmsgHdlcLogin.MaxPasswordBytes)
            {
                return "HdlcLoginPassword is longer than " + XmsgHdlcLogin.MaxPasswordBytes + " bytes.";
            }

            bool listenerTls = anyIn && _listenerSecurity == XmsgLinkSecurity.Tls;
            bool oldListener = _options.HdlcTcpEnabled
                && string.Equals(_options.HdlcTcpMode, XmsgNodeServiceOptions.HdlcTcpWait, StringComparison.OrdinalIgnoreCase);
            if (anyIn || oldListener)
            {
                if (!IPAddress.TryParse(_options.HdlcBindAddress, out IPAddress? hdlcAddress))
                {
                    return $"HdlcBindAddress '{_options.HdlcBindAddress}' is not an IP address.";
                }

                if (!XmsgTls.IsLoopback(hdlcAddress))
                {
                    if (!listenerTls)
                    {
                        return $"the HDLC listener may listen on {_options.HdlcBindAddress} (reachable from other computers) only with TLS: "
                            + "give every dial-in line 'tls' ('in MACHINE tls'). Plain lines stay on 127.0.0.1.";
                    }

                    if (_options.ConsoleLogin == null)
                    {
                        return $"the HDLC listener on {_options.HdlcBindAddress} needs RetroServer's users to check the login of a line from another computer, and there are none.";
                    }
                }
            }

            if (!IPAddress.TryParse(_options.PluginBindAddress, out IPAddress? pluginAddress))
            {
                return $"PluginBindAddress '{_options.PluginBindAddress}' is not an IP address.";
            }

            if (!XmsgTls.IsLoopback(pluginAddress))
            {
                if (!_options.PluginTlsEnabled)
                {
                    return $"the program port may listen on {_options.PluginBindAddress} (reachable from other computers) only with TLS (PluginTlsEnabled).";
                }

                if (_options.ConsoleLogin == null)
                {
                    return $"the program port on {_options.PluginBindAddress} needs RetroServer's users to check the login of a program on another computer, and there are none.";
                }
            }

            // The certificate of the run before is closed at its stop (StopModuleAsync); this start loads its own.
            _certificate?.Dispose();
            _certificate = null;
            if (listenerTls || _options.PluginTlsEnabled)
            {
                if (string.IsNullOrWhiteSpace(_options.TlsCertificatePath))
                {
                    return "TLS is asked for (" + (listenerTls ? "a dial-in line says 'tls'" : "PluginTlsEnabled") + ") but no certificate is set (TlsCertificatePath).";
                }

                try
                {
                    _certificate = XmsgTls.LoadCertificate(_options.TlsCertificatePath, _options.TlsCertificatePassword);
                }
                catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException || ex is System.IO.IOException || ex is UnauthorizedAccessException)
                {
                    return $"the certificate '{_options.TlsCertificatePath}' could not be opened: {ex.Message}";
                }

                if (!_certificate.HasPrivateKey)
                {
                    _certificate.Dispose();
                    _certificate = null;
                    return $"the certificate '{_options.TlsCertificatePath}' has no private key; a .pfx file with the key is needed.";
                }

                Log($"XMSG node: TLS certificate {_certificate.Subject}, SHA-256 {XmsgTls.Sha256Thumbprint(_certificate)} (the pin for 'tls:PIN').");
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

            if (_dialInMachines != null)
            {
                // The list's dial-in lines use the listener, so its limits are checked as for tcp_server. Port 0 has
                // the system pick a free port (HdlcListenerPortOpened gives it), but only when the older single line
                // does not also use HdlcPort, which is checked below.
                if (_options.HdlcPort < 0 || _options.HdlcPort > 65535)
                {
                    return "the HDLC TCP port must be 0 to 65535 (0: the system picks one).";
                }

                if (_options.HdlcMaxLines < 1 || _options.HdlcMaxLines > 256)
                {
                    return "the number of HDLC lines that may call at once must be 1 to 256.";
                }

                if (_options.HdlcIdleSeconds < 1 || _options.HdlcIdleSeconds > 3600)
                {
                    return "the seconds a calling HDLC line has to bring LAPB up must be 1 to 3600.";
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

            // tcp_client dials HdlcPort, so it must be a real port. tcp_server runs the listener, where 0 has the
            // system pick a free port (HdlcListenerPortOpened gives it).
            int lowestPort = mode == XmsgNodeServiceOptions.HdlcTcpWait ? 0 : 1;
            if (_options.HdlcPort < lowestPort || _options.HdlcPort > 65535)
            {
                return lowestPort == 0
                    ? "the HDLC TCP port must be 0 to 65535 (0: the system picks one)."
                    : "the HDLC TCP port must be 1 to 65535.";
            }

            if (mode == XmsgNodeServiceOptions.HdlcTcpWait && (_options.HdlcMaxLines < 1 || _options.HdlcMaxLines > 256))
            {
                return "the number of HDLC lines that may call at once must be 1 to 256.";
            }

            if (mode == XmsgNodeServiceOptions.HdlcTcpWait && (_options.HdlcIdleSeconds < 1 || _options.HdlcIdleSeconds > 3600))
            {
                return "the seconds a calling HDLC line has to bring LAPB up must be 1 to 3600.";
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

            return "tcp port " + _options.HdlcPort + " on 127.0.0.1 (waiting for up to " + _options.HdlcMaxLines + " machines)";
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
        /// <param name="hdlcListener">
        /// True when the node waits for HDLC lines to call it.
        /// </param>
        /// <param name="dialOut">
        /// The dial-out lines of the list of HDLC lines.
        /// </param>
        /// <returns>
        /// The links in words.
        /// </returns>
        private string DescribeLinks(HdlcLine? tcpLine, HdlcLine? serialLine, bool hdlcListener, List<XmsgHdlcLink> dialOut)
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

            if (hdlcListener)
            {
                text.Append(text.Length > 0 ? " and " : string.Empty).Append("HDLC ").Append(DescribeLine(XmsgNodeServiceOptions.HdlcTcpWait));
                List<ushort>? dialIn = _dialInMachines;
                if (dialIn != null)
                {
                    text.Append(" for machines ").Append(string.Join(", ", dialIn));
                }
            }

            for (int i = 0; i < dialOut.Count; i++)
            {
                text.Append(text.Length > 0 ? " and " : string.Empty).Append("HDLC dial out to ").Append(dialOut[i].Machine)
                    .Append(" at ").Append(dialOut[i].Host).Append(':').Append(dialOut[i].Port);
            }

            return text.ToString();
        }

        /// <summary>
        /// Finds a machine by the name XROUT knows it by, in the node's name table.
        /// </summary>
        /// <param name="table">
        /// The node's name table.
        /// </param>
        /// <param name="systemName">
        /// The machine's name, for example <c>D100</c>.
        /// </param>
        /// <returns>
        /// The machine's system number, or null when no system-name row has that name.
        /// </returns>
        private static ushort? FindSystemByName(HostedNameTable table, string systemName)
        {
            IReadOnlyList<NameTableEntry> rows = table.BuildRows();
            for (int i = 0; i < rows.Count; i++)
            {
                NameTableEntry row = rows[i];
                if (row.IsSystemName && string.Equals(row.Name, systemName, StringComparison.OrdinalIgnoreCase))
                {
                    return row.System;
                }
            }

            return null;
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
                // A program on another computer logs in with RetroServer's users, the same check as the console.
                Login = _options.ConsoleLogin,
                // The programs' log lines go into the same logging as RetroServer's own lines.
                Logs = _loggerFactory,
                LogMinimum = _options.ProgramLogMinimum,
            };
        }

        /// <summary>
        /// Builds the routes: ourselves, and each neighbour on a link of its own.
        /// </summary>
        /// <param name="self">
        /// Our system number.
        /// </param>
        /// <param name="neighbours">
        /// The neighbours' system numbers: the configured peer first, then the machines that came up on HDLC lines.
        /// </param>
        /// <param name="reachedThrough">
        /// The machines reached through a neighbour, machine then neighbour.
        /// </param>
        /// <returns>
        /// The routes.
        /// </returns>
        private static List<RoutingTableEntry> BuildRoutes(ushort self, List<ushort> neighbours, List<KeyValuePair<ushort, ushort>> reachedThrough)
        {
            TopologyConfig topology = new TopologyConfig { Self = self };
            topology.Nodes.Add(new TopologyNode { Id = self, Reach = "local" });
            for (int i = 0; i < neighbours.Count; i++)
            {
                // Each neighbour on its own link number, in the order it came up.
                topology.Nodes.Add(new TopologyNode { Id = neighbours[i], Reach = "neighbour", Link = (ushort)(i + 1) });
            }

            // A machine reached through a neighbour: the route kind "via", next hop the neighbour, 2 hops. A machine
            // that has come up on a link of its own is a neighbour instead, and the direct route wins.
            for (int i = 0; i < reachedThrough.Count; i++)
            {
                if (!neighbours.Contains(reachedThrough[i].Key))
                {
                    topology.Nodes.Add(new TopologyNode { Id = reachedThrough[i].Key, Reach = "via", Via = new int[] { reachedThrough[i].Value } });
                }
            }

            return topology.BuildRoutingEntries(self);
        }

        /// <summary>
        /// Gets the node's routes now: every machine with a link of its own, then every machine reached through a
        /// neighbour, each with whether its way is up.
        /// </summary>
        /// <returns>
        /// The routes; empty when the node is not running.
        /// </returns>
        /// <remarks>
        /// Safe from any thread: the links answer under their own locks, and the reached-through list is not changed
        /// after start.
        /// </remarks>
        public XmsgNodeRoute[] Routes()
        {
            PeerLinkTable? machines = _machines;
            if (machines == null)
            {
                return Array.Empty<XmsgNodeRoute>();
            }

            ushort[] direct = machines.Peers();
            Array.Sort(direct);
            List<KeyValuePair<ushort, ushort>> through = _reachedThrough;
            List<XmsgNodeRoute> routes = new List<XmsgNodeRoute>(direct.Length + through.Count);
            for (int i = 0; i < direct.Length; i++)
            {
                machines.TryGetPeer(direct[i], out MultiPathLink? links);
                bool up = links != null && links.Status == LinkStatus.Active;
                routes.Add(new XmsgNodeRoute(direct[i], 0, up, up ? links!.NextPathName ?? string.Empty : string.Empty));
            }

            for (int i = 0; i < through.Count; i++)
            {
                if (Array.IndexOf(direct, through[i].Key) >= 0)
                {
                    // It has a link of its own; the direct route is the one used (PeerLinkTable.SendData).
                    continue;
                }

                bool up = machines.TryGetPeer(through[i].Value, out MultiPathLink? links) && links != null && links.Status == LinkStatus.Active;
                routes.Add(new XmsgNodeRoute(through[i].Key, through[i].Value, up, up ? links!.NextPathName ?? string.Empty : string.Empty));
            }

            return routes.ToArray();
        }

        /// <summary>
        /// Adds the machines that came up on HDLC lines since the last turn to the routes, on the node's own loop.
        /// </summary>
        /// <param name="node">
        /// The node.
        /// </param>
        /// <param name="self">
        /// Our system number.
        /// </param>
        /// <param name="neighbours">
        /// The neighbours in the routes so far.
        /// </param>
        /// <param name="routes">
        /// The routes list the node reads; refilled in place.
        /// </param>
        /// <remarks>
        /// The lines learn their machine on their own threads and only queue the number; the routes and the routing
        /// table are changed here, on the one thread that touches the node.
        /// </remarks>
        private void AddNeighbours(XmsgHostedNode node, ushort self, List<ushort> neighbours, List<RoutingTableEntry> routes)
        {
            bool changed = false;
            while (_newMachines.TryDequeue(out ushort machine))
            {
                if (!neighbours.Contains(machine))
                {
                    neighbours.Add(machine);
                    changed = true;
                }
            }

            if (!changed)
            {
                return;
            }

            List<RoutingTableEntry> fresh = BuildRoutes(self, neighbours, _reachedThrough);
            routes.Clear();
            routes.AddRange(fresh);
            node.Host.Layer.RoutingTable = new InMemoryRoutingTable(routes);
        }

        /// <summary>
        /// Follows the COSMOS file server's switch while the node runs: puts the file server on the node when
        /// <see cref="XmsgNodeServiceOptions.FilePacksSource"/> starts giving packs, and takes it off when it gives none.
        /// </summary>
        /// <param name="node">
        /// The running node.
        /// </param>
        /// <param name="servedPacks">
        /// The packs the node's file server serves now, or null for none; updated.
        /// </param>
        /// <param name="nextCheck">
        /// When to ask next; updated.
        /// </param>
        /// <remarks>
        /// <para>
        /// Found 2026-12-25 (RetroIO BUGS): the node asked for its packs only when it started, so a file server switched
        /// on in RetroAdmin while the node ran was not answered until the node was switched off and on again, and one
        /// switched off kept serving. Asked once a second, on the node's own loop, the one thread that touches the node.
        /// </para>
        /// <para>
        /// Only a source that is asked each time can change; packs or a store given once (FilePacks, FileStore) are
        /// kept as they are. Packs that are a different set from the ones served (the same object again means nothing
        /// changed) get a new file server.
        /// </para>
        /// </remarks>
        private void FollowFileServerSwitch(XmsgHostedNode node, ref RetroIO.Protocols.Xmsg.Ndfs.FaPackSet? servedPacks, ref DateTime nextCheck)
        {
            Func<RetroIO.Protocols.Xmsg.Ndfs.FaPackSet?>? source = _options.FilePacksSource;
            if (source == null)
            {
                return;
            }

            DateTime now = DateTime.UtcNow;
            if (now < nextCheck)
            {
                return;
            }

            nextCheck = now + FileServerCheckEvery;
            RetroIO.Protocols.Xmsg.Ndfs.FaPackSet? packs = source();
            if (packs == null)
            {
                // Still none, or none any more: a reason that is new (a make that failed after the file server was
                // switched on during the run) is logged once.
                ReportPacksProblem();
            }

            if (ReferenceEquals(packs, servedPacks))
            {
                return;
            }

            ushort self = _options.SystemNumber;
            if (node.FileServer != null)
            {
                node.SetFileServer(null);
                Telemetry.Log(LogLevel.Information, $"XMSG node {self}: the COSMOS file server is switched off; *FA-SERVER is no longer served.");
            }

            servedPacks = null;
            if (packs == null)
            {
                return;
            }

            RetroIO.Protocols.Xmsg.Servers.Fa.FaServer server;
            try
            {
                server = XmsgNodeBuilder.CreateFileServer(packs, 0, _options.StateDirectory!, Log);
            }
            catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException)
            {
                // servedPacks stays null, so the next ask (a second later) tries again and says so again.
                Telemetry.Log(LogLevel.Error, ex, "XMSG node: the file server's files could not be read; the file server is OFF.");
                return;
            }

            node.SetFileServer(server);
            servedPacks = packs;
            Telemetry.Log(LogLevel.Information, $"XMSG node {self}: the COSMOS file server is switched on; *FA-SERVER is served.");
        }

        /// <summary>
        /// Makes the file server, when the host built a store for it.
        /// </summary>
        /// <param name="packs">
        /// The packs the server serves, or null when there is no file server.
        /// </param>
        /// <returns>
        /// The file server, or null for none.
        /// </returns>
        /// <remarks>
        /// A store that cannot be read is reported and the node runs without the file server rather
        /// than not at all.
        /// </remarks>
        private RetroIO.Protocols.Xmsg.Servers.Fa.FaServer? CreateFileServer(out RetroIO.Protocols.Xmsg.Ndfs.FaPackSet? packs)
        {
            packs = null;

            // Asked at start, and again while the node runs (FollowFileServerSwitch).
            RetroIO.Protocols.Xmsg.Ndfs.FaPackSet? fromSource = null;
            if (_options.FilePacksSource != null)
            {
                fromSource = _options.FilePacksSource();
                if (fromSource == null)
                {
                    ReportPacksProblem();
                    return null;
                }
            }

            if (fromSource == null && _options.FilePacks == null && _options.FileStore == null)
            {
                return null;
            }

            try
            {
                RetroIO.Protocols.Xmsg.Ndfs.FaPackSet served = fromSource ?? _options.FilePacks
                    ?? RetroIO.Protocols.Xmsg.Ndfs.FaPackSet.Single(_options.FileStore!);
                RetroIO.Protocols.Xmsg.Servers.Fa.FaServer server = XmsgNodeBuilder.CreateFileServer(served, 0, _options.StateDirectory!, Log);
                packs = served;
                return server;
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
        /// Its own small web host, HTTP/2 only: gRPC needs HTTP/2, and an endpoint that also offers
        /// HTTP/1 without TLS can only ever give HTTP/1. TLS when <see cref="XmsgNodeServiceOptions.PluginTlsEnabled"/>
        /// is on. Kept apart from the management API so neither one's address settings change the other.
        /// </remarks>
        private async Task<WebApplication> StartProgramPortAsync(PluginServerHost programs, CancellationToken token)
        {
            WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(kestrel =>
                kestrel.Listen(IPAddress.Parse(_options.PluginBindAddress), _options.PluginPort, ConfigureProgramEndpoint));
            builder.Services.AddGrpc();
            builder.Services.AddSingleton(programs);

            WebApplication web = builder.Build();
            web.MapGrpcService<PluginConnectionService>();
            try
            {
                await web.StartAsync(token);
            }
            catch
            {
                // A host that could not start is still a host: close it, or its server and its services stay.
                await web.DisposeAsync();
                throw;
            }

            // Kestrel puts the bound address back into the endpoint's settings, so with port 0 this is the port the
            // system picked.
            _programPortOpened.TrySetResult(_programEndpoint!.IPEndPoint!.Port);
            return web;
        }

        /// <summary>
        /// Sets up the program port's one endpoint: HTTP/2, inside TLS with the node's certificate when
        /// <see cref="XmsgNodeServiceOptions.PluginTlsEnabled"/> is on.
        /// </summary>
        /// <param name="listen">
        /// The endpoint.
        /// </param>
        private void ConfigureProgramEndpoint(ListenOptions listen)
        {
            _programEndpoint = listen;
            listen.Protocols = HttpProtocols.Http2;
            if (_options.PluginTlsEnabled)
            {
                // Loaded and checked at start (CheckSecurity).
                listen.UseHttps(_certificate!);
            }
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

        /// <summary>
        /// Starts the node: resets what one run holds, reads the settings now and runs the node until it is up. Throws
        /// when it cannot start, with the reason the node logged; the run has then closed what it opened.
        /// </summary>
        /// <param name="cancellationToken">
        /// Cancels the wait for the node to come up.
        /// </param>
        /// <returns>
        /// A task that completes when the node is up.
        /// </returns>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the node cannot start (a setting it cannot use, a port it cannot open).
        /// </exception>
        protected override async Task StartModuleAsync(CancellationToken cancellationToken)
        {
            // What one run holds starts empty: a restart must not see the machines, lines or ports of the run before.
            // The counters of the telemetry are kept: they count since RetroServer started.
            while (_newMachines.TryDequeue(out _))
            {
            }

            while (_hubConnectionsOpened.TryDequeue(out _))
            {
            }

            while (_hdlcLinesUp.TryDequeue(out _))
            {
            }

            lock (_listenerMachines)
            {
                _listenerMachines.Clear();
            }

            Volatile.Write(ref _listenerLinesUp, 0);
            Volatile.Write(ref _hubMachines, 0);
            _dialInMachines = null;
            _machines = null;
            _programEndpoint = null;
            _remoteNames = XmsgRemoteNames.Empty;
            _reachedThrough = new List<KeyValuePair<ushort, ushort>>();
            _lastPacksProblem = string.Empty;
            PeerHeard = false;
            ConnectedPrograms = 0;

            // Each start gives the ports it opens; a signal the run before already gave is made anew.
            if (_programPortOpened.Task.IsCompleted)
            {
                _programPortOpened = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            }

            if (_hdlcListenerPortOpened.Task.IsCompleted)
            {
                _hdlcListenerPortOpened = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            }

            if (_consolePortOpened.Task.IsCompleted)
            {
                _consolePortOpened = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            }

            TaskCompletionSource started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            CancellationTokenSource runStop = new CancellationTokenSource();
            long logMark = Telemetry.LastLogSequence;
            _runStop = runStop;
            _runTask = Task.Run(() => RunGuardedAsync(runStop.Token, started, logMark), CancellationToken.None);
            await started.Task.WaitAsync(cancellationToken).ConfigureAwait(false);

            // A run that ends with an error after it was up moves the node to Failed.
            _ = _runTask.ContinueWith(
                (Task ended) =>
                {
                    if (ended.IsFaulted && ended.Exception != null)
                    {
                        ReportRunFailed(ended.Exception);
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        /// <summary>
        /// Stops the node: the run logs the TAD users out first, while the lines can still send, then stops the
        /// console, the lines, the hub connection and the program port. Also runs after a failed start.
        /// </summary>
        /// <param name="cancellationToken">
        /// Not used: the run's own teardown decides how long the goodbyes may take.
        /// </param>
        /// <returns>
        /// A task that completes when the run has ended.
        /// </returns>
        protected override async Task StopModuleAsync(CancellationToken cancellationToken)
        {
            CancellationTokenSource? runStop = _runStop;
            _runStop = null;
            Task run = _runTask;
            _runTask = Task.CompletedTask;
            if (runStop != null)
            {
                runStop.Cancel();
                try
                {
                    await run.ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    // Already reported by the run's continuation; the stop still finishes.
                    Telemetry.Log(LogLevel.Warning, ex, "XMSG node: the run ended with an error while stopping.");
                }

                runStop.Dispose();
            }
        }

        /// <summary>
        /// Runs <see cref="RunAsync"/> and makes sure the start hears how it went: a run that ends before the node is up
        /// fails the start with the last error it logged, and the run's certificate is closed when it ends.
        /// </summary>
        private async Task RunGuardedAsync(CancellationToken stoppingToken, TaskCompletionSource started, long logMark)
        {
            try
            {
                await RunAsync(stoppingToken, started).ConfigureAwait(false);
            }
            catch (Exception ex) when (!started.Task.IsCompleted)
            {
                started.TrySetException(ex);
                return;
            }
            finally
            {
                // On Windows a certificate loaded from a .pfx keeps its key in the user's key store until it is closed.
                _certificate?.Dispose();
                _certificate = null;
                _machines = null;
            }

            if (!started.Task.IsCompleted)
            {
                if (stoppingToken.IsCancellationRequested)
                {
                    started.TrySetCanceled(stoppingToken);
                }
                else
                {
                    started.TrySetException(new InvalidOperationException(LastErrorSince(logMark)));
                }
            }
        }

        /// <summary>
        /// Gives the last error the node logged after a point, without the "XMSG node: " in front: the reason a start
        /// that ended early is shown with.
        /// </summary>
        private string LastErrorSince(long logMark)
        {
            List<TelemetryLogRecord> said = new List<TelemetryLogRecord>();
            Telemetry.CollectLog(logMark, said);
            for (int i = said.Count - 1; i >= 0; i--)
            {
                if (said[i].Level >= LogLevel.Error)
                {
                    string message = said[i].Message;
                    return message.StartsWith("XMSG node: ", StringComparison.Ordinal) ? message.Substring(11) : message;
                }
            }

            return "the node ended before it was up, and logged no reason.";
        }

        private static RetroTelemetry MakeTelemetry(ILoggerFactory? loggerFactory)
        {
            return new RetroTelemetry(TelemetryName, (loggerFactory ?? NullLoggerFactory.Instance).CreateLogger<XmsgNodeService>());
        }

        /// <inheritdoc/>
        protected override void Dispose(bool disposing)
        {
            // The base stops a running node first and closes the meter, so a stopped node leaves no instruments behind.
            base.Dispose(disposing);
            if (disposing)
            {
                _certificate?.Dispose();
                _certificate = null;
            }
        }
        /// <summary>
        /// Logs why the file server's packs could not be made, once for each new reason.
        /// </summary>
        private void ReportPacksProblem()
        {
            string problem = _options.FilePacksProblem?.Invoke() ?? string.Empty;
            if (problem.Length != 0 && !string.Equals(problem, _lastPacksProblem, StringComparison.Ordinal))
            {
                Telemetry.Log(LogLevel.Error, "XMSG node: the file server is OFF - " + problem);
            }

            _lastPacksProblem = problem;
        }

        private void Log(string message)
        {
            Telemetry.Log(LogLevel.Information, message);
        }

        /// <summary>
        /// Checks a TAD terminal login (a SINTRAN user's CONNECT-TO) with the console's check.
        /// </summary>
        /// <param name="username">
        /// The name typed.
        /// </param>
        /// <param name="password">
        /// The password typed.
        /// </param>
        /// <returns>
        /// True when accepted; always false when RetroServer has no user store.
        /// </returns>
        private bool TadLoginCheck(string username, string password)
        {
            XmsgConsole.LoginCheck? check = _options.ConsoleLogin;
            bool accepted = check != null && check(username, password);
            Log($"TAD login '{username}': {(accepted ? "accepted" : check == null ? "refused, no user store" : "refused")}");
            return accepted;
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
