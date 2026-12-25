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
using RetroIO.Protocols.Econet.Protocol.Aun;
using RetroIO.Protocols.Econet.Server;
using RetroIO.Security.Firewall;
using RetroIO.Security.Implementation.Auditing;

namespace RetroIO.Protocols.Econet.Server.Transport;

/// <summary>
/// UDP transport for AUN datagrams.
/// </summary>
public sealed class UdpAunTransport : ITransport
{
    private const int MaxDatagramSize = 2048;

    /// <summary>
    /// Port this transport binds, kept so each run can rebind it.
    /// </summary>
    private readonly int _port;

    /// <summary>
    /// The bound socket, or null while the transport is stopped.
    /// </summary>
    /// <remarks>
    /// Same change as TNFS's UdpTransport, for the same reason: it used to be created in the
    /// constructor and never closed until the process exited, so stopping the server through the
    /// management API left the AUN port bound with nothing servicing it.
    /// </remarks>
    private Socket? _socket;
    private readonly ILogger<UdpAunTransport> _logger;
    private readonly ArrayPool<byte> _bufferPool = ArrayPool<byte>.Shared;
    private readonly AunAddressMapper _addressMapper;
    private readonly FirewallEngine? _firewall;
    private readonly SecurityEventEmitter? _securityEvents;
    private bool _disposed;

    /// <summary>
    /// Done once the socket is bound, so a caller can tell when messages can be received.
    /// </summary>
    private readonly TaskCompletionSource _listening = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// Creates the transport. The socket is opened when RunAsync starts.
    /// </summary>
    /// <param name="port">
    /// The UDP port to listen on.
    /// </param>
    /// <param name="addressMapper">
    /// Maps the IP address of a client to a network and station number.
    /// </param>
    /// <param name="logger">
    /// The logger.
    /// </param>
    /// <param name="firewall">
    /// The firewall that checks each client address, or null for none.
    /// </param>
    /// <param name="securityEvents">
    /// The security event emitter used when the firewall blocks a client, or null for none.
    /// </param>
    public UdpAunTransport(
        int port,
        AunAddressMapper addressMapper,
        ILogger<UdpAunTransport> logger,
        FirewallEngine? firewall = null,
        SecurityEventEmitter? securityEvents = null)
    {
        _addressMapper = addressMapper;
        _logger = logger;
        _firewall = firewall;
        _securityEvents = securityEvents;

        _port = port;
    }

    /// <summary>
    /// Creates and binds the socket this run will use.
    /// </summary>
    /// <returns>
    /// The bound socket.
    /// </returns>
    // SIO_UDP_CONNRESET: _WSAIOW(IOC_VENDOR, 12), from the Windows SDK header mstcpip.h.
    private const int SioUdpConnReset = unchecked((int)0x9800000C);

    private Socket CreateAndBind()
    {
        Socket socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);

        // On Windows a datagram this server sends to a closed port (a station that went away before
        // its acknowledgement or a resent reply arrived) comes back as "port unreachable", and
        // Windows reports that on this socket: the next receive throws "An existing connection was
        // forcibly closed" (WSAECONNRESET, 10054). That ended the receive loop and the server
        // answered nobody again. A UDP server has no connection to reset, so the report is turned
        // off here with SIO_UDP_CONNRESET set to false. Linux and macOS do not report it on an
        // unconnected UDP socket.
        if (OperatingSystem.IsWindows())
            socket.IOControl(SioUdpConnReset, [0, 0, 0, 0], null);

        try
        {
            socket.Bind(new IPEndPoint(IPAddress.Any, _port));
        }
        catch (SocketException ex)
        {
            socket.Dispose();

            // C7: the reason names the port, so a user can tell which setting to change or which program to close.
            throw new IOException(
                $"Econet cannot listen on UDP port {_port}: {ex.Message}. Another program may hold the port.", ex);
        }

        _logger.LogInformation("Econet AUN UDP transport listening on port {Port}", _port);
        return socket;
    }

    /// <summary>
    /// Gets the name of the transport type: <c>UDP</c>.
    /// </summary>
    public string TransportType => "UDP";

    /// <summary>
    /// Gets a task that is done once the UDP port is bound and messages sent to it are received.
    /// </summary>
    /// <remarks>
    /// The port is bound when <see cref="RunAsync"/> starts, which the host runs on its own task: a
    /// host's start can return before it. A message sent to the port before that is answered by
    /// the operating system with "port unreachable", which a Windows UDP socket then reports on
    /// its next receive as "an existing connection was forcibly closed" (seen in the Econet bulk
    /// save test, 2026-11-23). It fails with the bind's exception if the port could not be opened.
    /// </remarks>
    public Task Listening => _listening.Task;

    /// <summary>
    /// Gets the UDP port the transport is bound to, once <see cref="Listening"/> is done; 0 before that. With port 0
    /// given to the constructor the system picks a free port and this says which one.
    /// </summary>
    public int BoundPort { get; private set; }

    /// <summary>
    /// Gets what the transport can do: many clients, no connection state, unreliable delivery, and the
    /// server acknowledges inbound data itself. A new object is made on every read.
    /// </summary>
    public TransportCapabilities Capabilities => new()
    {
        SupportsMultipleClients = true,
        MaxConcurrentConnections = int.MaxValue,
        RequiresConnectionState = false,
        IsReliable = false,
        AutoAckInboundData = true,
    };

    /// <summary>
    /// Occurs when <see cref="RunAsync"/> has decoded a datagram that passed the size, firewall,
    /// decode and address checks.
    /// </summary>
    public event EconetMessageReceivedHandler? OnMessageReceived;

    /// <summary>
    /// Opens the socket and reads datagrams until the token is cancelled. Each valid datagram is passed to the OnMessageReceived handler. The socket is closed when the method ends.
    /// </summary>
    /// <param name="cancellationToken">
    /// A token that stops the transport.
    /// </param>
    /// <returns>
    /// A task that completes when the transport has stopped.
    /// </returns>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        Socket socket;
        try
        {
            socket = CreateAndBind();
        }
        catch (Exception ex)
        {
            // Whoever waits for the port hears why it never opened, rather than waiting on.
            _listening.TrySetException(ex);
            throw;
        }

        _socket = socket;
        BoundPort = ((IPEndPoint)socket.LocalEndPoint!).Port;
        _listening.TrySetResult();

        _logger.LogInformation("Econet AUN UDP transport started");

        try
        {
        while (!cancellationToken.IsCancellationRequested)
        {
            byte[] buffer = _bufferPool.Rent(MaxDatagramSize);
            try
            {
                IPEndPoint remoteEndPoint = new IPEndPoint(IPAddress.Any, 0);
                EndPoint endPoint = remoteEndPoint;

                SocketReceiveFromResult result = await socket.ReceiveFromAsync(
                    buffer.AsMemory(0, MaxDatagramSize),
                    SocketFlags.None,
                    endPoint,
                    cancellationToken);

                if (result.ReceivedBytes < AunPacket.HeaderSize)
                {
                    _logger.LogWarning(
                        "Ignored undersized AUN datagram ({Bytes} bytes) from {Remote}",
                        result.ReceivedBytes,
                        result.RemoteEndPoint);
                    continue;
                }

                IPEndPoint clientEndPoint = (IPEndPoint)result.RemoteEndPoint;
                string clientIp = clientEndPoint.Address.ToString();

                if (_firewall != null)
                {
                    FirewallDecision decision = _firewall.CheckAccess(clientIp);
                    if (!decision.IsAllowed)
                    {
                        if (_securityEvents != null)
                            await _securityEvents.EmitFirewallEventAsync(clientIp, false, decision.Reason);

                        _logger.LogWarning("Firewall blocked AUN datagram from {IP}: {Reason}", clientIp, decision.Reason);
                        continue;
                    }
                }

                ReadOnlySpan<byte> datagram = buffer.AsSpan(0, result.ReceivedBytes);
                if (!AunPacket.TryDecode(
                        datagram,
                        out AunPacketType type,
                        out byte port,
                        out byte control,
                        out uint sequence,
                        out int payloadOffset))
                {
                    continue;
                }

                int payloadLength = result.ReceivedBytes - payloadOffset;
                byte[] payload = new byte[payloadLength];
                datagram.Slice(payloadOffset, payloadLength).CopyTo(payload);

                byte clientNet = 0;
                byte clientStation = 0;
                if (!_addressMapper.TryResolve(clientEndPoint.Address, out clientNet, out clientStation))
                {
                    _logger.LogWarning(
                        "Ignored AUN datagram from non-IPv4 client {Remote}",
                        clientEndPoint);
                    continue;
                }

                EconetMessage message = new EconetMessage
                {
                    PacketType = type,
                    EconetPort = port,
                    Control = control,
                    Sequence = sequence,
                    Payload = payload,
                    ClientAddress = clientEndPoint.Address,
                    ClientPort = clientEndPoint.Port,
                    ClientNet = clientNet,
                    ClientStation = clientStation,
                    Transport = this,
                };

                EconetMessageReceivedHandler? handler = OnMessageReceived;
                if (handler != null)
                    await handler(message);
            }
            finally
            {
                _bufferPool.Return(buffer);
            }
        }
        }
        finally
        {
            _socket = null;
            socket.Dispose();
            _logger.LogInformation("Econet AUN UDP transport stopped, port {Port} released", _port);
        }
    }

    /// <summary>
    /// Sends a message as an AUN datagram to the address and port of its client. The message is dropped when the transport is not running.
    /// </summary>
    /// <param name="message">
    /// The message to send.
    /// </param>
    /// <returns>
    /// A task that completes when the datagram has been sent.
    /// </returns>
    public async ValueTask SendAsync(EconetMessage message)
    {
        byte[] buffer = new byte[AunPacket.HeaderSize + message.Payload.Length];
        AunPacket.Encode(
            buffer,
            message.PacketType,
            message.EconetPort,
            message.Control,
            message.Sequence,
            message.Payload);

        // Gone if the server stopped between receiving a request and answering it. Dropping the
        // reply is correct: an AUN client retries.
        Socket? socket = _socket;
        if (socket == null) return;

        IPEndPoint endPoint = new IPEndPoint(message.ClientAddress, message.ClientPort);
        await socket.SendToAsync(buffer, SocketFlags.None, endPoint);
    }

    /// <summary>
    /// Disposes the socket if it is open. Does nothing when the transport is already disposed.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _socket?.Dispose();
    }
}
