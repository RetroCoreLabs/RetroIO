//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RetroIO.Protocols.Econet.FileServer;
using RetroIO.Protocols.Econet.FileServer.Configuration;
using RetroIO.Protocols.Econet.FileServer.Handlers;
using RetroIO.Protocols.Econet.FileServer.Sessions;
using RetroIO.Protocols.Econet.Protocol;
using RetroIO.Protocols.Econet.Protocol.Aun;
using RetroIO.Protocols.Econet.Protocol.FileServer;
using RetroIO.Protocols.Econet.Server.Transport;
using RetroIO.Security.Implementation.Auditing;
using RetroIO.Security.Implementation.RateLimiting;

namespace RetroIO.Protocols.Econet.Server;

/// <summary>
/// Background service that listens for AUN datagrams and dispatches file server traffic.
/// </summary>
/// <remarks>
/// A RetroServer module (the common module structure, 2026-12-26). With <see cref="EconetFileServerParts"/> made at
/// the start, a mistake in the disc settings is a failed Econet start with the reason, and RetroServer and every
/// other module start as usual (Ronny, 2026-12-26: a disc mistake must never stop RetroServer).
/// </remarks>
public sealed class EconetFileServerService : RetroIO.Telemetry.RetroModule
{
    private readonly Func<EconetFileServerParts>? _makeParts;
    private ITransport[] _transports = Array.Empty<ITransport>();
    private FileServerCommandHandler _commandHandler = null!;
    private BulkTransferHandler _bulkHandler = null!;
    private FileServerSessionManager _sessions = null!;
    private readonly ILogger<EconetFileServerService> _logger;

    // What one run holds.
    private EconetFileServerParts? _runParts;
    private Task[] _runTasks = Array.Empty<Task>();
    private CancellationTokenSource? _runStop;
    private readonly InMemoryRateLimiter? _rateLimiter;
    private readonly SecurityEventEmitter? _securityEvents;
    private readonly IEconetStatisticsTracker? _statistics;
    private readonly AunOutboundRetryQueue _retryQueue = new();
    private readonly AunReplyRetransmitter _replyRetransmitter;

    // Per-server outbound AUN sequence for FS reply DATA. The server assigns a FRESH server sequence
    // (+= 4) to every reply — it does NOT echo the client's request seq. BeebEm ACKs
    // the reply by that server seq, which is what lets the retransmit loop terminate. See
    // AunOutboundSequence and Econet_Message_Protocol_Analysis.md §7.7.2 / §7.7.5.
    private readonly AunOutboundSequence _outboundSequence = new();

    /// <summary>
    /// Creates the service.
    /// </summary>
    /// <param name="transports">
    /// The transports that deliver AUN messages.
    /// </param>
    /// <param name="commandHandler">
    /// The handler for file server commands.
    /// </param>
    /// <param name="bulkHandler">
    /// The handler for bulk data transfers.
    /// </param>
    /// <param name="sessions">
    /// The session manager.
    /// </param>
    /// <param name="logger">
    /// The logger.
    /// </param>
    /// <param name="rateLimiter">
    /// The rate limiter, or null for none.
    /// </param>
    /// <param name="securityEvents">
    /// The security event emitter, or null for none.
    /// </param>
    /// <param name="statistics">
    /// The statistics tracker, or null for none.
    /// </param>
    /// <param name="configuration">
    /// The configuration that supplies the reply retransmit settings, or null to use an interval of 1000 ms and 5 transmissions.
    /// </param>
    public EconetFileServerService(
        ITransport[] transports,
        FileServerCommandHandler commandHandler,
        BulkTransferHandler bulkHandler,
        FileServerSessionManager sessions,
        ILogger<EconetFileServerService> logger,
        InMemoryRateLimiter? rateLimiter = null,
        SecurityEventEmitter? securityEvents = null,
        IEconetStatisticsTracker? statistics = null,
        FileServerConfiguration? configuration = null)
        : this(logger, rateLimiter, securityEvents, statistics, configuration, null)
    {
        _transports = transports;
        _commandHandler = commandHandler;
        _bulkHandler = bulkHandler;
        _sessions = sessions;
    }

    /// <summary>
    /// Creates the service with the file server made at each start, so a mistake in the disc settings is a failed
    /// start with its reason instead of an error that stops RetroServer.
    /// </summary>
    /// <param name="makeParts">
    /// Makes (or finds) the file server's parts at the start; an error it throws fails the start with its message.
    /// </param>
    /// <param name="logger">
    /// The logger.
    /// </param>
    /// <param name="rateLimiter">
    /// The rate limiter, or null for none.
    /// </param>
    /// <param name="securityEvents">
    /// The security event emitter, or null for none.
    /// </param>
    /// <param name="statistics">
    /// The statistics tracker, or null for none; its telemetry, when it is an <see cref="EconetServerStatistics"/>,
    /// is the module's telemetry.
    /// </param>
    /// <param name="configuration">
    /// The configuration that supplies the reply retransmit settings, or null to use an interval of 1000 ms and 5 transmissions.
    /// </param>
    public EconetFileServerService(
        Func<EconetFileServerParts> makeParts,
        ILogger<EconetFileServerService> logger,
        InMemoryRateLimiter? rateLimiter = null,
        SecurityEventEmitter? securityEvents = null,
        IEconetStatisticsTracker? statistics = null,
        FileServerConfiguration? configuration = null)
        : this(logger, rateLimiter, securityEvents, statistics, configuration, makeParts ?? throw new ArgumentNullException(nameof(makeParts)))
    {
    }

    /// <summary>
    /// Gets or sets where the parts of the running file server are published for the management API, or null.
    /// </summary>
    public EconetFileServerRun? Run { get; set; }

    private EconetFileServerService(
        ILogger<EconetFileServerService> logger,
        InMemoryRateLimiter? rateLimiter,
        SecurityEventEmitter? securityEvents,
        IEconetStatisticsTracker? statistics,
        FileServerConfiguration? configuration,
        Func<EconetFileServerParts>? makeParts)
        : base("Econet", (statistics as EconetServerStatistics)?.Telemetry ?? new RetroIO.Telemetry.RetroTelemetry(EconetServerStatistics.TelemetryName))
    {
        _makeParts = makeParts;
        _logger = logger;
        _rateLimiter = rateLimiter;
        _securityEvents = securityEvents;
        _statistics = statistics;
        _replyRetransmitter = new AunReplyRetransmitter(
            configuration?.AunRetransmitIntervalMs ?? 1000,
            configuration?.AunMaxTransmits ?? 5);
    }

    /// <summary>
    /// Makes the file server's parts when a maker was given (the disc check and layout), registers the message
    /// handler on every transport and starts them. Returns once every transport has bound its port.
    /// </summary>
    /// <param name="cancellationToken">
    /// Stops the start.
    /// </param>
    /// <returns>
    /// A task that completes when every transport listens.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when no transport is configured, or when the disc settings are wrong (the message says how).
    /// </exception>
    protected override Task StartModuleAsync(CancellationToken cancellationToken)
    {
        if (_makeParts != null)
        {
            // The disc settings are checked and the discs laid out here; a mistake fails this start, with its reason,
            // and nothing else.
            EconetFileServerParts parts = _makeParts();
            _runParts = parts;
            _transports = parts.Transports;
            _commandHandler = parts.CommandHandler;
            _bulkHandler = parts.BulkHandler;
            _sessions = parts.Sessions;
        }

        _logger.LogInformation("Econet file server starting with {Count} transport(s)...", _transports.Length);

        if (_transports.Length == 0)
        {
            // It used to log this and end its run at once, so the switch showed Econet running while nothing listened.
            throw new InvalidOperationException("Econet has no transport switched on (EnableUdp is off).");
        }

        for (int i = 0; i < _transports.Length; i++)
        {
            ITransport transport = _transports[i];
            transport.OnMessageReceived += OnMessageReceived;
            _logger.LogInformation("  - {Type} transport registered", transport.TransportType);
        }

        // Each transport binds before its first wait, so a port that cannot be bound is a task that has already
        // failed when RunAsync returns; the base then stops this run and marks the module failed with that reason.
        _runStop = new CancellationTokenSource();
        Task[] transportTasks = new Task[_transports.Length];
        _runTasks = transportTasks;
        for (int i = 0; i < _transports.Length; i++)
            transportTasks[i] = _transports[i].RunAsync(_runStop.Token);

        for (int i = 0; i < transportTasks.Length; i++)
        {
            if (transportTasks[i].IsFaulted)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(transportTasks[i].Exception!.InnerException!).Throw();
        }

        for (int i = 0; i < transportTasks.Length; i++)
        {
            transportTasks[i].ContinueWith(
                ended =>
                {
                    if (ended.IsFaulted && ended.Exception != null)
                    {
                        _logger.LogError(ended.Exception, "Econet file server stopped with an error");
                        ReportRunFailed(ended.Exception);
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        // The management API now sees this run's parts.
        if (_runParts != null)
            Run?.Set(_runParts);

        return Task.CompletedTask;
    }

    /// <summary>
    /// Stops every transport and waits for them, and unhooks the message handler.
    /// </summary>
    /// <param name="cancellationToken">
    /// Not used: the transports end as soon as they are told to stop.
    /// </param>
    /// <returns>
    /// A task that completes when the transports have ended.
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
                // A normal stop. See the matching note in TnfsServerService: rethrowing would fault
                // the BackgroundService and take the whole host down, including the management API.
            }
            catch (Exception ex)
            {
                // Already reported as the start's or the run's failure; the stop goes on.
                _logger.LogError(ex, "Econet file server stopped with an error");
            }
        }

        // Unhooked again, so a stop and a new start (the admin tool switching Econet off and on) hooks the handler
        // once, not once per start: hooked twice, every request was handled and answered twice.
        for (int i = 0; i < _transports.Length; i++)
            _transports[i].OnMessageReceived -= OnMessageReceived;

        runStop?.Dispose();

        // A run made at its start is let go whole: the API no longer sees it, and what it opened (the discs' storages,
        // its transports) is closed, so the next start reads the settings and opens them again.
        EconetFileServerParts? parts = _runParts;
        _runParts = null;
        if (parts != null)
        {
            Run?.Set(null);
            parts.Release?.Dispose();
            _transports = Array.Empty<ITransport>();
        }

        _logger.LogInformation("Econet file server stopped");
    }

    private async ValueTask OnMessageReceived(EconetMessage request)
    {
        try
        {
            EconetServerJsonLog.WriteInboundAun(request);

            if (ShouldAutoAck(request))
                await SendInboundAckAsync(request);

            string clientIp = request.ClientAddress?.ToString() ?? "UNKNOWN";
            FileServerSession? session = _sessions.GetSession(request.ClientNet, request.ClientStation);
            Guid userId = session?.RetroUserId ?? Guid.Empty;
            bool isAdmin = session?.IsAdmin ?? false;
            int bytesToTransfer = request.Payload.Length + 1024;

            if (_rateLimiter != null)
            {
                RateLimitResult rateLimitResult = await _rateLimiter.CheckRateLimitAsync(
                    userId, clientIp, bytesToTransfer, isAdmin, CancellationToken.None);

                if (!rateLimitResult.IsAllowed)
                {
                    _logger.LogWarning("Econet rate limit exceeded for {IP} (User: {UserId}): {Reason}",
                        clientIp, userId, rateLimitResult.DenialReason);

                    if (_securityEvents != null)
                    {
                        await _securityEvents.EmitAsync(new SecurityAuditEntry
                        {
                            EventType = SecurityEventType.RateLimitExceeded,
                            Severity = AuditSeverity.Warning,
                            PrincipalId = userId,
                            PrincipalName = session?.Username ?? "UNKNOWN",
                            IpAddress = clientIp,
                            Operation = "Econet AUN",
                            AccessGranted = false,
                            DenialReason = rateLimitResult.DenialReason,
                            Message = $"Econet rate limit exceeded: {rateLimitResult.DenialReason}"
                        });
                    }

                    return;
                }
            }

            EconetMessage? response = null;
            bool trackReplyForRetransmit = false;
            // True only when the transport really took the reply. A reply queued for retry is not counted as sent.
            bool replySent = false;

            if (request.PacketType == AunPacketType.Ack)
            {
                _replyRetransmitter.Acknowledge(request.ClientNet, request.ClientStation, request.Sequence);
                response = _bulkHandler.HandleAck(request);
            }
            else if (request.PacketType == AunPacketType.Nak)
                _bulkHandler.HandleNak(request);
            else if (request.PacketType == AunPacketType.Immediate)
                response = HandleImmediate(request);
            else if (request.PacketType == AunPacketType.Unicast || request.PacketType == AunPacketType.Broadcast)
            {
                if (request.EconetPort == EconetPorts.FileServer)
                {
                    response = _commandHandler.Handle(request);
                    trackReplyForRetransmit = request.PacketType == AunPacketType.Unicast;
                }
                else
                    response = _bulkHandler.HandleData(request);
            }

            EconetMessage? followUp = response?.FollowUp;
            if (response?.Transport != null)
            {
                // FS reply DATA gets a FRESH server sequence (+= 4) — NOT the client's
                // request seq. BeebEm ACKs a server-originated reply by
                // quoting the reply's server seq, and the server matches that ACK to stop retransmitting.
                // Echoing the request seq (the old behaviour) is why an
                // earlier trace saw "reply not acknowledged" — BeebEm did not treat the echoed-seq reply as
                // a new server transaction to ACK. Independent confirmation: RISC OS PRM Vol 5a Ch.122 and
                // BeebWiki "Econet over IP" (seq += 4 per transaction; ACK/NAK quote the seq). See
                // Econet_Message_Protocol_Analysis.md §7.7.2 / §7.7.5. Only the tracked FS command replies
                // (unicast on port 0x99) get a fresh seq; bulk transfers manage their own sequencing.
                if (trackReplyForRetransmit)
                    response = response.WithSequence(_outboundSequence.Next());

                try
                {
                    EconetServerJsonLog.WriteOutboundAun(response);
                    await response.Transport!.SendAsync(response);
                    replySent = true;

                    // Retransmit the reply (≤ AunMaxTransmits, ~AunRetransmitIntervalMs apart) until the
                    // client ACKs it by the server seq, then Acknowledge() cancels it (see the Ack branch
                    // above).
                    if (trackReplyForRetransmit)
                        _replyRetransmitter.Track(response);
                }
                catch (Exception sendEx)
                {
                    _logger.LogWarning(sendEx, "Outbound AUN send failed; queued for retry");
                    _statistics?.RecordError();
                    _retryQueue.Enqueue(response);
                }

                // A second reply goes out straight after the first, with its own server sequence
                // and its own retransmission.
                if (followUp?.Transport != null)
                {
                    if (trackReplyForRetransmit)
                        followUp = followUp.WithSequence(_outboundSequence.Next());

                    try
                    {
                        EconetServerJsonLog.WriteOutboundAun(followUp);
                        await followUp.Transport!.SendAsync(followUp);
                        if (trackReplyForRetransmit)
                            _replyRetransmitter.Track(followUp);
                    }
                    catch (Exception sendEx)
                    {
                        _logger.LogWarning(sendEx, "Outbound AUN send failed; queued for retry");
                        _statistics?.RecordError();
                        _retryQueue.Enqueue(followUp);
                    }
                }
            }

            await _retryQueue.FlushAsync(CancellationToken.None);

            RecordStatistics(request, replySent ? response : null);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to handle Econet message from {Client}", request.ClientAddress);
            _statistics?.RecordError();
        }
    }

    private void RecordStatistics(EconetMessage request, EconetMessage? response)
    {
        if (_statistics == null)
            return;

        if (request.PacketType == AunPacketType.Ack)
            return;

        // response is null when no reply was sent, so bytesSent is only ever bytes the transport took.
        int bytesReceived = request.Payload.Length;
        int bytesSent = response != null ? response.Payload.Length : 0;

        bool isFileOperation = IsFileOperation(request);
        _statistics.RecordRequest(bytesReceived, bytesSent, isFileOperation);
    }

    private static bool IsFileOperation(EconetMessage request)
    {
        if (request.EconetPort != EconetPorts.FileServer)
            return true;

        if (request.Payload.Length < 2)
            return false;

        byte opcode = request.Payload[1];
        return opcode is FileServerOpcodes.Save
            or FileServerOpcodes.Load
            or FileServerOpcodes.LoadAs
            or FileServerOpcodes.Open
            or FileServerOpcodes.Delete
            or FileServerOpcodes.CreateDir
            or FileServerOpcodes.CreateFile;
    }

    private static bool ShouldAutoAck(EconetMessage request)
    {
        if (request.Transport == null)
            return false;

        if (!request.Transport.Capabilities.AutoAckInboundData)
            return false;

        return request.PacketType == AunPacketType.Unicast
            || request.PacketType == AunPacketType.Broadcast;
    }

    private static async ValueTask SendInboundAckAsync(EconetMessage request)
    {
        EconetMessage ack = new EconetMessage
        {
            PacketType = AunPacketType.Ack,
            EconetPort = request.EconetPort,
            Control = request.Control,
            Sequence = request.Sequence,
            Payload = Array.Empty<byte>(),
            ClientAddress = request.ClientAddress,
            ClientPort = request.ClientPort,
            ClientNet = request.ClientNet,
            ClientStation = request.ClientStation,
            Transport = request.Transport,
        };

        await request.Transport!.SendAsync(ack);
    }

    private static EconetMessage HandleImmediate(EconetMessage request)
    {
        return new EconetMessage
        {
            PacketType = AunPacketType.ImmediateReply,
            EconetPort = request.EconetPort,
            Control = request.Control,
            Sequence = request.Sequence,
            Payload = request.Payload,
            ClientAddress = request.ClientAddress,
            ClientPort = request.ClientPort,
            ClientNet = request.ClientNet,
            ClientStation = request.ClientStation,
            Transport = request.Transport,
        };
    }
}
