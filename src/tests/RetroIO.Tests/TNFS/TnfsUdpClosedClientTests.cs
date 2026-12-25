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
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using NUnit.Framework;
using RetroIO.Protocols.Tnfs.Protocol;
using RetroIO.Protocols.Tnfs.Server;
using RetroIO.Protocols.Tnfs.Server.Transport;

namespace RetroIO.Tests.TNFS;

/// <summary>
/// A TNFS client that closes its socket before the answer arrives must not make the server's own
/// socket report an error.
/// </summary>
[TestFixture]
[Category("Unit")]
public sealed class TnfsUdpClosedClientTests
{
    // On Windows the answer to a closed port comes back as "port unreachable", and Windows reports
    // that on the server's socket: the next receive throws "An existing connection was forcibly
    // closed" (WSAECONNRESET, 10054). Until 2026-12-01 the TNFS receive loop logged that as an
    // error and threw that receive away. The Econet server's loop stopped for good on the same
    // report (UdpAunTransportTests).
    [Test]
    public async Task AClientThatClosesBeforeTheAnswer_GivesNoReceiveError_AndOthersAreAnswered()
    {
        ErrorCountingLogger logger = new ErrorCountingLogger();

        // Port 0: the system picks the port when the transport binds it, and the transport says which. A port taken
        // as free beforehand could be taken by another test process before the bind.
        UdpTransport transport = new UdpTransport(0, logger);
        transport.OnMessageReceived += async message =>
        {
            // Answer a little later, so the first client has closed by then.
            await Task.Delay(100);
            using TnfsMessage reply = TnfsMessage.CreateResponse(message, TnfsReturnCode.SUCCESS);
            await transport.SendAsync(reply);
        };

        using CancellationTokenSource stop = new CancellationTokenSource();
        Task run = transport.RunAsync(stop.Token);
        int port = transport.BoundPort;
        try
        {
            IPEndPoint server = new IPEndPoint(IPAddress.Loopback, port);
            byte[] request = [0x00, 0x00, 0x01, 0x00, 0x00, 0x00];

            using (UdpClient gone = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
                await gone.SendAsync(request, request.Length, server);

            await Task.Delay(300);

            using UdpClient live = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            request[2] = 0x02;
            await live.SendAsync(request, request.Length, server);
            using CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            UdpReceiveResult answer = await live.ReceiveAsync(timeout.Token);

            Assert.That(answer.Buffer[2], Is.EqualTo((byte)0x02), "the live client is answered");
            Assert.That(logger.Errors, Is.EqualTo(0), "no receive error from the client that went away");
        }
        finally
        {
            stop.Cancel();
            try
            {
                await run;
            }
            catch (OperationCanceledException)
            {
                // Stopped.
            }

            transport.Dispose();
        }
    }

    private static int FreeUdpPort()
    {
        using Socket probe = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        probe.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)probe.LocalEndPoint!).Port;
    }

    private sealed class ErrorCountingLogger : ILogger<UdpTransport>
    {
        private int _errors;

        public int Errors => Volatile.Read(ref _errors);

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Error)
                Interlocked.Increment(ref _errors);
        }
    }
}
