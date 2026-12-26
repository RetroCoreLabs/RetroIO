//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RetroIO.Protocols.Tnfs.Protocol;
using RetroIO.Protocols.Tnfs.Server.Handlers;
using RetroIO.Protocols.Tnfs.Server.Transport;
using RetroIO.Security.Implementation.Auditing;
using RetroIO.Security.Implementation.RateLimiting;
using RetroIO.Telemetry;

namespace RetroIO.Protocols.Tnfs.Server;

/// <summary>
/// TNFS protocol server background service.
/// Coordinates multiple transports (UDP, TCP, etc.) and TNFS message handling.
/// </summary>
/// <remarks>
/// SINTRAN text parity (the <c>ndfs.parity</c> side-file key) does not apply here: TNFS clients are
/// 8-bit home computers (Atari, MSX and others through FujiNet), never a SINTRAN machine, so a file is
/// served with the bytes the host holds. Only the COSMOS file server, whose clients are SINTRAN,
/// puts the even-parity bit back (see FolderFileStore in RetroIO.Protocols.Xmsg.Ndfs).
/// </remarks>
public sealed class TnfsServerService : RetroModule
{
    private readonly IEnumerable<ITransport> _transports;
    private readonly Func<ITransport[]>? _makeTransports;

    // What one run holds; made by the start and let go by the stop.
    private ITransport[] _runTransports = Array.Empty<ITransport>();
    private Task[] _runTasks = Array.Empty<Task>();
    private CancellationTokenSource? _runStop;
    private bool _runTransportsAreOwned;
    private readonly SessionCommandHandler _sessionHandler;
    private readonly DirectoryCommandHandler _directoryHandler;
    private readonly FileCommandHandler _fileHandler;
    private readonly ILogger<TnfsServerService> _logger;
    private readonly SessionManager _sessionManager;
    private readonly InMemoryRateLimiter? _rateLimiter;
    private readonly SecurityEventEmitter? _securityEvents;
    private readonly TnfsServerStatistics? _statistics;

    /// <summary>
    /// Creates the service.
    /// </summary>
    /// <param name="transports">
    /// The transports to run.
    /// </param>
    /// <param name="sessionHandler">
    /// The handler for session commands.
    /// </param>
    /// <param name="directoryHandler">
    /// The handler for directory commands.
    /// </param>
    /// <param name="fileHandler">
    /// The handler for file commands.
    /// </param>
    /// <param name="sessionManager">
    /// The session manager.
    /// </param>
    /// <param name="logger">
    /// The logger to write to.
    /// </param>
    /// <param name="rateLimiter">
    /// The rate limiter, or null for none.
    /// </param>
    /// <param name="securityEvents">
    /// The emitter for security events, or null for none.
    /// </param>
    /// <param name="statistics">
    /// The statistics collector, or null for none. Its telemetry is the module's telemetry; with none the module makes
    /// its own.
    /// </param>
    /// <param name="makeTransports">
    /// Reads the settings now and makes the transports for one run; called at each start, so a changed port or
    /// address is used at the next start. The transports it makes are disposed at the stop. Null runs
    /// <paramref name="transports"/> at every start.
    /// </param>
    public TnfsServerService(
        IEnumerable<ITransport> transports,
        SessionCommandHandler sessionHandler,
        DirectoryCommandHandler directoryHandler,
        FileCommandHandler fileHandler,
        SessionManager sessionManager,
        ILogger<TnfsServerService> logger,
        InMemoryRateLimiter? rateLimiter = null,
        SecurityEventEmitter? securityEvents = null,
        TnfsServerStatistics? statistics = null,
        Func<ITransport[]>? makeTransports = null)
        : base("TNFS", statistics?.Telemetry ?? new RetroIO.Telemetry.RetroTelemetry(TnfsServerStatistics.TelemetryName))
    {
        _makeTransports = makeTransports;
        _transports = transports;
        _sessionHandler = sessionHandler;
        _directoryHandler = directoryHandler;
        _fileHandler = fileHandler;
        _sessionManager = sessionManager;
        _logger = logger;
        _rateLimiter = rateLimiter;
        _securityEvents = securityEvents;
        _statistics = statistics;
    }

    /// <summary>
    /// Makes this run's transports (reading the settings now when a maker was given), hooks the message handler to each
    /// and starts them. Returns once every transport has bound its port; a port that cannot be bound fails the start.
    /// </summary>
    /// <param name="cancellationToken">
    /// Stops the start.
    /// </param>
    /// <returns>
    /// A task that completes when every transport listens.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when no transport is configured.
    /// </exception>
    /// <exception cref="IOException">
    /// Thrown when a transport cannot bind its port; the message names the port.
    /// </exception>
    protected override Task StartModuleAsync(CancellationToken cancellationToken)
    {
        ITransport[] transportList;
        if (_makeTransports != null)
        {
            transportList = _makeTransports();
            _runTransportsAreOwned = true;
        }
        else
        {
            List<ITransport> given = new List<ITransport>(_transports);
            transportList = given.ToArray();
            _runTransportsAreOwned = false;
        }

        _runTransports = transportList;
        _logger.LogInformation("TNFS Server starting with {Count} transport(s)...", transportList.Length);
        if (transportList.Length == 0)
        {
            // It used to log this and end its run at once, so the switch showed TNFS running while nothing listened.
            throw new InvalidOperationException("TNFS has no transport switched on (EnableUdp and EnableTcp are both off).");
        }

        // Hook up message handler to ALL transports
        for (int i = 0; i < transportList.Length; i++)
        {
            transportList[i].OnMessageReceived += HandleMessageAsync;
            _logger.LogInformation("  - {Type} transport registered", transportList[i].TransportType);
        }

        // Run ALL transports concurrently. Each binds its port before its first wait, so a port that cannot be bound
        // shows as a task that has already failed when RunAsync returns.
        _runStop = new CancellationTokenSource();
        Task[] tasks = new Task[transportList.Length];
        _runTasks = tasks;
        for (int i = 0; i < transportList.Length; i++)
        {
            tasks[i] = transportList[i].RunAsync(_runStop.Token);
        }

        for (int i = 0; i < tasks.Length; i++)
        {
            if (tasks[i].IsFaulted)
            {
                // The base stops this run (the other transports too) and marks the module failed with this reason.
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(tasks[i].Exception!.InnerException!).Throw();
            }
        }

        // A transport that ends with an error after the start marks the module failed.
        for (int i = 0; i < tasks.Length; i++)
        {
            tasks[i].ContinueWith(
                ended =>
                {
                    if (ended.IsFaulted && ended.Exception != null)
                    {
                        _logger.LogError(ended.Exception, "TNFS Server error");
                        ReportRunFailed(ended.Exception);
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Stops every transport and waits for them, unhooks the handler, and closes every session with the files and
    /// folders it holds open.
    /// </summary>
    /// <param name="cancellationToken">
    /// Not used: the transports end as soon as they are told to stop.
    /// </param>
    /// <returns>
    /// A task that completes when nothing of the run is left.
    /// </returns>
    protected override async Task StopModuleAsync(CancellationToken cancellationToken)
    {
        CancellationTokenSource? runStop = _runStop;
        _runStop = null;
        runStop?.Cancel();

        Task[] tasks = _runTasks;
        _runTasks = Array.Empty<Task>();
        for (int i = 0; i < tasks.Length; i++)
        {
            try
            {
                await tasks[i].ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // A normal stop, not a failure. It must NOT be rethrown: a BackgroundService whose
                // ExecuteAsync faults takes the whole host down with it (the default
                // BackgroundServiceExceptionBehavior is StopHost). That used to be invisible because
                // cancellation only ever happened while the process was shutting down anyway. Now that
                // the management API can stop the protocol servers on their own, rethrowing here would
                // kill the process -- and with it the API you would use to start them again.
            }
            catch (Exception ex)
            {
                // Already reported as the run's failure (or the start's); the stop goes on with the rest.
                _logger.LogError(ex, "TNFS Server error");
            }
        }

        // Unhooked again, so a stop and a new start (the admin tool switching TNFS off and on) hooks the handler once,
        // not once per start: hooked twice, every request was handled and answered twice.
        ITransport[] transportList = _runTransports;
        _runTransports = Array.Empty<ITransport>();
        for (int i = 0; i < transportList.Length; i++)
        {
            transportList[i].OnMessageReceived -= HandleMessageAsync;
            if (_runTransportsAreOwned)
            {
                transportList[i].Dispose();
            }
        }

        // The sessions of this run, with their open files and folders: a stopped server holds nothing open.
        _sessionManager.RemoveAllSessions();
        runStop?.Dispose();
        _logger.LogInformation("TNFS Server stopped");
    }

    private async ValueTask HandleMessageAsync(TnfsMessage request)
    {
        TnfsMessage? response = null;

        try
        {
            // Get session info for rate limiting
            var session = _sessionManager.FindSession(request.Header.SessionId);
            Guid userId = session?.UserId ?? Guid.Empty;
            bool isAdmin = session?.IsAuthenticated == true && session.IsAdmin;
            string clientIP = request.ClientIP?.ToString() ?? "UNKNOWN";

            // Estimate bytes to transfer (request size + estimated response size)
            int bytesToTransfer = request.Data.Length + 1024; // Conservative estimate

            // CHECK RATE LIMIT (if enabled)
            if (_rateLimiter != null)
            {
                var rateLimitResult = await _rateLimiter.CheckRateLimitAsync(
                    userId, clientIP, bytesToTransfer, isAdmin, CancellationToken.None);

                if (!rateLimitResult.IsAllowed)
                {
                    _logger.LogWarning("Rate limit exceeded for {IP} (User: {UserId}): {Reason}",
                        clientIP, userId, rateLimitResult.DenialReason);

                    // Emit security event
                    if (_securityEvents != null)
                    {
                        await _securityEvents.EmitAsync(new SecurityAuditEntry
                        {
                            EventType = SecurityEventType.RateLimitExceeded,
                            Severity = AuditSeverity.Warning,
                            PrincipalId = userId,
                            PrincipalName = session?.Username ?? "UNKNOWN",
                            IpAddress = clientIP,
                            SessionId = request.Header.SessionId.ToString("X4"),
                            Operation = $"TNFS Command 0x{request.Header.Command:X2}",
                            AccessGranted = false,
                            DenialReason = rateLimitResult.DenialReason,
                            Message = $"Rate limit exceeded: {rateLimitResult.DenialReason}"
                        });
                    }

                    // Return rate limit error (map to TNFS error code)
                    response = TnfsMessage.CreateResponse(request, TnfsReturnCode.EBUSY); // Closest TNFS error
                    if (request.Transport != null)
                    {
                        await request.Transport.SendAsync(response);
                    }
                    return;
                }
            }

            // Route by command
            response = request.Header.Command switch
            {
                // Session commands
                TnfsConstants.TNFS_MOUNT => _sessionHandler.HandleMount(request),
                TnfsConstants.TNFS_UMOUNT => _sessionHandler.HandleUnmount(request),

                // Directory commands
                TnfsConstants.TNFS_OPENDIR => _directoryHandler.HandleOpenDir(request),
                TnfsConstants.TNFS_READDIR => _directoryHandler.HandleReadDir(request),
                TnfsConstants.TNFS_READDIRX => _directoryHandler.HandleReadDirX(request),
                TnfsConstants.TNFS_OPENDIRX => _directoryHandler.HandleOpenDirX(request),
                TnfsConstants.TNFS_TELLDIR => _directoryHandler.HandleTellDir(request),
                TnfsConstants.TNFS_SEEKDIR => _directoryHandler.HandleSeekDir(request),
                TnfsConstants.TNFS_CLOSEDIR => _directoryHandler.HandleCloseDir(request),
                TnfsConstants.TNFS_MKDIR => _directoryHandler.HandleMkDir(request),
                TnfsConstants.TNFS_RMDIR => _directoryHandler.HandleRmDir(request),

                // File commands
                TnfsConstants.TNFS_READ => _fileHandler.HandleRead(request),
                TnfsConstants.TNFS_WRITE => _fileHandler.HandleWrite(request),
                TnfsConstants.TNFS_CLOSE => _fileHandler.HandleClose(request),
                TnfsConstants.TNFS_STAT => _fileHandler.HandleStat(request),
                TnfsConstants.TNFS_LSEEK => _fileHandler.HandleLseek(request),
                TnfsConstants.TNFS_OPEN => _fileHandler.HandleOpen(request),
                TnfsConstants.TNFS_UNLINK => _fileHandler.HandleUnlink(request),
                TnfsConstants.TNFS_RENAME => _fileHandler.HandleRename(request),

                _ => TnfsMessage.CreateResponse(request, TnfsReturnCode.ENOSYS)
            };

            // Send response via the SAME transport that received the request
            if (request.Transport != null)
            {
                await request.Transport.SendAsync(response);
            }
            else
            {
                _logger.LogWarning("Request has no transport reference, cannot send response");
            }

            // Record real traffic statistics — previously the Management API's GetStatistics
            // endpoint always returned hardcoded zeros for these fields.
            if (_statistics != null)
            {
                _statistics.RecordRequest(request.Data.Length + response.Data.Length);

                if (request.Header.Command == TnfsConstants.TNFS_OPEN &&
                    response.Header.Status == (byte)TnfsReturnCode.SUCCESS)
                {
                    _statistics.RecordFileTransfer();
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error handling message: {Message}", request);

            // Send error response via same transport
            response = TnfsMessage.CreateResponse(request, TnfsReturnCode.EIO);
            if (request.Transport != null)
            {
                await request.Transport.SendAsync(response);
            }
        }
        finally
        {
            request.Dispose();
            response?.Dispose();
        }
    }
}
