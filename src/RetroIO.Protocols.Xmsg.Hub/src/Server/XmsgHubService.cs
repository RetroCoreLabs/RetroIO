//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

using RetroIO.Telemetry;

namespace RetroIO.Protocols.Xmsg.Hub.Server
{
    /// <summary>
    /// Where the hosted hub is in its life.
    /// </summary>
    public enum XmsgHubState
    {
        /// <summary>
        /// Not running: never started, or stopped.
        /// </summary>
        Stopped = 0,

        /// <summary>
        /// Listening and repeating frames.
        /// </summary>
        Running = 1,

        /// <summary>
        /// Could not start; <see cref="XmsgHubService.FailureReason"/> says why.
        /// </summary>
        Failed = 2,
    }

    /// <summary>
    /// Runs the COSMOS Ethernet hub inside a host (RetroServer).
    /// </summary>
    /// <remarks>
    /// <para>
    /// The hub itself is <see cref="HubServer"/>, the same code the standalone xmsghub runs. This
    /// service adds what a long-running server needs: start and stop with the host, the hub's log
    /// lines kept for the admin view and passed to the host's logger, the buffer of recent frames
    /// for the frame list and pcap download, and a state that says when it could not start.
    /// </para>
    /// <para>
    /// It is a <see cref="RetroModule"/> (the common module structure, 2026-12-26): each start reads the
    /// settings at that moment, a start that fails throws after closing what it opened, and the stop closes the
    /// listeners, the capture file and the certificate. A port that cannot be bound still does NOT stop the host:
    /// RetroServer's switch catches the failed start, the other protocols keep running, and the admin UI shows why
    /// the hub is down (<see cref="State"/> is <see cref="XmsgHubState.Failed"/> with the reason). Before the module
    /// structure the service did not throw at all, because a throw then stopped the host and let one known port
    /// clash on this box - Armoury Crate taking 5010 - take TNFS and Econet down with it.
    /// </para>
    /// <para>
    /// The frame and log buffers belong to the service, not to one run of the hub, so stopping
    /// and starting it from the management API keeps what was already seen. For the same reason their sizes are
    /// those of the first settings: a ring made anew at each start would lose that history.
    /// </para>
    /// </remarks>
    public sealed class XmsgHubService : RetroModule
    {
        private readonly Func<XmsgHubOptions> _readAtStart;
        private readonly ILogger _logger;
        private XmsgHubOptions _options;
        private TaskCompletionSource<IPEndPoint> _listeningNow =
            new TaskCompletionSource<IPEndPoint>(TaskCreationOptions.RunContinuationsAsynchronously);

        private HubServer? _hub;

        // What one run holds, closed by the stop.
        private HubServer? _runHub;
        private X509Certificate2? _runCertificate;
        private CancellationTokenSource? _runStop;
        private Task _runStatus = Task.CompletedTask;

        /// <summary>
        /// Initialises the service with fixed settings.
        /// </summary>
        /// <param name="options">
        /// The hub settings.
        /// </param>
        /// <param name="loggerFactory">
        /// Where the hub's lines also go. Null discards them (they are still kept for the log view).
        /// </param>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="options"/> is null.
        /// </exception>
        public XmsgHubService(XmsgHubOptions options, ILoggerFactory? loggerFactory = null)
            : this(Fixed(options), options, loggerFactory)
        {
        }

        /// <summary>
        /// Initialises the service with settings read at each start.
        /// </summary>
        /// <param name="readAtStart">
        /// Reads the hub settings now; called once here (for the buffer sizes) and at each start.
        /// </param>
        /// <param name="loggerFactory">
        /// Where the hub's lines also go. Null discards them (they are still kept for the log view).
        /// </param>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="readAtStart"/> is null.
        /// </exception>
        public XmsgHubService(Func<XmsgHubOptions> readAtStart, ILoggerFactory? loggerFactory = null)
            : this(readAtStart ?? throw new ArgumentNullException(nameof(readAtStart)), Read(readAtStart), loggerFactory)
        {
        }

        /// <summary>
        /// Initialises the service with settings read at each start, and the buffers sized from settings given here.
        /// </summary>
        /// <param name="readAtStart">
        /// Reads the hub settings now; called at each start only, so a file that cannot be read fails that start.
        /// </param>
        /// <param name="first">
        /// The settings the frame and log buffers are sized from (they keep their size, and their contents, across
        /// restarts).
        /// </param>
        /// <param name="loggerFactory">
        /// Where the hub's lines also go. Null discards them (they are still kept for the log view).
        /// </param>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="readAtStart"/> or <paramref name="first"/> is null.
        /// </exception>
        public XmsgHubService(Func<XmsgHubOptions> readAtStart, XmsgHubOptions first, ILoggerFactory? loggerFactory)
            : base("XMSG hub", MakeTelemetry(first ?? throw new ArgumentNullException(nameof(first)), loggerFactory))
        {
            ArgumentNullException.ThrowIfNull(readAtStart);
            _readAtStart = readAtStart;
            _options = first;
            _logger = (loggerFactory ?? NullLoggerFactory.Instance).CreateLogger<XmsgHubService>();
            Frames = new HubFrameRing(Math.Max(1, first.FrameBufferSize));
            LogLines = new HubLogRing(Math.Max(1, first.LogBufferSize));

            // The shared RetroServer metrics and log (RetroIO.Telemetry). Each metric reads a counter the
            // running hub keeps; with the hub stopped they read 0.
            Telemetry.AddUpDownCounter("retroio.xmsghub.members", "{member}", "Members joined now: machines and other hubs.", () => _hub?.MemberCount ?? 0);
            Telemetry.AddUpDownCounter("retroio.xmsghub.machines", "{machine}", "Machines joined now.", () => _hub?.MachineMemberCount ?? 0);
            Telemetry.AddCounter("retroio.xmsghub.frames.received", "{frame}", "Frames received from members.", () => _hub?.FramesIn ?? 0);
            Telemetry.AddCounter("retroio.xmsghub.frames.forwarded", "{frame}", "Frames passed on to members.", () => _hub?.FramesForwarded ?? 0);
            Telemetry.AddCounter("retroio.xmsghub.frames.dropped", "{frame}", "Frames not passed on.", () => _hub?.FramesDroppedSlow ?? 0, Tag("reason", "slow_member"));
            Telemetry.AddCounter("retroio.xmsghub.frames.dropped", "{frame}", "Frames not passed on.", () => _hub?.FramesDroppedLoop ?? 0, Tag("reason", "loop"));
            Telemetry.AddCounter("retroio.xmsghub.frames.dropped", "{frame}", "Frames not passed on.", () => _hub?.FramesDroppedTtl ?? 0, Tag("reason", "hop_limit"));
            Telemetry.AddCounter("retroio.xmsghub.frames.captured", "{frame}", "Frames written to the capture file.", () => _hub?.FramesCaptured ?? 0);
        }

        /// <summary>
        /// The name of the hub in metrics and logs, and its meter name for OpenTelemetry.
        /// </summary>
        public new const string TelemetryName = "RetroIO.XmsgHub";

        /// <summary>
        /// Gets the settings of the current run, or of the last start when stopped.
        /// </summary>
        public XmsgHubOptions Options
        {
            get { return _options; }
        }

        /// <summary>
        /// Gets the recent frames the hub carried.
        /// </summary>
        public HubFrameRing Frames { get; }

        /// <summary>
        /// Gets the hub's recent log lines.
        /// </summary>
        public HubLogRing LogLines { get; }

        /// <summary>
        /// Gets where the hub is in its life, for the hub page. A failed start stays Failed after the stop that
        /// follows it, so the page still says why.
        /// </summary>
        public new XmsgHubState State { get; private set; }

        /// <summary>
        /// Gets why the hub could not start, or empty.
        /// </summary>
        public new string FailureReason { get; private set; } = string.Empty;

        /// <summary>
        /// Gets the address and port the hub listens on, or null when it is not running.
        /// </summary>
        public IPEndPoint? LocalEndPoint { get; private set; }

        /// <summary>
        /// Gets the address and port the TLS port listens on, or null when the TLS port is off or the hub is not running.
        /// </summary>
        public IPEndPoint? TlsEndPoint { get; private set; }

        /// <summary>
        /// Gets when the current run started, or null when not running.
        /// </summary>
        public DateTime? StartedUtc { get; private set; }

        /// <summary>
        /// Gets the running hub, or null when not running.
        /// </summary>
        public HubServer? Hub
        {
            get { return _hub; }
        }

        /// <summary>
        /// Completes when the hub of the current (or next) start is listening.
        /// </summary>
        /// <param name="cancellationToken">
        /// Cancels the wait.
        /// </param>
        /// <returns>
        /// The address and port it listens on.
        /// </returns>
        /// <remarks>
        /// Faults with the bind error when the hub could not start.
        /// </remarks>
        public Task<IPEndPoint> WaitUntilListeningAsync(CancellationToken cancellationToken)
        {
            return _listeningNow.Task.WaitAsync(cancellationToken);
        }

        /// <summary>
        /// Gets a snapshot of the hub's members; empty when not running.
        /// </summary>
        /// <returns>
        /// One entry per member.
        /// </returns>
        public HubMemberInfo[] GetMembers()
        {
            HubServer? hub = _hub;
            return hub == null ? Array.Empty<HubMemberInfo>() : hub.GetMembers();
        }

        /// <summary>
        /// Reads the settings now, builds the hub, opens the capture file and binds the ports. Returns once the hub
        /// listens.
        /// </summary>
        /// <param name="cancellationToken">
        /// Not used: binding does not wait.
        /// </param>
        /// <returns>
        /// A completed task.
        /// </returns>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the settings are wrong, the capture file cannot be written or a port cannot be bound; the
        /// message is the reason the hub page shows.
        /// </exception>
        protected override Task StartModuleAsync(CancellationToken cancellationToken)
        {
            // Each start needs a fresh "listening" signal; the old one has already fired.
            if (_listeningNow.Task.IsCompleted)
            {
                _listeningNow = new TaskCompletionSource<IPEndPoint>(TaskCreationOptions.RunContinuationsAsynchronously);
            }

            XmsgHubOptions options;
            try
            {
                options = Read(_readAtStart);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                throw Fail($"the settings could not be read: {ex.Message}", ex);
            }

            _options = options;
            HubServer hub;
            try
            {
                hub = CreateHub(options);
            }
            catch (Exception ex) when (ex is FormatException || ex is ArgumentException)
            {
                // CreateHub disposes a certificate it loaded before it throws.
                throw Fail($"the settings are wrong: {ex.Message}", ex);
            }

            // From here the run holds the hub (and its certificate), and the stop that follows a failure closes them.
            _runHub = hub;
            hub.FrameLog = Frames;
            hub.Log += Record;

            if (!string.IsNullOrWhiteSpace(options.CaptureFile))
            {
                // Open the capture BEFORE Start, so the very first frame of the run is in the
                // file. A capture that begins after the machines have said hello is missing the
                // part that sets up everything that follows.
                try
                {
                    hub.StartCapture(options.CaptureFile);
                    Record($"capturing every frame to {options.CaptureFile} (pcap, link type Ethernet)");
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    throw Fail($"cannot write the capture file {options.CaptureFile}: {ex.Message}", ex);
                }
            }

            try
            {
                hub.Start();
            }
            catch (SocketException ex)
            {
                string ports = options.TlsEnabled
                    ? $"{options.BindAddress}:{options.Port} or the TLS port {options.TlsBindAddress}:{options.TlsPort}"
                    : $"{options.BindAddress}:{options.Port}";
                throw Fail(
                    $"cannot listen on {ports}: {ex.Message}. "
                    + "Another program may hold the port (after a Windows reboot ASUS Armoury Crate is known to take 5010), "
                    + "or a standalone xmsghub is still running.",
                    ex);
            }

            _hub = hub;
            LocalEndPoint = new IPEndPoint(ParseBindAddress(options.BindAddress), hub.Port);
            TlsEndPoint = options.TlsEnabled ? new IPEndPoint(ParseBindAddress(options.TlsBindAddress), hub.TlsPort) : null;
            StartedUtc = DateTime.UtcNow;
            State = XmsgHubState.Running;
            FailureReason = string.Empty;
            Record($"XMSG Ethernet hub running: {hub.Description}. Machines join with: device add ETH 0 --net=tcp:HOST:{hub.Port}");
            _listeningNow.TrySetResult(LocalEndPoint);

            _runStop = new CancellationTokenSource();
            _runStatus = ReportStatusUntilStoppedAsync(hub, options, _runStop.Token);
            return Task.CompletedTask;
        }

        /// <summary>
        /// Ends the status lines, stops the hub (its listeners, members and capture file), closes the certificate and
        /// resets what one run holds. Also runs after a failed start, to close what that start had opened.
        /// </summary>
        /// <param name="cancellationToken">
        /// Not used: the stop does not wait on anything slow.
        /// </param>
        /// <returns>
        /// A task that completes when the hub has stopped.
        /// </returns>
        protected override async Task StopModuleAsync(CancellationToken cancellationToken)
        {
            CancellationTokenSource? runStop = _runStop;
            _runStop = null;
            if (runStop != null)
            {
                runStop.Cancel();
                await _runStatus.ConfigureAwait(false);
                runStop.Dispose();
            }

            _runStatus = Task.CompletedTask;

            HubServer? hub = _runHub;
            _runHub = null;
            _hub = null;
            if (hub != null)
            {
                hub.Stop();
                if (State == XmsgHubState.Running)
                {
                    Record(
                        $"stopped. in {hub.FramesIn}  forwarded {hub.FramesForwarded}  "
                        + $"dropped slow {hub.FramesDroppedSlow} / loop {hub.FramesDroppedLoop} / ttl {hub.FramesDroppedTtl}");
                }

                hub.Log -= Record;
            }

            // HubServer does not own the certificate it was given (EnableTls), so the run that loaded it closes it.
            X509Certificate2? certificate = _runCertificate;
            _runCertificate = null;
            certificate?.Dispose();

            LocalEndPoint = null;
            TlsEndPoint = null;
            StartedUtc = null;

            // A failed start stays Failed, so the hub page still says why.
            if (State == XmsgHubState.Running)
            {
                State = XmsgHubState.Stopped;
            }
        }

        /// <summary>
        /// Parses a bind address; an empty one means every address.
        /// </summary>
        /// <param name="text">
        /// The address as text.
        /// </param>
        /// <returns>
        /// The address.
        /// </returns>
        /// <exception cref="FormatException">
        /// Thrown when the text is not an IP address.
        /// </exception>
        public static IPAddress ParseBindAddress(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return IPAddress.Any;
            }

            return IPAddress.Parse(text.Trim());
        }

        /// <summary>
        /// Builds the hub from the settings. A certificate it loads is kept in the run's state so the stop closes it,
        /// and is closed here when the build fails after loading it.
        /// </summary>
        /// <param name="options">
        /// The settings of this run.
        /// </param>
        /// <returns>
        /// The hub, not yet started.
        /// </returns>
        private HubServer CreateHub(XmsgHubOptions options)
        {
            IPAddress address = ParseBindAddress(options.BindAddress);

            HubUplink? uplink = null;
            if (!string.IsNullOrWhiteSpace(options.Uplink))
            {
                string error;
                if (!HubUplink.TryParse(options.Uplink, out uplink, out error))
                {
                    throw new FormatException(error);
                }
            }

            if (!string.IsNullOrEmpty(options.UplinkLoginUser))
            {
                // Checked here, so a name or password that does not fit stops the start with a reason instead of
                // failing on every redial.
                HubLogin.Encode(options.UplinkLoginUser, options.UplinkLoginPassword ?? string.Empty);
            }

            IPAddress? tlsAddress = null;
            if (options.TlsEnabled)
            {
                tlsAddress = ParseBindAddress(options.TlsBindAddress);

                // The same rules as the XMSG node's TLS lines (RetroIO 92a62ce2): a port other computers reach takes a
                // member from another computer only after a login, so there must be users to check it against.
                if (!HubTls.IsLoopback(tlsAddress) && options.LoginCheck == null && options.LoginAnswerCheck == null)
                {
                    throw new ArgumentException(
                        $"the TLS port on {options.TlsBindAddress} needs RetroServer's users to check the login of a member "
                        + "from another computer, and there are none.");
                }

                if (string.IsNullOrWhiteSpace(options.TlsCertificatePath))
                {
                    throw new ArgumentException("the TLS port is switched on (TlsEnabled) but no certificate is set (TlsCertificatePath).");
                }
            }

            HubServer hub = uplink == null
                ? new HubServer(address, options.Port)
                : new HubServer(address, options.Port, uplink.Host, uplink.Port);
            if (uplink != null && uplink.Tls)
            {
                hub.UseTlsOnUplink(uplink.Pin, options.UplinkLoginUser, options.UplinkLoginPassword);
            }

            if (tlsAddress != null)
            {
                X509Certificate2 certificate;
                try
                {
                    certificate = HubTls.LoadCertificate(options.TlsCertificatePath!, options.TlsCertificatePassword);
                }
                catch (Exception ex) when (ex is CryptographicException || ex is IOException || ex is UnauthorizedAccessException)
                {
                    throw new ArgumentException($"the certificate '{options.TlsCertificatePath}' could not be opened: {ex.Message}", ex);
                }

                if (!certificate.HasPrivateKey)
                {
                    certificate.Dispose();
                    throw new ArgumentException($"the certificate '{options.TlsCertificatePath}' has no private key; a .pfx file with the key is needed.");
                }

                _runCertificate = certificate;
                hub.LoginAnswerCheck = options.LoginAnswerCheck;
                hub.EnableTls(tlsAddress, options.TlsPort, certificate, options.LoginCheck);
            }

            return hub;
        }

        /// <summary>
        /// Writes a status line every interval, but only when a number in it changed.
        /// </summary>
        /// <param name="hub">
        /// The running hub.
        /// </param>
        /// <param name="options">
        /// The settings of this run.
        /// </param>
        /// <param name="stoppingToken">
        /// Ends the loop.
        /// </param>
        /// <returns>
        /// Completes when stopped.
        /// </returns>
        private async Task ReportStatusUntilStoppedAsync(HubServer hub, XmsgHubOptions options, CancellationToken stoppingToken)
        {
            TimeSpan interval = TimeSpan.FromSeconds(Math.Max(1, options.StatusIntervalSeconds));
            string lastStatus = string.Empty;

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(interval, stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                string status =
                    $"members {hub.MemberCount} (machines {hub.MachineMemberCount})   "
                    + $"in {hub.FramesIn}  fwd {hub.FramesForwarded}   "
                    + $"dropped slow {hub.FramesDroppedSlow} / loop {hub.FramesDroppedLoop} / ttl {hub.FramesDroppedTtl}";

                // ONLY LOG WHEN SOMETHING MOVED - the same rule as the standalone hub. An idle
                // segment writing the same line every ten seconds buries the lines that carry news.
                if (status != lastStatus)
                {
                    Record(status);
                    lastStatus = status;
                }
            }
        }

        /// <summary>
        /// Keeps one hub line for the log view and passes it to the host's logger.
        /// </summary>
        /// <param name="message">
        /// The line.
        /// </param>
        private void Record(string message)
        {
            // LogLines stays for the hub page and its API (api/v1/xmsghub/log); Telemetry is the shared
            // log, which also writes to the logger.
            LogLines.Add(DateTime.UtcNow, message);
            Telemetry.Log(LogLevel.Information, message);
        }

        /// <summary>
        /// Marks the hub as failed to start and says why, and makes the error the start throws.
        /// </summary>
        /// <param name="reason">
        /// The reason, for the log view and the status.
        /// </param>
        /// <param name="ex">
        /// The exception behind it.
        /// </param>
        /// <returns>
        /// The error to throw; its message is the reason alone, so the switch shows the same text as the hub page.
        /// </returns>
        private InvalidOperationException Fail(string reason, Exception ex)
        {
            State = XmsgHubState.Failed;
            FailureReason = reason;
            LogLines.Add(DateTime.UtcNow, "FAILED: " + reason);
            Telemetry.Log(LogLevel.Error, ex, "failed: " + reason);
            _listeningNow.TrySetException(ex);
            return new InvalidOperationException(reason);
        }

        private static Func<XmsgHubOptions> Fixed(XmsgHubOptions options)
        {
            ArgumentNullException.ThrowIfNull(options);
            return () => options;
        }

        private static XmsgHubOptions Read(Func<XmsgHubOptions> readAtStart)
        {
            return readAtStart() ?? throw new InvalidOperationException("The XMSG hub settings could not be read.");
        }

        private static RetroTelemetry MakeTelemetry(XmsgHubOptions first, ILoggerFactory? loggerFactory)
        {
            ILogger logger = (loggerFactory ?? NullLoggerFactory.Instance).CreateLogger<XmsgHubService>();
            return new RetroTelemetry(TelemetryName, logger, Math.Max(1, first.LogBufferSize));
        }

        private static KeyValuePair<string, string> Tag(string key, string value)
        {
            return new KeyValuePair<string, string>(key, value);
        }
    }
}
