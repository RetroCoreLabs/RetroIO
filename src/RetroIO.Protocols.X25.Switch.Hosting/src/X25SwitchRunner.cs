//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using Microsoft.Extensions.Logging;
using RetroIO.Protocols.X25.Monitor;
using RetroIO.Protocols.X25.Routing;
using RetroIO.Protocols.X25.Switch.Management;
using RetroIO.Protocols.X25.Switch.Management.Telnet;
using RetroIO.Protocols.X25.Switch.Model;
using RetroIO.Protocols.X25.Switch.Ports;

namespace RetroIO.Protocols.X25.Switch.Hosting
{
    /// <summary>
    /// One running X.25 switch, built from its configuration: the ports, the call routing, the call record
    /// file, the management calls over X.25, the telnet management console and the monitoring stream.
    /// </summary>
    /// <remarks>
    /// RetroServer runs its switch through this class. It is a copy of the start-up body of the x25switch
    /// program (RetroX25), made so RetroServer can run the same switch (Ronny, 2026-12-20). x25switch keeps
    /// its own copy unchanged (Ronny, 2026-12-21), so a fix in one copy must be checked against the other.
    /// <para>
    /// A runner starts once and stops once. To run the switch again (RetroServer's on/off switch), make a new
    /// runner: every port is made new from the configuration, so nothing from the last run is left behind.
    /// </para>
    /// </remarks>
    public sealed class X25SwitchRunner : IDisposable
    {
        private readonly SwitchConfig _config;
        private readonly SwitchNode _node;
        private readonly CdrFileWriter? _cdrWriter;
        private readonly MonitorServer? _monitor;
        private readonly MonitorHost? _monitorHost;
        private readonly TelnetCliServer? _telnet;
        private bool _stopped;

        /// <summary>
        /// Initialises a runner from a switch whose ports are already made and started.
        /// </summary>
        /// <param name="config">
        /// The switch configuration.
        /// </param>
        /// <param name="node">
        /// The switch with its ports.
        /// </param>
        /// <param name="cdrWriter">
        /// The call record file, or null when none is set.
        /// </param>
        /// <param name="monitor">
        /// The monitoring stream, or null when it is off.
        /// </param>
        /// <param name="monitorHost">
        /// What feeds the monitoring stream, or null when it is off.
        /// </param>
        /// <param name="telnet">
        /// The telnet management console, or null when it is off.
        /// </param>
        private X25SwitchRunner(SwitchConfig config, SwitchNode node, CdrFileWriter? cdrWriter, MonitorServer? monitor,
            MonitorHost? monitorHost, TelnetCliServer? telnet)
        {
            _config = config;
            _node = node;
            _cdrWriter = cdrWriter;
            _monitor = monitor;
            _monitorHost = monitorHost;
            _telnet = telnet;
        }

        /// <summary>
        /// Gets the switch, with its ports and calls.
        /// </summary>
        public SwitchNode Node => _node;

        /// <summary>
        /// Gets the switch's name from its configuration, or <c>Switch</c> when it has none.
        /// </summary>
        public string Name => string.IsNullOrEmpty(_config.Name) ? "Switch" : _config.Name;

        /// <summary>
        /// Gets the TCP port the telnet management console listens on, or 0 when it is not running.
        /// </summary>
        public int ManagementConsolePort => _telnet == null ? 0 : _telnet.Port;

        /// <summary>
        /// Gets the TCP port the monitoring stream listens on, or 0 when it is not running.
        /// </summary>
        public int MonitorPort => _monitor == null ? 0 : _monitor.ListenPort;

        /// <summary>
        /// Builds the switch from its configuration and starts it.
        /// </summary>
        /// <param name="config">
        /// The switch configuration, as <see cref="SwitchConfigLoader"/> reads it.
        /// </param>
        /// <param name="logger">
        /// Receives the switch's log lines. At trace level every packet each port receives or writes is logged
        /// in hex as well.
        /// </param>
        /// <param name="logForwarder">
        /// When given, it is pointed at the monitoring stream so the log lines reach the viewers too; null when
        /// the caller does not forward its log.
        /// </param>
        /// <param name="listenAddress">
        /// The address the telnet management console and the monitoring stream listen on. x25switch's own
        /// copy listens on <c>0.0.0.0</c> (every address); RetroServer passes its BindAddress setting. The ports in the configuration
        /// listen where the configuration says.
        /// </param>
        /// <returns>
        /// The running switch.
        /// </returns>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="config"/>, <paramref name="logger"/> or <paramref name="listenAddress"/> is null.
        /// </exception>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the switch cannot run: a port whose transport this build cannot run, a port that does not
        /// start, or a call record file that cannot be opened. The message names the port or file and the reason.
        /// Everything already started is stopped first.
        /// </exception>
        public static X25SwitchRunner Start(SwitchConfig config, ILogger logger, MonitorLoggerProvider? logForwarder, string listenAddress)
        {
            ArgumentNullException.ThrowIfNull(config);
            ArgumentNullException.ThrowIfNull(logger);
            ArgumentNullException.ThrowIfNull(listenAddress);

            SwitchNode node = new SwitchNode(config) { UptimeStartMs = Environment.TickCount64 };
            for (int i = 0; i < config.Ports.Count; i++)
            {
                // One factory makes every port, from its configured transport. A port whose transport this
                // build cannot run stops the switch here, naming the port and the transport; it is never
                // run as some other kind of port.
                ISwitchPort port;
                try
                {
                    port = SwitchPortFactory.Create(config.Ports[i], logger);
                }
                catch (Exception ex)
                {
                    // The ports made before this one are let go too, so a failed start leaves nothing behind.
                    for (int k = 0; k < node.Ports.Count; k++)
                    {
                        node.Ports[k].Stop();
                    }

                    throw new InvalidOperationException(
                        $"cannot run port {config.Ports[i].Id} (transport {SwitchPortFactory.Describe(config.Ports[i].Transport)}): {ex.Message}", ex);
                }

                node.AddPort(port);

                // At trace level every packet each port receives or writes is logged in hex, with its
                // direction. Working out why two X.25 implementations will not talk to each other comes
                // down to reading the packets they actually exchanged; this is where they are.
                if (logger.IsEnabled(LogLevel.Trace) && port is IMonitoredSwitchPort tapped)
                {
                    tapped.PacketCaptured += (portId, inbound, packet) =>
                        logger.LogTrace("Port {Port} {Direction} {Packet}", portId, inbound ? "RX" : "TX", BitConverter.ToString(packet).Replace('-', ' '));
                }
            }

            SwitchCore core = new SwitchCore(node);
            SwitchCli cli = new SwitchCli(node);
            SwitchApiProcessor api = new SwitchApiProcessor(node);
            ManagementHost mgmt = new ManagementHost(node, cli, api);

            if (!string.IsNullOrEmpty(config.MgmtAddr))
            {
                core.ManagementAddress = config.MgmtAddr;
                core.ManagementCall += mgmt.OnManagementCall;
            }

            core.CallSetup += mgmt.OnCallSetup;
            core.CallClear += mgmt.OnCallClear;

            // The call record file named by cdr_file, one line per call (same columns as the C emulator's x25switch).
            CdrFileWriter? cdrWriter = null;
            if (!string.IsNullOrEmpty(config.CdrFile))
            {
                try
                {
                    cdrWriter = new CdrFileWriter(config.CdrFile);
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException($"cannot open the call record file {config.CdrFile}: {ex.Message}", ex);
                }

                core.CdrRecorded += cdrWriter.Write;
            }

            // The management host also sees circuit data (to serve management sessions); the engine ignores
            // data on circuits it has no stitch for.
            for (int i = 0; i < node.Ports.Count; i++)
            {
                ISwitchPort p = node.Ports[i];
                p.DataReceived += (port, lci, data, length, q, m, d) => mgmt.OnPortData(port, lci, data, length, q, m, d);
                // A cleared call ends its management session; without this a later call on the same channel was
                // answered by the old console (see ManagementHost.OnPortCallCleared).
                p.CallCleared += mgmt.OnPortCallCleared;
            }

            cli.ClearVcHandler = (portId, lci) => ClearVc(node, portId, lci);

            // Optional monitoring stream: capture every port's traffic and publish to remote viewers.
            // Attached before the ports start so no early frames are missed.
            MonitorServer? monitor = null;
            MonitorHost? monitorHost = null;
            if (config.MonitorPort != 0)
            {
                monitor = new MonitorServer(listenAddress, config.MonitorPort);
                if (logForwarder != null)
                {
                    logForwarder.Server = monitor;
                }

                monitorHost = new MonitorHost(monitor);
                for (int i = 0; i < node.Ports.Count; i++)
                {
                    if (node.Ports[i] is IMonitoredSwitchPort monitoredPort)
                    {
                        monitorHost.Attach(monitoredPort);
                    }
                }

                // Summarize which routes send traffic out each port, for the link-status view.
                for (int i = 0; i < config.Routing.Routes.Count; i++)
                {
                    X121Route route = config.Routing.Routes[i];
                    string desc = DescribeRoute(route);
                    if (desc.Length == 0)
                    {
                        continue;
                    }

                    if (monitorHost.PortRoutes.TryGetValue(route.DestPort, out string? existing) && existing.Length > 0)
                    {
                        monitorHost.PortRoutes[route.DestPort] = existing + ", " + desc;
                    }
                    else
                    {
                        monitorHost.PortRoutes[route.DestPort] = desc;
                    }
                }

                // Build the node's topology from its config-declared neighbours (management/monitor plane
                // only — the X.25 protocol is untouched). Viewers discover the network by walking these.
                TopologySnapshot topology = new TopologySnapshot
                {
                    NodeId = string.IsNullOrEmpty(config.Dnic) ? config.Name : config.Dnic,
                    Name = config.Name,
                    Dnic = config.Dnic,
                    MonitorPort = config.MonitorPort,
                    MgmtPort = config.MgmtPort
                };
                for (int i = 0; i < config.Ports.Count; i++)
                {
                    PortConfig pc = config.Ports[i];
                    if (pc.PeerName.Length == 0)
                    {
                        continue;
                    }

                    topology.Neighbours.Add(new NeighbourInfo
                    {
                        Name = pc.PeerName,
                        MonitorHost = pc.PeerMonitorHost,
                        MonitorPort = pc.PeerMonitorPort,
                        ViaPortId = pc.Id,
                        Up = false
                    });
                }

                monitorHost.SetTopology(topology, node.UptimeStartMs);
            }

            // A port that does not start is a startup error, not something to run on without. A switch
            // with a dead listener still answers its management console and looks alive, while every
            // call routed to that port goes nowhere. (A dialling trunk that has not linked yet still
            // counts as started: it keeps retrying in the background.)
            int failedPorts = 0;
            for (int i = 0; i < node.Ports.Count; i++)
            {
                if (!node.Ports[i].Start())
                {
                    failedPorts++;
                }
            }

            if (failedPorts > 0)
            {
                monitorHost?.Dispose();
                for (int i = 0; i < node.Ports.Count; i++)
                {
                    node.Ports[i].Stop();
                }

                cdrWriter?.Dispose();
                if (logForwarder != null)
                {
                    logForwarder.Server = null;
                }

                throw new InvalidOperationException(
                    $"{failedPorts} of {node.Ports.Count} ports did not start - see the errors above (each names its port and transport)");
            }

            if (monitor != null)
            {
                if (monitor.Start())
                {
                    logger.LogInformation("Monitoring stream listening on port {Port}", monitor.ListenPort);
                    // Publish a link/port status snapshot every two seconds for the link-status view.
                    monitorHost?.StartStatusTimer(2000, () => node.ActiveStitchCount);
                }
                else
                {
                    logger.LogWarning("Monitoring stream failed to bind port {Port}", config.MonitorPort);
                }
            }

            TelnetCliServer? telnet = null;
            if (config.MgmtPort != 0)
            {
                telnet = new TelnetCliServer(cli, listenAddress, config.MgmtPort, config.Users, config.MgmtOpen);
                if (telnet.Start())
                {
                    logger.LogInformation("Management console listening on port {Port}", telnet.Port);
                }
                else
                {
                    logger.LogWarning("Management console failed to bind port {Port}", config.MgmtPort);
                    telnet = null;
                }
            }

            X25SwitchRunner runner = new X25SwitchRunner(config, node, cdrWriter, monitor, monitorHost, telnet);
            logger.LogInformation("x25switch '{Name}' (DNIC {Dnic}) started with {Ports} ports", runner.Name, config.Dnic, node.Ports.Count);
            return runner;
        }

        /// <summary>
        /// Stops the switch: the management console, the monitoring stream, then the ports, then the call record file.
        /// </summary>
        /// <remarks>
        /// The call record file is closed after the ports: stopping them clears the calls left, and those
        /// records are written too. A second call does nothing.
        /// </remarks>
        public void Stop()
        {
            if (_stopped)
            {
                return;
            }

            _stopped = true;
            _telnet?.Stop();
            _monitorHost?.Dispose();
            _monitor?.Stop();
            for (int i = 0; i < _node.Ports.Count; i++)
            {
                _node.Ports[i].Stop();
            }

            _cdrWriter?.Dispose();
        }

        /// <summary>
        /// Stops the switch (see <see cref="Stop"/>).
        /// </summary>
        public void Dispose()
        {
            Stop();
        }

        /// <summary>
        /// Formats a route as a short human-readable descriptor for the link-status view.
        /// </summary>
        /// <param name="route">
        /// The route to describe.
        /// </param>
        /// <returns>
        /// A short descriptor such as <c>prefix 2352</c> or <c>default</c>, or empty for unshown types.
        /// </returns>
        private static string DescribeRoute(X121Route route)
        {
            switch (route.Type)
            {
                case X121RouteType.Prefix: return "prefix " + route.Address;
                case X121RouteType.Exact: return "exact " + route.Address;
                case X121RouteType.Dnic: return "dnic " + route.Dnic;
                case X121RouteType.Dcc: return "dcc " + route.Dcc;
                case X121RouteType.Regex: return "regex " + route.Pattern;
                case X121RouteType.Hunt: return "hunt " + route.HuntGroupId;
                case X121RouteType.Default: return "default";
                default: return string.Empty;
            }
        }

        /// <summary>
        /// Clears one call from the management console: both of its legs, then the link between them.
        /// </summary>
        /// <param name="node">
        /// The switch.
        /// </param>
        /// <param name="portId">
        /// The port the call is on.
        /// </param>
        /// <param name="lci">
        /// The call's channel number on that port.
        /// </param>
        /// <returns>
        /// True when the call was found and cleared; false when there is no such port or call.
        /// </returns>
        private static bool ClearVc(SwitchNode node, int portId, ushort lci)
        {
            ISwitchPort? port = node.GetPort(portId);
            if (port == null)
            {
                return false;
            }

            VcStitch? stitch = node.FindIngress(port, lci);
            if (stitch == null)
            {
                stitch = node.FindEgress(port, lci);
            }

            if (stitch == null)
            {
                return false;
            }

            stitch.InPort.ClearCall(stitch.InLci, SwitchCore.CauseDteOriginated, 0);
            stitch.OutPort.ClearCall(stitch.OutLci, SwitchCore.CauseDteOriginated, 0);
            node.DestroyStitch(stitch);
            return true;
        }
    }
}
