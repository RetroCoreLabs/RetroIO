//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RetroIO.Protocols.X25.Switch;
using RetroIO.Protocols.X25.Switch.Hosting;
using RetroIO.Server.Hosting.Configuration;

namespace RetroIO.Server.X25;

/// <summary>
/// Runs the X.25 switch, with its telnet management console and monitoring stream, for as long as RetroServer runs.
/// </summary>
/// <remarks>
/// The switch is started through <see cref="X25SwitchRunner"/>, a copy of the start-up of the x25switch
/// program in RetroX25, and reads the same configuration file format. Its configuration file is read again on every start, so a changed file is used
/// the next time the switch is switched on.
/// </remarks>
public sealed class X25SwitchHostedService : IHostedService, IDisposable
{
    private readonly X25SwitchServerConfiguration _config;
    private readonly string _retroFsPath;
    private readonly ILogger<X25SwitchHostedService> _logger;
    private readonly object _lock = new object();
    private X25SwitchRunner? _runner;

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
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(retroFsPath);
        ArgumentNullException.ThrowIfNull(logger);
        _config = config;
        _retroFsPath = retroFsPath;
        _logger = logger;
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
    /// Gets the full path of the switch's configuration file, or empty when none is set.
    /// </summary>
    public string ConfigFilePath => string.IsNullOrEmpty(_config.ConfigFile) ? string.Empty : Path.GetFullPath(_config.ConfigFile, _retroFsPath);

    /// <inheritdoc />
    /// <exception cref="InvalidOperationException">
    /// Thrown when no configuration file is set, when it cannot be read, or when the switch cannot start. The message
    /// says which.
    /// </exception>
    public Task StartAsync(CancellationToken cancellationToken)
    {
        string path = ConfigFilePath;
        if (path.Length == 0)
        {
            throw new InvalidOperationException(
                "X.25 switch: no configuration file is set (ConfigFile in x25switch-config.json, or --X25Switch:ConfigFile).");
        }

        SwitchConfig switchConfig;
        try
        {
            switchConfig = SwitchConfigLoader.LoadFile(path);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new InvalidOperationException($"X.25 switch: cannot read {path}: {ex.Message}", ex);
        }

        // The switch's log lines go to RetroServer's log and, when the monitoring stream runs, to its viewers too,
        // as the x25switch program sends them.
        MonitorLoggerProvider forwarder = new MonitorLoggerProvider();
        ILogger switchLogger = new BothLogger(_logger, forwarder.CreateLogger("x25switch"));
        X25SwitchRunner runner;
        try
        {
            runner = X25SwitchRunner.Start(switchConfig, switchLogger, forwarder, _config.BindAddress);
        }
        catch (InvalidOperationException ex)
        {
            throw new InvalidOperationException($"X.25 switch: {ex.Message}", ex);
        }

        lock (_lock)
        {
            _runner = runner;
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        // The admin tool can switch the switch on again in the same process; that makes a new runner.
        X25SwitchRunner? runner;
        lock (_lock)
        {
            runner = _runner;
            _runner = null;
        }

        runner?.Stop();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        StopAsync(CancellationToken.None).GetAwaiter().GetResult();
    }

    /// <summary>
    /// A logger that writes every line to two loggers: RetroServer's log and the monitoring stream.
    /// </summary>
    private sealed class BothLogger : ILogger
    {
        private readonly ILogger _first;
        private readonly ILogger _second;

        /// <summary>
        /// Initialises the logger.
        /// </summary>
        /// <param name="first">
        /// The first logger.
        /// </param>
        /// <param name="second">
        /// The second logger.
        /// </param>
        public BothLogger(ILogger first, ILogger second)
        {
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
            return _first.IsEnabled(logLevel) || _second.IsEnabled(logLevel);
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
        }
    }
}
