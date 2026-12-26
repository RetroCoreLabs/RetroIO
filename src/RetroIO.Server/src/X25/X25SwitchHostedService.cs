//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RetroIO.Management.Api.Services;
using RetroIO.Management.Contracts;
using RetroIO.Protocols.X25.Switch;
using RetroIO.Protocols.X25.Switch.Model;
using RetroIO.Protocols.X25.Switch.Ports;
using RetroIO.Protocols.X25.Switch.Hosting;
using RetroIO.Server.Hosting.Configuration;
using RetroIO.Telemetry;

namespace RetroIO.Server.X25;

/// <summary>
/// Runs the X.25 switch, with its telnet management console and monitoring stream, for as long as RetroServer runs.
/// </summary>
/// <remarks>
/// The switch is started through <see cref="X25SwitchRunner"/>, a copy of the start-up of the x25switch
/// program in RetroX25, and reads the same configuration file format. The settings and the configuration file are read again on every
/// start, so a changed file, file name or listen address is used the next time the switch is switched on.
/// </remarks>
public sealed class X25SwitchHostedService : RetroModule, IX25SwitchControl
{
    /// <summary>
    /// The name the switch reports its metrics and log under (api/v1/telemetry, and RetroAdmin's overview card).
    /// </summary>
    public new const string TelemetryName = "RetroIO.X25Switch";

    private readonly SettingsLoader _loadSettings;
    private readonly string _retroFsPath;
    private readonly ILogger<X25SwitchHostedService> _logger;
    private readonly object _lock = new object();
    private X25SwitchRunner? _runner;
    private X25SwitchServerConfiguration? _runningSettings;
    private DateTime? _runningFileWriteTimeUtc;

    // The log forwarder of the run going on now; made by each start, let go by the stop or a failed start.
    private MonitorLoggerProvider? _forwarder;

    /// <summary>
    /// Reads the switch settings (x25switch-config.json with this run's command-line overrides).
    /// </summary>
    /// <returns>
    /// The settings to start the switch with.
    /// </returns>
    public delegate X25SwitchServerConfiguration SettingsLoader();

    /// <summary>
    /// Initialises the service.
    /// </summary>
    /// <param name="config">
    /// The switch settings: on or off, which configuration file, where the consoles listen.
    /// </param>
    /// <param name="retroFsPath">
    /// The RetroFS data folder; a relative configuration file path is taken from it.
    /// </param>
    /// <param name="logger">
    /// Receives the switch's log lines.
    /// </param>
    public X25SwitchHostedService(X25SwitchServerConfiguration config, string retroFsPath, ILogger<X25SwitchHostedService> logger)
        : this(FixedSettings(config), retroFsPath, logger)
    {
    }

    /// <summary>
    /// Initialises the service with settings that are read again on every start.
    /// </summary>
    /// <param name="loadSettings">
    /// Reads the settings. RetroServer passes the reading of x25switch-config.json, so the management API can
    /// save a changed file name or listen address and restart the switch alone, without restarting RetroServer.
    /// </param>
    /// <param name="retroFsPath">
    /// The RetroFS data folder; a relative configuration file path is taken from it.
    /// </param>
    /// <param name="logger">
    /// Receives the switch's log lines.
    /// </param>
    public X25SwitchHostedService(SettingsLoader loadSettings, string retroFsPath, ILogger<X25SwitchHostedService> logger)
        // One telemetry for the service's whole life, so the log lines and figures survive a restart of the switch.
        : base("X.25 switch", new RetroTelemetry(TelemetryName))
    {
        ArgumentNullException.ThrowIfNull(loadSettings);
        ArgumentNullException.ThrowIfNull(retroFsPath);
        ArgumentNullException.ThrowIfNull(logger);
        _loadSettings = loadSettings;
        _retroFsPath = retroFsPath;
        _logger = logger;

        Telemetry.AddGauge("retroio.x25switch.calls.active", "{call}", "Calls and permanent circuits up now.",
            () => Runner?.Node.ActiveStitchCount ?? 0);
        Telemetry.AddGauge("retroio.x25switch.ports.connected", "{port}", "Ports whose far end is connected now.",
            CountConnectedPorts);
    }

    /// <summary>
    /// Gets the running switch, or null when it is not running.
    /// </summary>
    public X25SwitchRunner? Runner
    {
        get
        {
            lock (_lock)
            {
                return _runner;
            }
        }
    }

    /// <summary>
    /// Gets the settings the running switch was started with, or null when it is not running.
    /// </summary>
    /// <remarks>
    /// The management API compares these with the saved file to say whether a restart is needed.
    /// </remarks>
    public X25SwitchServerConfiguration? RunningSettings
    {
        get
        {
            lock (_lock)
            {
                return _runningSettings;
            }
        }
    }

    /// <summary>
    /// Gets the full path of the switch's configuration file as the settings name it now, or empty when none is set.
    /// </summary>
    public string ConfigFilePath => ResolveConfigFilePath(_loadSettings());

    /// <inheritdoc />
    /// <exception cref="InvalidOperationException">
    /// Thrown when no configuration file is set, when it cannot be read, or when the switch cannot start. The message
    /// says which.
    /// </exception>
    protected override Task StartModuleAsync(CancellationToken cancellationToken)
    {
        X25SwitchServerConfiguration settings = _loadSettings();
        string path = ResolveConfigFilePath(settings);
        if (path.Length == 0)
        {
            throw new InvalidOperationException(
                "X.25 switch: no configuration file is set (ConfigFile in x25switch-config.json, or --X25Switch:ConfigFile).");
        }

        SwitchConfig switchConfig;
        DateTime fileTime;
        try
        {
            // Read before the file, so a save that lands while it is read shows as a change.
            fileTime = File.GetLastWriteTimeUtc(path);
            switchConfig = SwitchConfigLoader.LoadFile(path);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new InvalidOperationException($"X.25 switch: cannot read {path}: {ex.Message}", ex);
        }

        // The switch's log lines go to RetroServer's log and, when the monitoring stream runs, to its viewers too,
        // as the x25switch program sends them.
        // One forwarder per run; it used to be made at every start and never let go.
        MonitorLoggerProvider forwarder = new MonitorLoggerProvider();
        ILogger switchLogger = new BothLogger(_logger, forwarder.CreateLogger("x25switch"), this);
        X25SwitchRunner runner;
        try
        {
            runner = X25SwitchRunner.Start(switchConfig, switchLogger, forwarder, settings.BindAddress);
        }
        catch (InvalidOperationException ex)
        {
            forwarder.Dispose();
            throw new InvalidOperationException($"X.25 switch: {ex.Message}", ex);
        }
        catch
        {
            forwarder.Dispose();
            throw;
        }

        lock (_lock)
        {
            _forwarder = forwarder;
            _runner = runner;
            _runningSettings = settings;
            _runningFileWriteTimeUtc = fileTime;
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    protected override Task StopModuleAsync(CancellationToken cancellationToken)
    {
        // The admin tool can switch the switch on again in the same process; that makes a new runner.
        X25SwitchRunner? runner;
        MonitorLoggerProvider? forwarder;
        lock (_lock)
        {
            runner = _runner;
            forwarder = _forwarder;
            _runner = null;
            _forwarder = null;
            _runningSettings = null;
            _runningFileWriteTimeUtc = null;
        }

        runner?.Stop();
        forwarder?.Dispose();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    DateTime? IX25SwitchControl.RunningFileWriteTimeUtc
    {
        get
        {
            lock (_lock)
            {
                return _runningFileWriteTimeUtc;
            }
        }
    }

    /// <inheritdoc />
    public X25SwitchLiveDto GetLive(long logAfter)
    {
        X25SwitchLiveDto dto = new X25SwitchLiveDto();
        List<TelemetryLogRecord> records = new List<TelemetryLogRecord>();
        Telemetry.CollectLog(logAfter, records);
        for (int i = 0; i < records.Count; i++)
        {
            TelemetryLogRecord r = records[i];
            dto.Log.Add(new X25LogLineDto { Seq = r.Sequence, Time = r.TimestampUtc, Level = r.Level.ToString(), Message = r.Message });
        }

        X25SwitchRunner? runner = Runner;

        if (runner == null)
        {
            return dto;
        }

        SwitchNode node = runner.Node;
        long now = Environment.TickCount64;
        dto.Running = true;
        dto.Name = runner.Name;
        dto.Dnic = node.Config.Dnic;
        dto.UptimeSeconds = Math.Max(0, (now - node.UptimeStartMs) / 1000);
        dto.ManagementConsolePort = runner.ManagementConsolePort;
        dto.MonitorPort = runner.MonitorPort;

        IReadOnlyList<ISwitchPort> ports = node.Ports;
        for (int i = 0; i < ports.Count; i++)
        {
            ISwitchPort port = ports[i];
            PortConfig pc = port.Config;
            PortCounters c = port.Counters;
            dto.Ports.Add(new X25PortLiveDto
            {
                Id = port.Id,
                Name = pc.Name,
                Type = pc.Type == PortType.Trunk ? "trunk" : "access",
                Transport = TransportWord(pc.Transport),
                Mode = pc.Mode == PortMode.Dte ? "dte" : "dce",
                Active = port.Active,
                PeerConnected = port.PeerConnected,
                CallsIn = c.CallsIn,
                CallsOut = c.CallsOut,
                CallsCleared = c.CallsCleared,
                PacketsIn = c.PacketsIn,
                PacketsOut = c.PacketsOut,
                BytesIn = c.BytesIn,
                BytesOut = c.BytesOut,
            });
        }

        // The switch clock is Environment.TickCount64 (SwitchCore.ClockMs), the same as "now" above.
        List<VcStitch> stitches = node.SnapshotStitches();
        for (int i = 0; i < stitches.Count; i++)
        {
            VcStitch v = stitches[i];
            dto.Calls.Add(new X25CallLiveDto
            {
                InPort = v.InPort.Id,
                InChannel = v.InLci,
                OutPort = v.OutPort.Id,
                OutChannel = v.OutLci,
                Calling = v.CallingAddress,
                Called = v.CalledAddress,
                Connected = v.ConnectedTimeMs > 0,
                Seconds = v.StartTimeMs > 0 ? Math.Max(0, (now - v.StartTimeMs) / 1000) : 0,
                BytesForward = (long)Math.Min(v.BytesForward, long.MaxValue),
                BytesReverse = (long)Math.Min(v.BytesReverse, long.MaxValue),
            });
        }

        return dto;
    }

    /// <summary>
    /// Keeps one log line for the live view and the telemetry API; the oldest go when the store is full.
    /// </summary>
    /// <param name="level">
    /// The line's level.
    /// </param>
    /// <param name="message">
    /// The line's text.
    /// </param>
    internal void KeepLogLine(LogLevel level, string message)
    {
        Telemetry.Log(level, message);
    }

    private long CountConnectedPorts()
    {
        X25SwitchRunner? runner = Runner;
        if (runner == null)
        {
            return 0;
        }

        IReadOnlyList<ISwitchPort> ports = runner.Node.Ports;
        long n = 0;
        for (int i = 0; i < ports.Count; i++)
        {
            if (ports[i].PeerConnected)
            {
                n++;
            }
        }

        return n;
    }

    /// <summary>
    /// Makes a loader that always gives the same settings.
    /// </summary>
    /// <param name="config">
    /// The settings.
    /// </param>
    /// <returns>
    /// The loader.
    /// </returns>
    private static SettingsLoader FixedSettings(X25SwitchServerConfiguration config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return () => config;
    }

    /// <summary>
    /// Gives the full path of the configuration file the settings name.
    /// </summary>
    /// <param name="settings">
    /// The settings.
    /// </param>
    /// <returns>
    /// The full path, or empty when none is set; a relative name is taken from the RetroFS data folder.
    /// </returns>
    private string ResolveConfigFilePath(X25SwitchServerConfiguration settings)
    {
        return string.IsNullOrEmpty(settings.ConfigFile) ? string.Empty : Path.GetFullPath(settings.ConfigFile, _retroFsPath);
    }

    private static string TransportWord(PortTransport transport)
    {
        switch (transport)
        {
            case PortTransport.HdlcTcp:
                return "hdlc-tcp";
            case PortTransport.HdlcSerial:
                return "hdlc-serial";
            case PortTransport.HdlcPpp:
                return "hdlc-ppp";
            default:
                return "xot";
        }
    }

    /// <summary>
    /// A logger that writes every line to two loggers: RetroServer's log and the monitoring stream.
    /// </summary>
    private sealed class BothLogger : ILogger
    {
        private readonly ILogger _first;
        private readonly ILogger _second;
        private readonly X25SwitchHostedService _keeper;

        /// <summary>
        /// Initialises the logger.
        /// </summary>
        /// <param name="first">
        /// The first logger.
        /// </param>
        /// <param name="second">
        /// The second logger.
        /// </param>
        /// <param name="keeper">
        /// Keeps the last lines (Information and above) for the live view.
        /// </param>
        public BothLogger(ILogger first, ILogger second, X25SwitchHostedService keeper)
        {
            _keeper = keeper;
            _first = first;
            _second = second;
        }

        /// <inheritdoc />
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull
        {
            return _first.BeginScope(state);
        }

        /// <inheritdoc />
        public bool IsEnabled(LogLevel logLevel)
        {
            return logLevel >= LogLevel.Information || _first.IsEnabled(logLevel) || _second.IsEnabled(logLevel);
        }

        /// <inheritdoc />
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (_first.IsEnabled(logLevel))
            {
                _first.Log(logLevel, eventId, state, exception, formatter);
            }

            if (_second.IsEnabled(logLevel))
            {
                _second.Log(logLevel, eventId, state, exception, formatter);
            }

            if (logLevel >= LogLevel.Information)
            {
                _keeper.KeepLogLine(logLevel, formatter(state, exception));
            }
        }
    }
}
