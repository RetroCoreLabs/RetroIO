//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Buffers;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using RetroIO.Protocols.Tnfs.Common;
using RetroIO.Protocols.Tnfs.Protocol;
using RetroIO.Protocols.Tnfs.Server;
using RetroIO.Security.Firewall;
using RetroIO.Security.Implementation.Auditing;

namespace RetroIO.Protocols.Tnfs.Server.Transport;

/// <summary>
/// TCP transport for TNFS protocol.
/// Handles accepting connections and managing TCP streams.
/// </summary>
public sealed class TcpTransport : ITransport
{
    private readonly TcpListener _listener;
    private readonly ConcurrentDictionary<int, TcpConnection> _connections;

    // The task of each open connection, so the end of the run waits for them all.
    private readonly ConcurrentDictionary<int, Task> _connectionTasks = new ConcurrentDictionary<int, Task>();
    private readonly ILogger<TcpTransport> _logger;
    private readonly ArrayPool<byte> _bufferPool;
    private readonly int _port;
    private readonly IPAddress _bindAddress;
    private readonly FirewallEngine? _firewall;
    private readonly SecurityEventEmitter? _securityEvents;
    private readonly int _maxConnections;
    private int _nextConnectionId = 0;
    private bool _disposed;

    /// <summary>
    /// Gets the most connections this transport keeps open at one time. A new connection that
    /// arrives while this many are open is closed at once.
    /// </summary>
    public int MaxConnections => _maxConnections;

    /// <summary>
    /// Gets the TCP port the transport is listening on, or 0 before it listens. <see cref="RunAsync"/> binds the
    /// port before it first waits, so this is set when that call returns its task. With port 0 the system picks a
    /// free port and this says which one.
    /// </summary>
    public int BoundPort => _listener.Server.IsBound ? ((IPEndPoint)_listener.LocalEndpoint).Port : 0;

    /// <summary>
    /// Gets the transport identifier, which is always <c>TCP</c>.
    /// </summary>
    public string TransportType => "TCP";

    /// <summary>
    /// Gets a new capabilities record on every read.
    /// </summary>
    /// <remarks>
    /// Reports several clients, connection state, reliable delivery, and the connection limit.
    /// The reported limit is <see cref="MaxConnections"/>, the same number the accept loop enforces.
    /// </remarks>
    public TransportCapabilities Capabilities => new()
    {
        SupportsMultipleClients = true,
        MaxConcurrentConnections = _maxConnections,  // The limit RunAsync enforces
        RequiresConnectionState = true,
        IsReliable = true
    };

    /// <summary>
    /// Raised when a message is received from any TCP client. The server subscribes to this event.
    /// </summary>
    public event Func<TnfsMessage, ValueTask>? OnMessageReceived;

    /// <summary>
    /// Creates the transport with a TCP listener on all addresses.
    /// </summary>
    /// <param name="port">
    /// The port to listen on.
    /// </param>
    /// <param name="logger">
    /// The logger to write to.
    /// </param>
    /// <param name="firewall">
    /// The firewall engine, or null for none.
    /// </param>
    /// <param name="securityEvents">
    /// The emitter for security events, or null for none.
    /// </param>
    /// <param name="maxConnections">
    /// The most connections open at one time. The default is the reference daemon's MAX_TCP_CONN
    /// (tnfsd config.h, 4096). It must be 1 or more.
    /// </param>
    /// <param name="bindAddress">
    /// The local address to listen on, IPv4 or IPv6, or null for every IPv4 address (0.0.0.0).
    /// </param>
    public TcpTransport(
        int port,
        ILogger<TcpTransport> logger,
        FirewallEngine? firewall = null,
        SecurityEventEmitter? securityEvents = null,
        int maxConnections = TnfsConstants.MAX_TCP_CONN,
        IPAddress? bindAddress = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxConnections, 1);
        _maxConnections = maxConnections;
        _port = port;
        _logger = logger;
        _firewall = firewall;
        _securityEvents = securityEvents;
        _bufferPool = ArrayPool<byte>.Shared;
        _connections = new ConcurrentDictionary<int, TcpConnection>();

        // Create TCP listener
        _bindAddress = bindAddress ?? IPAddress.Any;
        _listener = new TcpListener(_bindAddress, port);

        _logger.LogInformation("TCP transport created for port {Port}", port);
    }

    /// <summary>
    /// Turns TCP keepalive on for a socket with the reference daemon's settings (tnfsd config.h):
    /// first probe after TCP_KA_IDLE seconds idle, then one probe every TCP_KA_INTVL seconds, and the
    /// connection is dropped after TCP_KA_COUNT unanswered probes.
    /// </summary>
    /// <remarks>
    /// Like tnfsd, a failure to set an option is logged and the connection is still served.
    /// </remarks>
    /// <param name="socket">
    /// The accepted socket.
    /// </param>
    private void ApplyKeepAlive(Socket socket)
    {
        try
        {
            socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, TnfsConstants.TCP_KA_IDLE);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, TnfsConstants.TCP_KA_INTVL);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount, TnfsConstants.TCP_KA_COUNT);
        }
        catch (SocketException ex)
        {
            _logger.LogWarning(ex, "Could not set TCP keepalive on a new connection");
        }
    }

    /// <summary>
    /// Reads back the keepalive settings of the socket of one open connection.
    /// </summary>
    /// <param name="connectionId">
    /// The connection ID of the connection.
    /// </param>
    /// <param name="idleSeconds">
    /// Receives the idle time before the first probe, in seconds.
    /// </param>
    /// <param name="intervalSeconds">
    /// Receives the time between probes, in seconds.
    /// </param>
    /// <param name="probeCount">
    /// Receives the number of probes before the connection is dropped.
    /// </param>
    /// <returns>
    /// True when the connection is open and the settings were read, false otherwise.
    /// </returns>
    public bool TryGetKeepAlive(int connectionId, out int idleSeconds, out int intervalSeconds, out int probeCount)
    {
        idleSeconds = 0;
        intervalSeconds = 0;
        probeCount = 0;
        if (!_connections.TryGetValue(connectionId, out TcpConnection? connection))
            return false;

        try
        {
            Socket socket = connection.Client.Client;
            idleSeconds = (int)socket.GetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime)!;
            intervalSeconds = (int)socket.GetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval)!;
            probeCount = (int)socket.GetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount)!;
            return true;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
    }

    /// <summary>
    /// Start accepting TCP connections.
    /// Runs until cancellation requested.
    /// </summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            _listener.Start();
        }
        catch (SocketException ex)
        {
            // C7: the reason names the port, so a user can tell which setting to change or which program to close.
            throw new IOException(
                $"TNFS cannot listen on TCP {_bindAddress} port {_port}: {ex.Message}. Another program may hold the port.", ex);
        }

        _logger.LogInformation("TCP transport listening on {Address} port {Port}", _bindAddress, _port);

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    var tcpClient = await _listener.AcceptTcpClientAsync(cancellationToken);
                    var remoteEP = (IPEndPoint?)tcpClient.Client.RemoteEndPoint;
                    string? clientIP = remoteEP?.Address.ToString();

                    // CHECK FIREWALL FIRST (before accepting connection)
                    if (_firewall != null && clientIP != null)
                    {
                        var firewallDecision = _firewall.CheckAccess(clientIP);

                        if (!firewallDecision.IsAllowed)
                        {
                            // Emit security event
                            if (_securityEvents != null)
                            {
                                await _securityEvents.EmitFirewallEventAsync(
                                    clientIP, false, firewallDecision.Reason);
                            }

                            _logger.LogWarning("Firewall blocked TCP connection from {IP}: {Reason}",
                                clientIP, firewallDecision.Reason);

                            // Close connection immediately
                            tcpClient.Close();
                            continue;
                        }
                    }

                    // CONNECTION LIMIT: this loop is the only place that adds to _connections, and other
                    // threads only remove, so the count can only fall between this check and the add.
                    if (_connections.Count >= _maxConnections)
                    {
                        _logger.LogWarning("TCP connection from {Remote} refused: {Max} connections are open",
                            tcpClient.Client.RemoteEndPoint, _maxConnections);
                        tcpClient.Close();
                        continue;
                    }

                    ApplyKeepAlive(tcpClient.Client);

                    var connectionId = Interlocked.Increment(ref _nextConnectionId);

                    var connection = new TcpConnection(connectionId, tcpClient);
                    _connections.TryAdd(connectionId, connection);

                    _logger.LogInformation("TCP connection {Id} from {Remote}",
                        connectionId, tcpClient.Client.RemoteEndPoint);

                    // Handle connection in background; kept, so the stop waits for it.
                    _connectionTasks[connectionId] = HandleConnectionAsync(connection, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error accepting TCP connection");
                }
            }
        }
        finally
        {
            _listener.Stop();

            // The connections end on the same stop signal; closing them makes a read that waits return at once. The stop
            // waits for them, so no connection task outlives the run (they were left running before 2026-12-26).
            // Connections can end while this runs, so each list is taken in one step: counting first and copying after gave a
            // list with an empty place when one ended in between.
            KeyValuePair<int, TcpConnection>[] open = _connections.ToArray();
            for (int i = 0; i < open.Length; i++)
            {
                open[i].Value.Dispose();
            }

            KeyValuePair<int, Task>[] running = _connectionTasks.ToArray();
            for (int i = 0; i < running.Length; i++)
            {
                await running[i].Value.ConfigureAwait(false);
            }

            _connectionTasks.Clear();
            _logger.LogInformation("TCP transport stopped");
        }
    }

    private async Task HandleConnectionAsync(
        TcpConnection connection,
        CancellationToken ct)
    {
        // TNFS over TCP has no length in front of a message (TNFS protocol text; tnfsd datagram.c
        // tnfs_handle_tcpmsg reads the bare bytes). The reader finds each request's end from its own
        // bytes, so a request split over several reads, or several requests in one read, are both
        // handled.
        TnfsTcpMessageReader reader = new TnfsTcpMessageReader(requests: true, TnfsTcpFraming.MaxRequestLength);
        try
        {
            var stream = connection.Client.GetStream();

            while (!ct.IsCancellationRequested && connection.Client.Connected)
            {
                TnfsTcpRead read = await reader.ReadAsync(stream, ct);
                if (read.EndOfStream)
                {
                    if (reader.Buffered > 0)
                        _logger.LogWarning("TCP connection {Id} closed mid-message ({Bytes} bytes of it received)", connection.Id, reader.Buffered);
                    else
                        _logger.LogDebug("TCP connection {Id} closed by client", connection.Id);
                    break;
                }

                if (read.Result == TnfsFrameResult.TooLarge)
                {
                    _logger.LogWarning("TCP connection {Id} sent a message longer than {Max} bytes; closing it",
                        connection.Id, TnfsTcpFraming.MaxRequestLength);
                    break;
                }

                if (read.Result == TnfsFrameResult.UnknownCommand)
                {
                    // The command's layout is unknown, so the end of this message, and with it the start
                    // of the next one, cannot be found. The stream cannot be followed; close it.
                    _logger.LogWarning("TCP connection {Id} sent command 0x{Command:X2}, whose length cannot be worked out; closing it",
                        connection.Id, read.Message.Span[3]);
                    break;
                }

                int msgLength = read.Message.Length;

                // Parse message
                var message = TnfsMessage.ParseRequest(
                    read.Message.Span,
                    connection.RemoteIP,
                    connection.RemotePort,
                    tcpConnectionId: connection.Id);

                // Link message to this transport
                message.Transport = this;

                if (_logger.IsEnabled(LogLevel.Debug))
                {
                    _logger.LogDebug("TCP connection {Id} received {Bytes} bytes: {Message}",
                        connection.Id, msgLength, message);
                }

                // Dispatch to handler
                if (OnMessageReceived != null)
                {
                    await OnMessageReceived(message);
                }
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogDebug("TCP connection {Id} cancelled", connection.Id);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "TCP connection {Id} error", connection.Id);
        }
        finally
        {
            _connections.TryRemove(connection.Id, out _);
            _connectionTasks.TryRemove(connection.Id, out _);
            connection.Dispose();
            _logger.LogInformation("TCP connection {Id} closed", connection.Id);
        }
    }

    /// <summary>
    /// Send response message via TCP.
    /// </summary>
    public async ValueTask SendAsync(TnfsMessage message)
    {
        // TCP sends via existing connection
        if (_connections.TryGetValue(message.TcpConnectionId, out var connection))
        {
            var buffer = _bufferPool.Rent(TnfsConstants.MAXMSGSZ);
            try
            {
                // The bare message, as tnfsd sends it (datagram.c tnfs_send): no length in front.
                int length = message.SerializeResponse(buffer.AsSpan(0, TnfsConstants.MAXMSGSZ));

                await connection.Client.GetStream()
                    .WriteAsync(buffer.AsMemory(0, length));

                if (_logger.IsEnabled(LogLevel.Debug))
                {
                    _logger.LogDebug("TCP sent {Bytes} bytes to connection {Id}: SID=0x{SessionId:X4}, Cmd=0x{Command:X2}, Status=0x{Status:X2}",
                        length, connection.Id, message.Header.SessionId, message.Header.Command, message.Header.Status);
                }
            }
            finally
            {
                _bufferPool.Return(buffer);
            }
        }
        else
        {
            _logger.LogWarning("TCP connection {Id} not found for response", message.TcpConnectionId);
        }
    }

    /// <summary>
    /// Stops the listener and disposes all connections.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
            return;

        _listener?.Stop();

        foreach (var connection in _connections.Values)
        {
            connection.Dispose();
        }

        _connections.Clear();
        _disposed = true;
    }
}

/// <summary>
/// Represents a single TCP connection.
/// </summary>
internal sealed class TcpConnection : IDisposable
{
    public int Id { get; }
    public TcpClient Client { get; }
    public IPAddress RemoteIP { get; }
    public int RemotePort { get; }

    public TcpConnection(int id, TcpClient client)
    {
        Id = id;
        Client = client;
        var ep = (IPEndPoint)client.Client.RemoteEndPoint!;
        RemoteIP = ep.Address;
        RemotePort = ep.Port;
    }

    public void Dispose()
    {
        Client?.Dispose();
    }
}
