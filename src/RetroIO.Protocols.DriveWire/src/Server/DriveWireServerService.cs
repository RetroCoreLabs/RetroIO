//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using RetroIO.Protocols.DriveWire.Drives;
using RetroIO.Telemetry;

namespace RetroIO.Protocols.DriveWire.Server;

/// <summary>
/// The DriveWire server as a hosted service: mounts the configured drives, listens on TCP and runs one
/// <see cref="DriveWireSession"/> per connection.
/// </summary>
/// <remarks>
/// <para>
/// A Becker port connects once per emulated machine and keeps the connection, so each connection is one client. Several
/// clients may be connected at the same time; they share the drive table.
/// </para>
/// <para>
/// Stopping closes the listener and every connection and ejects every drive, which closes the image files. Starting again
/// mounts the configured drives again, so a host can stop the service, change an image file and start it.
/// </para>
/// </remarks>
public sealed class DriveWireServerService : RetroModule
{
    private readonly Func<DriveWireServerOptions> _readOptions;
    private readonly DriveWireDriveTable _drives;
    private readonly DriveWireServerStatistics _statistics;
    private readonly ILoggerFactory _loggerFactory;
    private readonly TimeProvider? _timeProvider;
    private readonly ConcurrentDictionary<long, DriveWireSession> _sessions = new ConcurrentDictionary<long, DriveWireSession>();
    private DriveWireServerOptions _options;
    private TaskCompletionSource<IPEndPoint> _listeningNow =
        new TaskCompletionSource<IPEndPoint>(TaskCreationOptions.RunContinuationsAsynchronously);

    // What one run holds; made by the start and let go by the stop.
    private CancellationTokenSource? _runStop;
    private TcpListener? _listener;
    private Task? _acceptLoop;

    /// <summary>
    /// Creates the service with fixed settings, used at every start.
    /// </summary>
    /// <param name="options">
    /// The server settings.
    /// </param>
    /// <param name="drives">
    /// The drive table to mount the configured drives in.
    /// </param>
    /// <param name="statistics">
    /// The counters to update.
    /// </param>
    /// <param name="loggerFactory">
    /// Makes the loggers, or null for no logging.
    /// </param>
    /// <param name="timeProvider">
    /// The clock OP_TIME reads, or null for the system clock.
    /// </param>
    public DriveWireServerService(
        DriveWireServerOptions options,
        DriveWireDriveTable drives,
        DriveWireServerStatistics statistics,
        ILoggerFactory? loggerFactory = null,
        TimeProvider? timeProvider = null)
        : this(FixedOptions(options), drives, statistics, loggerFactory, timeProvider)
    {
        _options = options;
    }

    /// <summary>
    /// Creates the service with settings read again at each start, so a saved change is used at the next start.
    /// </summary>
    /// <param name="readOptions">
    /// Reads the server settings now; called once at each start.
    /// </param>
    /// <param name="drives">
    /// The drive table to mount the configured drives in.
    /// </param>
    /// <param name="statistics">
    /// The counters to update.
    /// </param>
    /// <param name="loggerFactory">
    /// Makes the loggers, or null for no logging.
    /// </param>
    /// <param name="timeProvider">
    /// The clock OP_TIME reads, or null for the system clock.
    /// </param>
    public DriveWireServerService(
        Func<DriveWireServerOptions> readOptions,
        DriveWireDriveTable drives,
        DriveWireServerStatistics statistics,
        ILoggerFactory? loggerFactory = null,
        TimeProvider? timeProvider = null)
        : base("DriveWire", MakeTelemetry(loggerFactory))
    {
        _readOptions = readOptions ?? throw new ArgumentNullException(nameof(readOptions));
        _drives = drives ?? throw new ArgumentNullException(nameof(drives));
        _statistics = statistics ?? throw new ArgumentNullException(nameof(statistics));
        _loggerFactory = loggerFactory ?? NullLoggerFactory.Instance;
        _timeProvider = timeProvider;

        // Until the first start there are no read settings yet; the defaults stand in for Options.
        _options = new DriveWireServerOptions();

        // The shared RetroServer metrics and log (RetroIO.Telemetry); each metric reads a counter of
        // DriveWireServerStatistics.
        DriveWireServerStatistics st = _statistics;
        Telemetry.AddCounter("retroio.drivewire.connections", "{connection}", "Client connections since start.", () => st.Connections);
        Telemetry.AddUpDownCounter("retroio.drivewire.connections.active", "{connection}", "Clients connected now.", () => st.ActiveConnections);
        Telemetry.AddCounter("retroio.drivewire.transactions", "{transaction}", "Transactions handled.", () => st.Transactions);
        Telemetry.AddCounter("retroio.drivewire.sectors", "{sector}", "Sectors moved.", () => st.SectorsRead, Tag("operation", "read"));
        Telemetry.AddCounter("retroio.drivewire.sectors", "{sector}", "Sectors moved.", () => st.SectorsWritten, Tag("operation", "write"));
        Telemetry.AddCounter("retroio.drivewire.retries", "{transaction}", "Transactions the client sent again.", () => st.Rereads, Tag("operation", "read"));
        Telemetry.AddCounter("retroio.drivewire.retries", "{transaction}", "Transactions the client sent again.", () => st.Rewrites, Tag("operation", "write"));
        Telemetry.AddCounter("retroio.drivewire.errors", "{error}", "Failed transactions.", () => st.ReadErrors, Tag("reason", "read"));
        Telemetry.AddCounter("retroio.drivewire.errors", "{error}", "Failed transactions.", () => st.WriteErrors, Tag("reason", "write"));
        Telemetry.AddCounter("retroio.drivewire.errors", "{error}", "Failed transactions.", () => st.ChecksumErrors, Tag("reason", "checksum"));
        Telemetry.AddCounter("retroio.drivewire.errors", "{error}", "Failed transactions.", () => st.Timeouts, Tag("reason", "timeout"));
        Telemetry.AddCounter("retroio.drivewire.errors", "{error}", "Failed transactions.", () => st.UnknownOpCodes, Tag("reason", "unknown_operation"));
        Telemetry.AddCounter("retroio.drivewire.resets", "{reset}", "Client resets.", () => st.Resets);
        Telemetry.AddCounter("retroio.drivewire.io", "By", "Bytes on the client connections.", () => st.BytesReceived, Tag("direction", "in"));
        Telemetry.AddCounter("retroio.drivewire.io", "By", "Bytes on the client connections.", () => st.BytesSent, Tag("direction", "out"));
    }

    /// <summary>
    /// The name of the DriveWire server in metrics and logs, and its meter name for OpenTelemetry.
    /// </summary>
    /// <remarks>
    /// The same text the module's <see cref="RetroModule.TelemetryName"/> gives; kept as a constant for the places that
    /// need it before a service exists.
    /// </remarks>
    public new const string TelemetryName = "RetroIO.DriveWire";

    /// <summary>
    /// Makes the server's metrics and log, in the shape every RetroServer part uses. The log lines of each client session
    /// still go only to the session logger (see the plan).
    /// </summary>
    /// <param name="loggerFactory">
    /// Makes the logger the log lines are written to as well, or null for none.
    /// </param>
    /// <returns>
    /// The telemetry, owned by the module for its whole life.
    /// </returns>
    private static RetroTelemetry MakeTelemetry(ILoggerFactory? loggerFactory)
    {
        ILogger logger = (loggerFactory ?? NullLoggerFactory.Instance).CreateLogger<DriveWireServerService>();
        return new RetroTelemetry(TelemetryName, logger);
    }

    /// <summary>
    /// Turns fixed settings into a reader that gives them at every start.
    /// </summary>
    /// <param name="options">
    /// The settings.
    /// </param>
    /// <returns>
    /// The reader.
    /// </returns>
    private static Func<DriveWireServerOptions> FixedOptions(DriveWireServerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return () => options;
    }

    /// <summary>
    /// Raised when a client finishes a print job. The arguments are the session and the job's bytes.
    /// </summary>
    public event Action<DriveWireSession, byte[]>? PrintJobReceived;

    /// <summary>
    /// Raised when a client connects, before its first transaction is read. A host can attach to the session's virtual
    /// serial channels here.
    /// </summary>
    public event Action<DriveWireSession>? SessionStarted;

    /// <summary>
    /// Gets the drive table.
    /// </summary>
    public DriveWireDriveTable Drives => _drives;

    /// <summary>
    /// Gets the counters.
    /// </summary>
    public DriveWireServerStatistics Statistics => _statistics;

    /// <summary>
    /// Gets the settings.
    /// </summary>
    public DriveWireServerOptions Options => _options;

    /// <summary>
    /// Gets the end point the server listens on once it has started, or null while it is not listening.
    /// </summary>
    /// <remarks>
    /// With <see cref="DriveWireServerOptions.Port"/> set to 0 the system picks a free port; this gives the one it picked.
    /// </remarks>
    public IPEndPoint? LocalEndPoint { get; private set; }

    /// <summary>
    /// Waits until the server listens.
    /// </summary>
    /// <param name="cancellationToken">
    /// Stops the wait.
    /// </param>
    /// <returns>
    /// The end point it listens on.
    /// </returns>
    public Task<IPEndPoint> WaitUntilListeningAsync(CancellationToken cancellationToken)
    {
        return _listeningNow.Task.WaitAsync(cancellationToken);
    }

    /// <summary>
    /// Gets the sessions that are connected now.
    /// </summary>
    /// <returns>
    /// A new array of the sessions.
    /// </returns>
    public DriveWireSession[] GetSessions()
    {
        ICollection<DriveWireSession> values = _sessions.Values;
        DriveWireSession[] result = new DriveWireSession[values.Count];
        values.CopyTo(result, 0);
        return result;
    }

    /// <summary>
    /// Mounts an image file in a drive number while the server runs.
    /// </summary>
    /// <param name="driveNumber">
    /// The drive number.
    /// </param>
    /// <param name="path">
    /// The image file.
    /// </param>
    /// <param name="readOnly">
    /// True to refuse writes.
    /// </param>
    /// <remarks>
    /// The exceptions of <see cref="DriveWireImageDrive.Open"/> are passed on; the drive number keeps what it had.
    /// </remarks>
    public void Mount(byte driveNumber, string path, bool readOnly)
    {
        DriveWireImageDrive drive = DriveWireImageDrive.Open(path, readOnly);
        _drives.Mount(driveNumber, drive);
        Telemetry.Log(
            LogLevel.Information,
            $"drive {driveNumber}: {drive.Name} ({drive.TotalSectors} sectors, {drive.FileSystemType}{(readOnly ? ", read-only" : string.Empty)})",
            Tag("drive", driveNumber.ToString(System.Globalization.CultureInfo.InvariantCulture)));
    }

    /// <summary>
    /// Reads the settings now, mounts the configured drives and starts listening. Returns once the port is open; the
    /// connections are accepted in the background until the stop.
    /// </summary>
    /// <param name="cancellationToken">
    /// Stops the start.
    /// </param>
    /// <returns>
    /// A task that completes when the server listens.
    /// </returns>
    /// <exception cref="IOException">
    /// Thrown when the port cannot be opened; the message names the address and port.
    /// </exception>
    protected override Task StartModuleAsync(CancellationToken cancellationToken)
    {
        if (_listeningNow.Task.IsCompleted)
        {
            _listeningNow = new TaskCompletionSource<IPEndPoint>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        _options = _readOptions() ?? throw new InvalidOperationException("The DriveWire settings could not be read.");
        MountConfiguredDrives();

        IPAddress address = ParseBindAddress(_options.BindAddress);
        TcpListener listener = new TcpListener(address, _options.Port);
        _listener = listener;
        try
        {
            listener.Start();
        }
        catch (SocketException ex)
        {
            _listeningNow.TrySetException(ex);

            // C7: the reason names the address and port, so a user can tell which setting to change or which program to
            // close. The switch shows it as the server's failure reason.
            throw new IOException(
                $"DriveWire cannot listen on TCP {address}:{_options.Port}: {ex.Message}. Another program may hold the port.",
                ex);
        }

        LocalEndPoint = (IPEndPoint)listener.LocalEndpoint;
        Telemetry.Log(LogLevel.Information, $"listening on {LocalEndPoint}");
        _listeningNow.TrySetResult(LocalEndPoint);

        _runStop = new CancellationTokenSource();
        _acceptLoop = AcceptLoopAsync(listener, _runStop.Token);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Closes the listener and every connection, waits for the sessions to end, and ejects every drive, which closes the
    /// image files.
    /// </summary>
    /// <param name="cancellationToken">
    /// Not used: the sessions end as soon as their connections are closed.
    /// </param>
    /// <returns>
    /// A task that completes when nothing of the run is left.
    /// </returns>
    protected override async Task StopModuleAsync(CancellationToken cancellationToken)
    {
        CancellationTokenSource? runStop = _runStop;
        _runStop = null;
        runStop?.Cancel();
        _listener?.Stop();
        _listener = null;

        Task? acceptLoop = _acceptLoop;
        _acceptLoop = null;
        if (acceptLoop != null)
        {
            // The loop waits for its sessions; it never throws (a run error is reported, not thrown).
            await acceptLoop.ConfigureAwait(false);
        }

        runStop?.Dispose();
        LocalEndPoint = null;
        _drives.EjectAll();
    }

    /// <summary>
    /// Accepts connections until the stop, one session each, and waits for every session before it ends.
    /// </summary>
    /// <param name="listener">
    /// The listener of this run.
    /// </param>
    /// <param name="stoppingToken">
    /// Signals the stop.
    /// </param>
    /// <returns>
    /// A task that completes when the listener and every session have ended. It does not fault: an error is reported as
    /// the module's failure.
    /// </returns>
    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken stoppingToken)
    {
        List<Task> sessionTasks = new List<Task>();
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                TcpClient client = await listener.AcceptTcpClientAsync(stoppingToken).ConfigureAwait(false);
                sessionTasks.Add(RunClientAsync(client, stoppingToken));
                for (int i = sessionTasks.Count - 1; i >= 0; i--)
                {
                    if (sessionTasks[i].IsCompleted)
                    {
                        sessionTasks.RemoveAt(i);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // A normal stop. It must not be thrown on: a hosted service that faults stops the whole host, and the management
            // API can stop this service on its own while the host keeps running.
        }
        catch (Exception ex) when (stoppingToken.IsCancellationRequested && (ex is SocketException || ex is ObjectDisposedException))
        {
            // The stop closed the listener under the accept: also a normal stop.
        }
        catch (Exception ex)
        {
            // An error after the listener was up: the module is shown as failed with the reason.
            ReportRunFailed(ex);
        }
        finally
        {
            try
            {
                await Task.WhenAll(sessionTasks).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Telemetry.Log(LogLevel.Error, ex, "a client session ended with an error");
            }
        }
    }

    private void MountConfiguredDrives()
    {
        List<DriveWireDriveOptions> drives = _options.Drives;
        for (int i = 0; i < drives.Count; i++)
        {
            DriveWireDriveOptions entry = drives[i];
            if (entry.Drive < 0 || entry.Drive > 255)
            {
                Telemetry.Log(LogLevel.Error, $"drive number {entry.Drive} for {entry.Path} is not 0 to 255; not mounted");
                continue;
            }

            try
            {
                Mount((byte)entry.Drive, entry.Path, entry.ReadOnly);
            }
            catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is NotSupportedException || ex is UnauthorizedAccessException || ex is ArgumentException)
            {
                // One bad image must not keep the other drives from being served. The drive stays empty, so the client gets
                // E$NotRdy for it, and the reason is in the log.
                Telemetry.Log(LogLevel.Error, ex, $"drive {entry.Drive}: {entry.Path} could not be mounted");
            }
        }
    }

    private async Task RunClientAsync(TcpClient client, CancellationToken stoppingToken)
    {
        string remote = client.Client.RemoteEndPoint?.ToString() ?? "unknown";
        DriveWireSession session = new DriveWireSession(
            _drives,
            _statistics,
            _options,
            remote,
            _loggerFactory.CreateLogger<DriveWireSession>(),
            _timeProvider);

        session.PrintJobReceived += OnPrintJob;
        _sessions[session.Id] = session;
        _statistics.RecordConnectionOpened();
        Telemetry.Log(LogLevel.Information, $"client {remote} connected (session {session.Id})", Tag("client", remote));
        try
        {
            client.NoDelay = true;
            SessionStarted?.Invoke(session);
            using NetworkStream stream = client.GetStream();
            await session.RunAsync(stream, stoppingToken).ConfigureAwait(false);
        }
        finally
        {
            client.Dispose();
            _sessions.TryRemove(session.Id, out _);
            session.PrintJobReceived -= OnPrintJob;
            _statistics.RecordConnectionClosed();
            Telemetry.Log(LogLevel.Information, $"client {remote} disconnected (session {session.Id})", Tag("client", remote));
        }
    }

    private static KeyValuePair<string, string> Tag(string key, string value)
    {
        return new KeyValuePair<string, string>(key, value);
    }

    private void OnPrintJob(DriveWireSession session, byte[] job)
    {
        PrintJobReceived?.Invoke(session, job);
    }

    private static IPAddress ParseBindAddress(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return IPAddress.Loopback;
        }

        if (IPAddress.TryParse(text, out IPAddress? address))
        {
            return address;
        }

        throw new ArgumentException("The DriveWire bind address is not an IP address: " + text, nameof(text));
    }
}
