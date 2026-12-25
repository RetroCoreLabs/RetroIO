//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Buffers;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using RetroIO.Protocols.Tnfs.Protocol;
using RetroIO.Protocols.Tnfs.Server;
using RetroIO.Security.Firewall;
using RetroIO.Security.Implementation.Auditing;

namespace RetroIO.Protocols.Tnfs.Server.Transport;

/// <summary>
/// UDP transport for TNFS protocol.
/// Handles receiving and sending UDP datagrams.
/// </summary>
public sealed class UdpTransport : ITransport
{
    /// <summary>
    /// The bound socket, or null while the transport is stopped.
    /// </summary>
    /// <remarks>
    /// Created and bound by <see cref="RunAsync"/>, released when it returns. It used to be
    /// created in the constructor and never closed until the process exited, so stopping the
    /// server through the management API left port {port} bound: nothing was servicing it, but
    /// no other process could take it either. Binding per run also means a stop followed by a
    /// start actually rebinds, rather than running a disposed socket.
    /// </remarks>
    private Socket? _socket;
    private readonly ILogger<UdpTransport> _logger;
    private readonly ArrayPool<byte> _bufferPool;
    private readonly int _port;
    private readonly IPAddress _bindAddress;
    private readonly FirewallEngine? _firewall;
    private readonly SecurityEventEmitter? _securityEvents;
    private bool _disposed;

    /// <summary>
    /// Gets the transport identifier, which is always <c>UDP</c>.
    /// </summary>
    public string TransportType => "UDP";

    /// <summary>
    /// Gets the UDP port the transport is bound to, or 0 while it is not running. <see cref="RunAsync"/> binds the
    /// socket before it first waits, so this is set when that call returns its task. With port 0 the system picks a
    /// free port and this says which one.
    /// </summary>
    public int BoundPort => _socket?.LocalEndPoint is IPEndPoint ep ? ep.Port : 0;

    /// <summary>
    /// Gets a new capabilities record on every read.
    /// </summary>
    /// <remarks>
    /// Reports several clients, a connection limit of <see cref="int.MaxValue"/> (UDP has no
    /// connections), no connection state, and unreliable delivery.
    /// </remarks>
    public TransportCapabilities Capabilities => new()
    {
        SupportsMultipleClients = true,
        MaxConcurrentConnections = int.MaxValue,  // Connectionless
        RequiresConnectionState = false,
        IsReliable = false
    };

    /// <summary>
    /// Raised when a message is received from any UDP client. The server subscribes to this event.
    /// </summary>
    public event Func<TnfsMessage, ValueTask>? OnMessageReceived;

    /// <summary>
    /// Creates the transport. The socket is created and bound later, when it runs.
    /// </summary>
    /// <param name="port">
    /// The port to bind.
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
    /// <param name="bindAddress">
    /// The local address to listen on, IPv4 or IPv6, or null for every IPv4 address (0.0.0.0).
    /// </param>
    public UdpTransport(
        int port,
        ILogger<UdpTransport> logger,
        FirewallEngine? firewall = null,
        SecurityEventEmitter? securityEvents = null,
        IPAddress? bindAddress = null)
    {
        _port = port;
        _bindAddress = bindAddress ?? IPAddress.Any;
        _logger = logger;
        _firewall = firewall;
        _securityEvents = securityEvents;
        _bufferPool = ArrayPool<byte>.Shared;
    }

    // SIO_UDP_CONNRESET: _WSAIOW(IOC_VENDOR, 12), from the Windows SDK header mstcpip.h.
    private const int SioUdpConnReset = unchecked((int)0x9800000C);

    /// <summary>
    /// Creates and binds the socket this run will use.
    /// </summary>
    /// <returns>
    /// The bound socket.
    /// </returns>
    private Socket CreateAndBind()
    {
        Socket socket = new Socket(_bindAddress.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);

        // On Windows an answer sent to a closed port (a client that went away before it arrived)
        // comes back as "port unreachable", and Windows reports that on this socket: the next
        // receive throws "An existing connection was forcibly closed" (WSAECONNRESET, 10054). A
        // UDP server has no connection to reset, so the report is turned off here with
        // SIO_UDP_CONNRESET set to false. Linux and macOS do not report it on an unconnected
        // UDP socket.
        if (OperatingSystem.IsWindows())
            socket.IOControl(SioUdpConnReset, [0, 0, 0, 0], null);

        try
        {
            socket.Bind(new IPEndPoint(_bindAddress, _port));
        }
        catch (SocketException ex)
        {
            socket.Dispose();

            // C7: the reason names the port, so a user can tell which setting to change or which program to close.
            throw new IOException(
                $"TNFS cannot listen on UDP {_bindAddress} port {_port}: {ex.Message}. Another program may hold the port.", ex);
        }

        _logger.LogInformation("UDP transport listening on {Address} port {Port}", _bindAddress, _port);
        return socket;
    }

    /// <summary>
    /// Start receiving UDP messages.
    /// Runs until cancellation requested.
    /// </summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        Socket socket = CreateAndBind();
        _socket = socket;

        _logger.LogInformation("UDP transport started");

        try
        {
        while (!cancellationToken.IsCancellationRequested)
        {
            var buffer = _bufferPool.Rent(TnfsConstants.MAXMSGSZ);
            try
            {
                // Receive datagram
                var remoteEndPoint = new IPEndPoint(_bindAddress.AddressFamily == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any, 0);
                EndPoint endPoint = remoteEndPoint;

                var result = await socket.ReceiveFromAsync(
                    buffer.AsMemory(0, TnfsConstants.MAXMSGSZ),
                    SocketFlags.None,
                    endPoint,
                    cancellationToken);

                if (result.ReceivedBytes < TnfsConstants.TNFS_HEADERSZ)
                {
                    _logger.LogWarning("Received undersized datagram ({Bytes} bytes) from {Remote}",
                        result.ReceivedBytes, result.RemoteEndPoint);
                    continue;
                }

                var clientEP = (IPEndPoint)result.RemoteEndPoint;
                string clientIP = clientEP.Address.ToString();

                // CHECK FIREWALL FIRST (before parsing message)
                if (_firewall != null)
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

                        _logger.LogWarning("Firewall blocked UDP connection from {IP}: {Reason}",
                            clientIP, firewallDecision.Reason);

                        // Drop packet silently (no response to blocked IPs)
                        continue;
                    }
                }

                // Parse message
                var message = TnfsMessage.ParseRequest(
                    buffer.AsSpan(0, result.ReceivedBytes),
                    clientEP.Address,
                    clientEP.Port,
                    tcpConnectionId: 0);

                // Link message to this transport
                message.Transport = this;

                if (_logger.IsEnabled(LogLevel.Debug))
                {
                    _logger.LogDebug("UDP received {Bytes} bytes from {Remote}: {Message}",
                        result.ReceivedBytes, result.RemoteEndPoint, message);
                }

                // Dispatch to handler
                if (OnMessageReceived != null)
                {
                    await OnMessageReceived(message);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error receiving UDP message");
            }
            finally
            {
                _bufferPool.Return(buffer);
            }
        }
        }
        finally
        {
            // Releases the port. Without this the socket outlived every stop, so an operator
            // restarting the service quickly could not rebind until the process itself exited.
            _socket = null;
            socket.Dispose();
            _logger.LogInformation("UDP transport stopped, port {Port} released", _port);
        }
    }

    /// <summary>
    /// Send response message via UDP.
    /// </summary>
    public async ValueTask SendAsync(TnfsMessage message)
    {
        var buffer = _bufferPool.Rent(TnfsConstants.MAXMSGSZ);
        try
        {
            // Serialize response
            int length = message.SerializeResponse(buffer);

            // The socket is gone if the server stopped between receiving a request and
            // answering it; dropping the reply is correct, and UDP callers already retry.
            Socket? socket = _socket;
            if (socket == null) return;

            // Send datagram
            var endPoint = new IPEndPoint(message.ClientIP, message.ClientPort);
            await socket.SendToAsync(
                buffer.AsMemory(0, length),
                SocketFlags.None,
                endPoint);

            if (_logger.IsEnabled(LogLevel.Debug))
            {
                _logger.LogDebug("UDP sent {Bytes} bytes to {Remote}: SID=0x{SessionId:X4}, Cmd=0x{Command:X2}, Status=0x{Status:X2}",
                    length, endPoint, message.Header.SessionId, message.Header.Command, message.Header.Status);
            }
        }
        finally
        {
            _bufferPool.Return(buffer);
        }
    }

    /// <summary>
    /// Disposes the socket if there is one.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
            return;

        _socket?.Dispose();
        _disposed = true;
    }
}
