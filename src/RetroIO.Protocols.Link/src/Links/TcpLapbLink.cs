//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using Microsoft.Extensions.Logging;
using RetroIO.Protocols.Link.Lapb;
using RetroIO.Protocols.Link.Lines;
using RetroIO.Protocols.Link.Models;

namespace RetroIO.Protocols.Link
{
    /// <summary>
    /// TCP-LAPB link with HDLC byte-stuffing over TCP.
    /// Implements both ILink and ILapbCapable interfaces.
    /// Each TcpLapbLink has its own independent LAPB state machine.
    /// </summary>
    /// <remarks>
    /// The framing and LAPB are one <see cref="HdlcLapbLine"/>, the same line the runtime's serial transport and the
    /// switch's HDLC ports use (decided 2026-12-03 for serial and TCP; see the RetroIO.Protocols.Link README, "X.25 on a serial line"). This class only runs the TCP
    /// connection, listening or dialling, and gives the line the bytes. It escapes every control octet as well as the
    /// flag and the escape, as it always did, and it sets the link up only when <see cref="Connect"/> is called.
    /// </remarks>
    public class TcpLapbLink : ILink, ILapbCapable, IDisposable
    {
        private readonly ILogger _logger;
        private readonly TcpLapbLinkConfig _config;
        private readonly HdlcLapbLine _line;
        private readonly Timer _ticker;

        // Frames the line dropped for a bad FCS that are already in _statistics.Errors.
        private long _fcsErrorsCounted;

        private TcpListener? _listener;
        private TcpClient? _tcpClient;
        private NetworkStream? _networkStream;
        private Thread? _receiveThread;
        private Timer? _reconnectTimer;
        private volatile bool _stopping = false;

        private LinkStatus _status = LinkStatus.Stopped;
        private readonly LinkStatistics _statistics;
        private readonly object _lock = new object();
        private bool _disposed = false;

        // Receive buffer
        private readonly byte[] _receiveBuffer = new byte[4096];

        /// <summary>
        /// How often the line's LAPB timers are given the time, in milliseconds (the LAPB station this link used before
        /// ticked as often).
        /// </summary>
        private const int TickIntervalMs = 100;

        /// <summary>
        /// Create a new TCP-LAPB link
        /// </summary>
        public TcpLapbLink(ILogger logger, TcpLapbLinkConfig config)
        {
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _config = config ?? throw new ArgumentNullException(nameof(config));

            if (string.IsNullOrWhiteSpace(config.Name))
                throw new ArgumentException("Link name is required", nameof(config));

            // The line: framing, FCS and LAPB. It does not start the link by itself; Connect does.
            HdlcLapbLineOptions lineOptions = new HdlcLapbLineOptions(
                config.IsPrimary ? HdlcLapbLineRole.Dte : HdlcLapbLineRole.Dce,
                initiateLinkSetup: false)
            {
                EscapeControlOctets = true,
                T1Ms = config.T1TimeoutMs,
                T2Ms = config.T2TimeoutMs,

                // Zero meant "no idle timer" to the LAPB station this link used before.
                T3Ms = config.T3TimeoutMs > 0 ? config.T3TimeoutMs : int.MaxValue,
                N2 = config.MaxRetries,
                WindowSize = config.WindowSize,
                ReestablishOnLinkFailure = true,
            };
            _line = new HdlcLapbLine(logger, config.Name, lineOptions, WriteToTcp);
            _line.FrameTransmitted += OnLineFrameTransmitted;
            _line.FrameReceived += OnLineFrameReceived;
            _line.PacketReceived += OnLinePacketReceived;
            _line.LapbStateChanged += OnLineLapbStateChanged;

            // The line's T1, T2 and T3 run on the time it is given; this gives it the time.
            _ticker = new Timer(OnTick, null, TickIntervalMs, TickIntervalMs);

            _statistics = new LinkStatistics
            {
                LinkName = config.Name,
                LinkType = LinkType.TcpLapb,
                CurrentStatus = LinkStatus.Stopped
            };

            _logger.LogInformation("TcpLapbLink[{Name}]: Created ({Mode} {Address}:{Port})",
                config.Name, config.Mode, config.RemoteAddress, config.Port);
        }

        #region ILink Implementation

        /// <summary>
        /// Gets the unique name of this link, taken from the configuration.
        /// </summary>
        public string Name => _config.Name;
        /// <summary>
        /// Gets the type of this link, which is always <see cref="LinkType.TcpLapb"/>.
        /// </summary>
        public LinkType Type => LinkType.TcpLapb;
        /// <summary>
        /// Gets the current operational status of the link.
        /// </summary>
        public LinkStatus Status => _status;
        /// <summary>
        /// Gets the remote machine ID used for routing, taken from the configuration.
        /// </summary>
        public string RemoteMachineId => _config.RemoteMachineId;
        /// <summary>
        /// Gets the protocol mode configuration for this link, taken from the configuration.
        /// </summary>
        public ProtocolModeConfig ProtocolMode => _config.ProtocolMode;

        /// <summary>
        /// Starts the link in server or client mode, as configured.
        /// </summary>
        /// <remarks>
        /// Only works from the Stopped status. What happens:
        ///  - Server mode starts listening on the configured port on all addresses, accepts
        ///    connections on a background thread, and sets the status to Active at once.
        ///  - Client mode connects on a background thread and sets the status to Active when connected.
        /// It does not connect LAPB; call <see cref="Connect"/> for that.
        /// </remarks>
        /// <returns>
        /// <c>true</c> if the listener or the client thread was started; <c>false</c> if the link was
        /// not stopped (a warning is logged) or starting failed (the error is logged and the status
        /// is set to Error).
        /// </returns>
        public bool Start()
        {
            lock (_lock)
            {
                if (_status != LinkStatus.Stopped)
                {
                    _logger.LogWarning("TcpLapbLink[{Name}]: Cannot start - status is {Status}",
                        _config.Name, _status);
                    return false;
                }

                _stopping = false;

                try
                {
                    SetStatus(LinkStatus.Starting, "Initializing TCP connection");

                    if (_config.Mode == TcpMode.Server)
                    {
                        StartServer();
                    }
                    else
                    {
                        StartClient();
                    }

                    return true;
                }
                catch (Exception ex)
                {
                    SetStatus(LinkStatus.Error, $"Failed to start: {ex.Message}");
                    _logger.LogError(ex, "TcpLapbLink[{Name}]: Failed to start", _config.Name);
                    return false;
                }
            }
        }

        /// <summary>
        /// Stops the link and closes the TCP connection and listener.
        /// </summary>
        /// <remarks>
        /// Does nothing if the link is already Stopped or Stopping. Otherwise stops the reconnect
        /// timer, sends a LAPB disconnect if LAPB is in data transfer, closes the connection and the
        /// listener, waits up to 1 second for the receive thread, resets LAPB and the HDLC framer, and
        /// sets the status to Stopped. An exception on the way is logged and sets the status to Error;
        /// it is not thrown on.
        /// </remarks>
        public void Stop()
        {
            lock (_lock)
            {
                if (_status == LinkStatus.Stopped || _status == LinkStatus.Stopping)
                    return;

                _stopping = true;

                try
                {
                    SetStatus(LinkStatus.Stopping, "Closing TCP connection");

                    // Stop reconnect timer
                    _reconnectTimer?.Dispose();
                    _reconnectTimer = null;

                    // Disconnect LAPB if connected
                    if (_line.State == LapbState.DataTransfer)
                    {
                        _line.Disconnect();
                    }

                    // Close TCP
                    CloseConnection();

                    // Stop listener
                    _listener?.Stop();
                    _listener = null;

                    // Wait for receive thread
                    if (_receiveThread != null && _receiveThread.IsAlive)
                    {
                        _receiveThread.Join(1000);
                    }
                    _receiveThread = null;

                    // Reset LAPB and the framing
                    _line.Reset();

                    SetStatus(LinkStatus.Stopped, "TCP connection closed");

                    _logger.LogInformation("TcpLapbLink[{Name}]: Stopped", _config.Name);
                }
                catch (Exception ex)
                {
                    SetStatus(LinkStatus.Error, $"Error stopping: {ex.Message}");
                    _logger.LogError(ex, "TcpLapbLink[{Name}]: Error stopping", _config.Name);
                }
            }
        }

        /// <summary>
        /// Sends one opaque payload over this link as a LAPB I-frame.
        /// </summary>
        /// <remarks>
        /// The link does not classify the payload as X.25 or SINTRAN; that happens above the link.
        /// </remarks>
        /// <param name="payload">
        /// The payload bytes to send.
        /// </param>
        /// <returns>
        /// <c>false</c> with a logged warning when the link is not Active or LAPB is not in data
        /// transfer; otherwise whether the line took the packet.
        /// </returns>
        public bool SendData(ReadOnlySpan<byte> payload)
        {
            if (_status != LinkStatus.Active)
            {
                _logger.LogWarning("TcpLapbLink[{Name}]: Cannot send - not active", _config.Name);
                return false;
            }

            if (_line.State != LapbState.DataTransfer)
            {
                _logger.LogWarning("TcpLapbLink[{Name}]: Cannot send - LAPB not connected", _config.Name);
                return false;
            }

            // Send via LAPB I-frame; the payload is opaque (X.25 or SINTRAN decided above the link)
            return _line.SendPacket(payload.ToArray());
        }

        /// <summary>
        /// Gets the link statistics, with the current status copied in first.
        /// </summary>
        /// <returns>
        /// The live statistics object this link updates, not a copy.
        /// </returns>
        public LinkStatistics GetStatistics()
        {
            // A frame with a bad FCS is dropped by the line and counted there; it counts as an error here, as it did
            // when this link ran its own framer.
            long fcsErrors = _line.HdlcStatistics.FcsErrors;
            _statistics.Errors += fcsErrors - _fcsErrorsCounted;
            _fcsErrorsCounted = fcsErrors;
            _statistics.CurrentStatus = _status;
            return _statistics;
        }

        /// <summary>
        /// Sets the byte, frame and error counters of this link, and of its line, back to zero.
        /// </summary>
        public void ResetStatistics()
        {
            _statistics.ResetCounters();
            _line.ResetStatistics();
            _fcsErrorsCounted = 0;
        }

        /// <summary>
        /// Raised when LAPB delivers an I-frame payload on this link.
        /// </summary>
        /// <remarks>
        /// The payload is passed up opaque; protocol classification happens above the link.
        /// </remarks>
        public event LinkPayloadReceived? PayloadReceived;
        /// <summary>
        /// Raised when the link's operational status changes.
        /// </summary>
        /// <remarks>
        /// The event is raised only on a real transition. Setting the status the link already has
        /// does not raise it.
        /// </remarks>
        public event LinkStatusChanged? StatusChanged;

        #endregion

        #region ILapbCapable Implementation

        /// <summary>
        /// Gets the current state of this link's LAPB line.
        /// </summary>
        public LapbState LapbState => _line.State;

        /// <summary>
        /// Gets the current LAPB sequence variables.
        /// </summary>
        /// <returns>
        /// V(S), V(R) and V(A) from the LAPB line.
        /// </returns>
        public (byte VS, byte VR, byte VA) GetSequenceNumbers()
        {
            LapbStatistics s = _line.GetStatistics();
            return (s.VS, s.VR, s.VA);
        }

        /// <summary>
        /// Starts LAPB link set-up (sends SABM).
        /// </summary>
        /// <remarks>
        /// Does nothing except log a warning when the link is not Active.
        /// </remarks>
        public void Connect()
        {
            if (_status != LinkStatus.Active)
            {
                _logger.LogWarning("TcpLapbLink[{Name}]: Cannot connect LAPB - link not active", _config.Name);
                return;
            }

            _line.Connect();
        }

        /// <summary>
        /// Starts LAPB link tear-down (sends DISC).
        /// </summary>
        public void Disconnect()
        {
            _line.Disconnect();
        }

        /// <summary>
        /// Gets the LAPB line's counters and sequence variables.
        /// </summary>
        /// <returns>
        /// The LAPB statistics from the line.
        /// </returns>
        public LapbStatistics GetLapbStatistics()
        {
            return _line.GetStatistics();
        }

        /// <summary>
        /// Raised when the LAPB line's state changes.
        /// </summary>
        public event EventHandler<LapbStateChangedEventArgs>? LapbStateChanged;

        /// <summary>
        /// Hands a raw frame to the LAPB line as if it had been received (for testing or simulation).
        /// </summary>
        /// <param name="frameData">
        /// Frame data (address, control and information fields).
        /// </param>
        /// <param name="length">
        /// Number of valid bytes in <paramref name="frameData"/>.
        /// </param>
        public void InjectFrame(byte[] frameData, int length)
        {
            _line.InjectFrame(frameData, length);
        }

        /// <summary>
        /// Sends a raw LAPB frame as given, without the LAPB state machine seeing it.
        /// </summary>
        /// <param name="frame">
        /// The frame to send.
        /// </param>
        /// <param name="length">
        /// Number of valid bytes in <paramref name="frame"/>.
        /// </param>
        public void SendFrame(byte[] frame, int length)
        {
            _line.SendFrame(frame, length);
        }

        /// <summary>
        /// Raised for every frame the line took off the wire with a good FCS and address, or was injected.
        /// </summary>
        public event EventHandler<LapbFrameEventArgs>? FrameReceived;
        /// <summary>
        /// Raised for every frame the line puts on the wire, before framing.
        /// </summary>
        public event EventHandler<LapbFrameEventArgs>? FrameTransmitted;

        #endregion

        #region Server Mode

        /// <summary>
        /// Gets the TCP port a server-mode link is listening on, or 0 before it has started. With
        /// <c>Port = 0</c> in the configuration the system picks a free port and this says which one.
        /// </summary>
        public int BoundPort => _listener?.LocalEndpoint is IPEndPoint ep ? ep.Port : 0;

        private void StartServer()
        {
            var endpoint = new IPEndPoint(IPAddress.Any, _config.Port);
            _listener = new TcpListener(endpoint);
            _listener.Start();

            _logger.LogInformation("TcpLapbLink[{Name}]: Listening on port {Port}",
                _config.Name, _config.Port);

            // Wait for connection in background
            _receiveThread = new Thread(ServerAcceptLoop)
            {
                Name = $"TcpLapbLink-{_config.Name}-Accept",
                IsBackground = true
            };
            _receiveThread.Start();

            SetStatus(LinkStatus.Active, "Listening for connection");
        }

        private void ServerAcceptLoop()
        {
            while (!_stopping && _listener != null)
            {
                try
                {
                    // Check if listener has pending connection
                    if (_listener.Pending())
                    {
                        var client = _listener.AcceptTcpClient();
                        HandleNewConnection(client);
                    }
                    else
                    {
                        Thread.Sleep(100);
                    }
                }
                catch (SocketException) when (_stopping)
                {
                    // Expected during shutdown
                    break;
                }
                catch (Exception ex)
                {
                    if (!_stopping)
                    {
                        _logger.LogError(ex, "TcpLapbLink[{Name}]: Accept error", _config.Name);
                    }
                }
            }
        }

        private void HandleNewConnection(TcpClient client)
        {
            lock (_lock)
            {
                // Close existing connection if any
                CloseConnection();

                _tcpClient = client;
                _tcpClient.NoDelay = true;
                _networkStream = _tcpClient.GetStream();

                var remoteEndPoint = (IPEndPoint?)_tcpClient.Client.RemoteEndPoint;
                _statistics.StartTime = DateTime.UtcNow;

                _logger.LogInformation("TcpLapbLink[{Name}]: Client connected from {Address}:{Port}",
                    _config.Name, remoteEndPoint?.Address, remoteEndPoint?.Port);

                // Start receive thread for this connection
                NetworkStream stream = _networkStream!;
                var receiveThread = new Thread(() => ServerReceive(stream))
                {
                    Name = $"TcpLapbLink-{_config.Name}-Receive",
                    IsBackground = true
                };
                receiveThread.Start();
            }
        }

        /// <summary>
        /// Reads one accepted connection until it ends, then treats the end as a hang-up.
        /// </summary>
        /// <remarks>
        /// When the far end closes or resets the TCP connection (its machine was shut down, its line
        /// went away), LAPB is dropped to disconnected at once, as a real line does when carrier goes,
        /// and the link goes on listening for the next connection. A connection that was already
        /// replaced by a newer one does not touch the newer one's LAPB.
        /// </remarks>
        /// <param name="stream">
        /// The stream of the connection this thread reads.
        /// </param>
        private void ServerReceive(NetworkStream stream)
        {
            string reason = ReceiveLoop(stream);

            lock (_lock)
            {
                if (_stopping || !ReferenceEquals(_networkStream, stream))
                {
                    return;
                }

                _logger.LogInformation("TcpLapbLink[{Name}]: Peer hung up ({Reason}); LAPB down, listening again",
                    _config.Name, reason);
                CloseConnection();
                _line.Reset();
            }
        }

        #endregion

        #region Client Mode

        private void StartClient()
        {
            _statistics.StartTime = DateTime.UtcNow;

            // Connect in background
            _receiveThread = new Thread(ClientConnectAndReceive)
            {
                Name = $"TcpLapbLink-{_config.Name}-Client",
                IsBackground = true
            };
            _receiveThread.Start();
        }

        private void ClientConnectAndReceive()
        {
            while (!_stopping)
            {
                try
                {
                    SetStatus(LinkStatus.Starting, "Connecting...");

                    _tcpClient = new TcpClient();
                    _tcpClient.NoDelay = true;

                    // Connect with timeout
                    var connectTask = _tcpClient.ConnectAsync(_config.RemoteAddress, _config.Port);
                    bool connected = connectTask.Wait(_config.ConnectTimeoutMs);

                    if (!connected || !_tcpClient.Connected)
                    {
                        throw new SocketException((int)SocketError.TimedOut);
                    }

                    _networkStream = _tcpClient.GetStream();

                    _logger.LogInformation("TcpLapbLink[{Name}]: Connected to {Address}:{Port}",
                        _config.Name, _config.RemoteAddress, _config.Port);

                    SetStatus(LinkStatus.Active, "Connected");

                    // Enter receive loop
                    string reason = ReceiveLoop(_networkStream!);
                    _logger.LogInformation("TcpLapbLink[{Name}]: Connection ended ({Reason})", _config.Name, reason);

                    // If we get here, connection was closed
                    if (!_stopping)
                    {
                        HandleDisconnection();
                    }
                }
                catch (Exception ex) when (!_stopping)
                {
                    _logger.LogWarning("TcpLapbLink[{Name}]: Connection failed: {Error}",
                        _config.Name, ex.Message);

                    SetStatus(LinkStatus.Error, $"Connection failed: {ex.Message}");
                    _statistics.Errors++;

                    // Wait before reconnect
                    if (_config.ReconnectDelayMs > 0 && !_stopping)
                    {
                        _logger.LogInformation("TcpLapbLink[{Name}]: Reconnecting in {Delay}ms...",
                            _config.Name, _config.ReconnectDelayMs);
                        Thread.Sleep(_config.ReconnectDelayMs);
                    }
                    else if (_config.ReconnectDelayMs <= 0)
                    {
                        // No auto-reconnect
                        break;
                    }
                }
                catch (Exception)
                {
                    // Stop() closed the socket under a connect or a read in progress, and that call
                    // threw. The link is being stopped, so the thread simply ends. Without this the
                    // exception left the thread unhandled and took the whole process down: found
                    // 2026-11-16 when the test host crashed in TcpLapbLink_ClientServerLoopback_Connects
                    // ("The I/O operation has been aborted", from connectTask.Wait).
                    break;
                }
            }
        }

        private void HandleDisconnection()
        {
            lock (_lock)
            {
                CloseConnection();
                _line.Reset();

                if (_config.ReconnectDelayMs > 0)
                {
                    SetStatus(LinkStatus.Error, "Disconnected - will reconnect");
                }
                else
                {
                    SetStatus(LinkStatus.Error, "Disconnected");
                }
            }
        }

        #endregion

        #region Receive Loop

        /// <summary>
        /// Reads <paramref name="stream"/> and feeds the line until the connection ends.
        /// </summary>
        /// <remarks>
        /// The read blocks. A clean close by the far end returns 0 bytes, a reset throws, and
        /// <see cref="Stop"/> closing the stream throws too; each ends the loop. Until 2026-12-23 the
        /// loop read only when DataAvailable was true, which a closed or reset socket never makes true,
        /// so a hang-up was never seen and LAPB stayed up with nobody at the other end.
        /// </remarks>
        /// <param name="stream">
        /// The connection's stream.
        /// </param>
        /// <returns>
        /// Why the loop ended, for the log.
        /// </returns>
        private string ReceiveLoop(NetworkStream stream)
        {
            while (!_stopping)
            {
                try
                {
                    int bytesRead = stream.Read(_receiveBuffer, 0, _receiveBuffer.Length);
                    if (bytesRead <= 0)
                    {
                        return "remote closed the connection";
                    }

                    _statistics.BytesReceived += bytesRead;
                    _line.Feed(_receiveBuffer, bytesRead);
                }
                catch (Exception ex)
                {
                    if (!_stopping)
                    {
                        _logger.LogWarning("TcpLapbLink[{Name}]: Receive error: {Error}", _config.Name, ex.Message);
                        _statistics.Errors++;
                    }
                    return "read error: " + ex.Message;
                }
            }

            return "stopped";
        }

        private void CloseConnection()
        {
            try
            {
                _networkStream?.Close();
                _tcpClient?.Close();
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "TcpLapbLink[{Name}]: Error closing connection", _config.Name);
            }
            finally
            {
                _networkStream = null;
                _tcpClient = null;
            }
        }

        #endregion

        #region Line Events

        private bool WriteToTcp(byte[] stuffedData)
        {
            NetworkStream? stream = _networkStream;
            TcpClient? client = _tcpClient;
            if (stream == null || client == null || !client.Connected)
            {
                return false;
            }

            try
            {
                stream.Write(stuffedData, 0, stuffedData.Length);
                _statistics.BytesTransmitted += stuffedData.Length;
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "TcpLapbLink[{Name}]: Error writing to TCP", _config.Name);
                _statistics.Errors++;
                return false;
            }
        }

        private void OnTick(object? state)
        {
            try
            {
                _line.Tick();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "TcpLapbLink[{Name}]: tick failed", _config.Name);
            }
        }

        private void OnLineFrameTransmitted(object? sender, LapbFrameEventArgs e)
        {
            _statistics.FramesTransmitted++;

            // Fire FrameTransmitted event for monitoring/testing
            FrameTransmitted?.Invoke(this, e);
        }

        private void OnLineFrameReceived(object? sender, LapbFrameEventArgs e)
        {
            _statistics.FramesReceived++;

            // Forward to external subscribers for monitoring/testing
            FrameReceived?.Invoke(this, e);
        }

        private void OnLinePacketReceived(object? sender, byte[] data)
        {
            // Deliver the payload opaque; X.25 vs SINTRAN classification happens above the link.
            PayloadReceived?.Invoke(this, data, data.Length);
        }

        private void OnLineLapbStateChanged(object? sender, LapbStateChangedEventArgs e)
        {
            LapbStateChanged?.Invoke(this, e);

            _logger.LogInformation("TcpLapbLink[{Name}]: LAPB state {OldState} -> {NewState}",
                _config.Name, e.OldState, e.NewState);
        }

        #endregion

        #region Private Methods

        private void SetStatus(LinkStatus newStatus, string reason)
        {
            var oldStatus = _status;
            _status = newStatus;
            _statistics.CurrentStatus = newStatus;

            // ILink promises events on real transitions only: a repeated status is not one.
            if (oldStatus == newStatus)
            {
                return;
            }

            StatusChanged?.Invoke(this, oldStatus, newStatus, reason);
        }

        #endregion

        #region IDisposable

        /// <summary>
        /// Stops the link and releases its line and its timer.
        /// </summary>
        /// <remarks>
        /// Calling it again does nothing.
        /// </remarks>
        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;

            Stop();

            _ticker.Dispose();
            _line.Dispose();

            _logger.LogInformation("TcpLapbLink[{Name}]: Disposed", _config.Name);
        }

        #endregion
    }
}
