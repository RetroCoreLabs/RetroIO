//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using Xunit;

namespace RetroIO.Protocols.Telnet.Tests
{
    /// <summary>
    /// The telnet listener and the server end of a connection, over a real loopback socket.
    /// </summary>
    public class TelnetListenerTests
    {
        private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

        [Fact]
        public async Task Opening_AsksForEchoNoGoAheadAndTerminalType()
        {
            await RunAsync(EchoLines, async (NetworkStream s) =>
            {
                byte[] got = await ReadAtLeastAsync(s, 9);
                Assert.Equal(new byte[] { 0xFF, 0xFB, 0x01, 0xFF, 0xFB, 0x03, 0xFF, 0xFD, 0x18 }, got);
            });
        }

        [Fact]
        public async Task TypedLine_IsEchoedAndHandedToTheHandler()
        {
            await RunAsync(EchoLines, async (NetworkStream s) =>
            {
                await ReadAtLeastAsync(s, 9);
                await AgreeAsync(s);
                await s.WriteAsync(Encoding.ASCII.GetBytes("hellp\bo\r\n"));

                string text = await ReadUntilAsync(s, "you said: hello");
                Assert.Contains("hellp\b \bo\r\n", text);
                Assert.Contains("you said: hello\r\n", text);
            });
        }

        [Fact]
        public async Task CtrlRightBracket_IsHandedOutAsALineOfItsOwn()
        {
            string? seen = null;
            ConnectionTask handler = async (TelnetServerConnection c, CancellationToken ct) =>
            {
                seen = await c.ReadLineAsync(ct);
                await c.WriteAsync("ok\n", ct);
            };

            await RunAsync(handler, async (NetworkStream s) =>
            {
                await ReadAtLeastAsync(s, 9);
                await s.WriteAsync(new byte[] { (byte)'a', 0x1D });
                await ReadUntilAsync(s, "ok");
            });

            Assert.Equal(TelnetServerConnection.EscapeCharacter.ToString(), seen);
        }

        [Fact]
        public async Task TerminalType_IsAskedForAndKept()
        {
            string? seen = null;
            ConnectionTask handler = async (TelnetServerConnection c, CancellationToken ct) =>
            {
                await c.ReadLineAsync(ct);
                seen = c.TerminalType;
                await c.WriteAsync("ok\n", ct);
            };

            await RunAsync(handler, async (NetworkStream s) =>
            {
                await ReadAtLeastAsync(s, 9);
                await s.WriteAsync(new byte[] { 0xFF, 0xFB, 0x18 });   // WILL TERMINAL-TYPE
                byte[] send = await ReadAtLeastAsync(s, 6);
                Assert.Equal(new byte[] { 0xFF, 0xFA, 0x18, 0x01, 0xFF, 0xF0 }, send);
                await s.WriteAsync(new byte[] { 0xFF, 0xFA, 0x18, 0x00, (byte)'V', (byte)'T', (byte)'1', (byte)'0', (byte)'0', 0xFF, 0xF0 });
                await s.WriteAsync(Encoding.ASCII.GetBytes("x\r\n"));
                await ReadUntilAsync(s, "ok");
            });

            Assert.Equal("VT100", seen);
        }

        [Fact]
        public async Task Output_DoublesByte255()
        {
            ConnectionTask handler = async (TelnetServerConnection c, CancellationToken ct) =>
            {
                await c.WriteAsync("aÿb", ct);
            };

            await RunAsync(handler, async (NetworkStream s) =>
            {
                await ReadAtLeastAsync(s, 9);
                byte[] got = await ReadAtLeastAsync(s, 4);
                Assert.Equal(new byte[] { (byte)'a', 0xFF, 0xFF, (byte)'b' }, got);
            });
        }

        [Fact]
        public async Task OverTheLimit_IsToldTheServerIsFull()
        {
            TaskCompletionSource firstIn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            ConnectionTask holdOpen = async (TelnetServerConnection c, CancellationToken ct) =>
            {
                firstIn.TrySetResult();
                await c.ReadLineAsync(ct);
            };

            using CancellationTokenSource stop = new CancellationTokenSource(Wait);
            using TelnetListener listener = new TelnetListener(IPAddress.Loopback, 0, Adapt(holdOpen), 1);
            listener.Start();
            Task run = listener.RunAsync(stop.Token);

            using TcpClient first = new TcpClient();
            await first.ConnectAsync(listener.LocalEndPoint, stop.Token);
            await firstIn.Task.WaitAsync(stop.Token);

            using TcpClient second = new TcpClient();
            await second.ConnectAsync(listener.LocalEndPoint, stop.Token);
            string text = await ReadUntilAsync(second.GetStream(), "full");
            Assert.Contains("The server is full", text);

            stop.Cancel();
            await run.WaitAsync(Wait);
        }

        [Fact]
        public void PortInUse_IsSaidPlainly()
        {
            using TcpListener holder = new TcpListener(IPAddress.Loopback, 0);
            holder.Start();
            int port = ((IPEndPoint)holder.LocalEndpoint).Port;

            using TelnetListener listener = new TelnetListener(IPAddress.Loopback, port, Adapt(EchoLines), 4);
            InvalidOperationException ex = Assert.Throws<InvalidOperationException>(listener.Start);
            Assert.Contains("Another program may be using that port", ex.Message);
        }

        private delegate Task ConnectionTask(TelnetServerConnection connection, CancellationToken cancellationToken);

        private delegate Task ClientScript(NetworkStream stream);

        private static async Task EchoLines(TelnetServerConnection c, CancellationToken ct)
        {
            string? line = await c.ReadLineAsync(ct);
            if (line != null)
            {
                await c.WriteAsync("you said: " + line + "\n", ct);
            }
        }

        private static TelnetListener.ConnectionHandler Adapt(ConnectionTask task)
        {
            return (TelnetServerConnection c, CancellationToken ct) => task(c, ct);
        }

        private static async Task RunAsync(ConnectionTask handler, ClientScript script)
        {
            using CancellationTokenSource stop = new CancellationTokenSource(Wait);
            using TelnetListener listener = new TelnetListener(IPAddress.Loopback, 0, Adapt(handler), 4);
            listener.Start();
            Task run = listener.RunAsync(stop.Token);

            using (TcpClient client = new TcpClient())
            {
                await client.ConnectAsync(listener.LocalEndPoint, stop.Token);
                await script(client.GetStream());
            }

            stop.Cancel();
            await run.WaitAsync(Wait);
        }

        // The client agrees to the server's WILL ECHO and WILL SUPPRESS-GO-AHEAD.
        private static async Task AgreeAsync(NetworkStream s)
        {
            await s.WriteAsync(new byte[] { 0xFF, 0xFD, 0x01, 0xFF, 0xFD, 0x03 });
        }

        private static async Task<byte[]> ReadAtLeastAsync(NetworkStream s, int count)
        {
            using CancellationTokenSource timeout = new CancellationTokenSource(Wait);
            byte[] buffer = new byte[count];
            await s.ReadExactlyAsync(buffer, timeout.Token);
            return buffer;
        }

        private static async Task<string> ReadUntilAsync(NetworkStream s, string wanted)
        {
            using CancellationTokenSource timeout = new CancellationTokenSource(Wait);
            StringBuilder all = new StringBuilder();
            byte[] buffer = new byte[256];
            while (all.ToString().IndexOf(wanted, StringComparison.Ordinal) < 0)
            {
                int n = await s.ReadAsync(buffer, timeout.Token);
                if (n == 0)
                {
                    break;
                }

                for (int i = 0; i < n; i++)
                {
                    all.Append((char)buffer[i]);
                }
            }

            return all.ToString();
        }
    }
}
