//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace RetroIO.Protocols.Telnet
{
    /// <summary>
    /// Listens for telnet connections on one address and port and runs one handler per connection.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The address is the loopback address unless the caller names another, so a console is reachable
    /// only from the same machine until someone decides otherwise.
    /// </para>
    /// <para>
    /// If the port is taken, <see cref="Start"/> throws with that said plainly; it never picks another
    /// port. A connection over <see cref="MaxConnections"/> is told the server is full and closed.
    /// </para>
    /// </remarks>
    public sealed class TelnetListener : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly ConnectionHandler _handler;
        private readonly List<Task> _running = new List<Task>();
        private readonly object _gate = new object();
        private int _open;

        /// <summary>
        /// Initializes a new instance of the <see cref="TelnetListener"/> class.
        /// </summary>
        /// <param name="address">
        /// The address to listen on, for example <see cref="IPAddress.Loopback"/>.
        /// </param>
        /// <param name="port">
        /// The TCP port; 0 lets the system choose one (for tests).
        /// </param>
        /// <param name="handler">
        /// Runs once per connection, after the opening negotiation is sent.
        /// </param>
        /// <param name="maxConnections">
        /// How many connections may be open at once.
        /// </param>
        public TelnetListener(IPAddress address, int port, ConnectionHandler handler, int maxConnections)
        {
            ArgumentNullException.ThrowIfNull(address);
            ArgumentNullException.ThrowIfNull(handler);
            ArgumentOutOfRangeException.ThrowIfLessThan(maxConnections, 1);
            _listener = new TcpListener(address, port);
            _handler = handler;
            MaxConnections = maxConnections;
        }

        /// <summary>
        /// Runs one accepted connection.
        /// </summary>
        /// <param name="connection">
        /// The connection, already negotiated. The listener closes it when the handler returns.
        /// </param>
        /// <param name="cancellationToken">
        /// Set when the listener stops.
        /// </param>
        /// <returns>
        /// A task that completes when the user is done.
        /// </returns>
        public delegate Task ConnectionHandler(TelnetServerConnection connection, CancellationToken cancellationToken);

        /// <summary>
        /// Gets how many connections may be open at once.
        /// </summary>
        public int MaxConnections { get; }

        /// <summary>
        /// Gets how many connections are open now.
        /// </summary>
        public int OpenConnections
        {
            get { return Volatile.Read(ref _open); }
        }

        /// <summary>
        /// Gets the address and port the listener is bound to, once started.
        /// </summary>
        public IPEndPoint LocalEndPoint
        {
            get { return (IPEndPoint)_listener.LocalEndpoint; }
        }

        /// <summary>
        /// Binds the port.
        /// </summary>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the port cannot be bound, for example because another program holds it.
        /// </exception>
        public void Start()
        {
            try
            {
                _listener.Start();
            }
            catch (SocketException ex)
            {
                throw new InvalidOperationException(
                    "The telnet console cannot listen on " + _listener.LocalEndpoint + ": " + ex.Message
                        + ". Another program may be using that port.",
                    ex);
            }
        }

        /// <summary>
        /// Accepts connections until <paramref name="cancellationToken"/> is set, then waits for the open
        /// ones to finish.
        /// </summary>
        /// <param name="cancellationToken">
        /// Stops the listener and is passed to every handler.
        /// </param>
        /// <returns>
        /// A task that completes when the listener and every connection have stopped.
        /// </returns>
        public async Task RunAsync(CancellationToken cancellationToken)
        {
            try
            {
                while (!cancellationToken.IsCancellationRequested)
                {
                    TcpClient client;
                    try
                    {
                        client = await _listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }

                    Task task = ServeAsync(client, cancellationToken);
                    lock (_gate)
                    {
                        _running.Add(task);
                    }
                }
            }
            finally
            {
                _listener.Stop();
            }

            Task[] left;
            lock (_gate)
            {
                left = _running.ToArray();
            }

            await Task.WhenAll(left).ConfigureAwait(false);
        }

        /// <inheritdoc/>
        public void Dispose()
        {
            _listener.Stop();
        }

        private async Task ServeAsync(TcpClient client, CancellationToken cancellationToken)
        {
            client.NoDelay = true;
            using TelnetServerConnection connection = new TelnetServerConnection(client.GetStream());
            using (client)
            {
                int open = Interlocked.Increment(ref _open);
                try
                {
                    if (open > MaxConnections)
                    {
                        await connection.WriteAsync("The server is full. Try again later.\n", cancellationToken)
                            .ConfigureAwait(false);
                        return;
                    }

                    await connection.StartAsync(cancellationToken).ConfigureAwait(false);
                    await _handler(connection, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // The listener is stopping.
                }
                catch (System.IO.IOException)
                {
                    // The client went away mid-write or mid-read.
                }
                finally
                {
                    Interlocked.Decrement(ref _open);
                }
            }
        }
    }
}
