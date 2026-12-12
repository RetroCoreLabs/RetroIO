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
    private readonly ILogger<TcpTransport> _logger;
    private readonly ArrayPool<byte> _bufferPool;
    private readonly int _port;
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
    public TcpTransport(
        int port,
        ILogger<TcpTransport> logger,
        FirewallEngine? firewall = null,
        SecurityEventEmitter? securityEvents = null,
        int maxConnections = TnfsConstants.MAX_TCP_CONN)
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
        _listener = new TcpListener(IPAddress.Any, port);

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
                $"TNFS cannot listen on TCP port {_port}: {ex.Message}. Another program may hold the port.", ex);
        }

        _logger.LogInformation("TCP transport listening on port {Port}", _port);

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

                    // Handle connection in background
                    _ = HandleConnectionAsync(connection, cancellationToken);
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
            _logger.LogInformation("TCP transport stopped");
        }
    }

    private async Task HandleConnectionAsync(
        TcpConnection connection,
        CancellationToken ct)
    {
        var buffer = _bufferPool.Rent(TnfsConstants.MAXMSGSZ + 2);
        try
        {
            var stream = connection.Client.GetStream();

            while (!ct.IsCancellationRequested && connection.Client.Connected)
            {
                // Read message length (2 bytes, little-endian)
                int lengthBytesRead = await stream.ReadAsync(buffer.AsMemory(0, 2), ct);
                if (lengthBytesRead < 2)
                {
                    _logger.LogDebug("TCP connection {Id} closed by client", connection.Id);
                    break;
                }

                ushort msgLength = BitConverter.ToUInt16(buffer, 0);

                if (_logger.IsEnabled(LogLevel.Debug))
                {
                    _logger.LogDebug("TCP connection {Id} received length prefix: {Length} bytes",
                        connection.Id, msgLength);
                }

                if (msgLength == 0)
                {
                    _logger.LogWarning("TCP connection {Id} sent zero-length message (protocol error)", connection.Id);
                    break;
                }

                if (msgLength < TnfsConstants.TNFS_HEADERSZ)
                {
                    _logger.LogWarning("TCP connection {Id} sent message too small ({Length} bytes, need at least {MinSize})",
                        connection.Id, msgLength, TnfsConstants.TNFS_HEADERSZ);
                    break;
                }

                if (msgLength > TnfsConstants.MAXMSGSZ)
                {
                    _logger.LogWarning("TCP connection {Id} sent oversized message ({Length} bytes)",
                        connection.Id, msgLength);
                    break;
                }

                // Read message body
                int totalRead = 0;
                while (totalRead < msgLength)
                {
                    int bytesRead = await stream.ReadAsync(
                        buffer.AsMemory(totalRead, msgLength - totalRead), ct);

                    if (bytesRead == 0)
                    {
                        _logger.LogWarning("TCP connection {Id} closed mid-message", connection.Id);
                        return;
                    }

                    totalRead += bytesRead;
                }

                // Parse message
                var message = TnfsMessage.ParseRequest(
                    buffer.AsSpan(0, msgLength),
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
            _bufferPool.Return(buffer);
            _connections.TryRemove(connection.Id, out _);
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
            var buffer = _bufferPool.Rent(TnfsConstants.MAXMSGSZ + 2);
            try
            {
                // Serialize message (without length prefix)
                int length = message.SerializeResponse(buffer.AsSpan(2));

                // Prepend message length (2 bytes, little-endian)
                BitConverter.TryWriteBytes(buffer.AsSpan(0, 2), (ushort)length);

                // Send: length(2) + message
                await connection.Client.GetStream()
                    .WriteAsync(buffer.AsMemory(0, length + 2));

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
