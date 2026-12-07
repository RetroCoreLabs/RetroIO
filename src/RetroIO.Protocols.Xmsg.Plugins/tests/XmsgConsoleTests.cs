//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using RetroIO.Protocols.Telnet;
using RetroIO.Protocols.Xmsg.Hub;
using RetroIO.Protocols.Xmsg.Plugins.Server;

using Xunit;

namespace RetroIO.Protocols.Xmsg.Plugins.Tests
{
    /// <summary>
    /// The node's login console, driven over a real loopback telnet connection.
    /// </summary>
    public class XmsgConsoleTests
    {
        private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

        private static readonly XmsgNodeRoute[] TwoRoutes =
        {
            new XmsgNodeRoute(100, 0, true, "hdlc:1"),
            new XmsgNodeRoute(102, 100, false, string.Empty),
        };

        [Fact]
        public async Task Login_HidesThePasswordAndOpensTheMenu()
        {
            await RunAsync(async (Client c) =>
            {
                await c.ExpectAsync("Name: ");
                await c.SendAsync("ronny");
                await c.ExpectAsync("Password: ");
                await c.SendAsync("secret");
                string after = await c.ExpectAsync("> ");
                Assert.DoesNotContain("secret", after);
            });
        }

        [Fact]
        public async Task ThreeWrongLogins_EndTheConnection()
        {
            await RunAsync(async (Client c) =>
            {
                for (int i = 0; i < 3; i++)
                {
                    await c.ExpectAsync("Name: ");
                    await c.SendAsync("ronny");
                    await c.ExpectAsync("Password: ");
                    await c.SendAsync("wrong");
                }

                await c.ExpectAsync("Too many tries.");
            });
        }

        [Fact]
        public async Task Systems_ListsTheRoutes()
        {
            await RunLoggedInAsync(async (Client c) =>
            {
                await c.SendAsync("systems");
                string text = await c.ExpectAsync("> ");
                Assert.Contains("100     -        yes  hdlc:1", text);
                Assert.Contains("102     100      no", text);
            });
        }

        [Fact]
        public async Task Status_Who_AndAbbreviations()
        {
            await RunLoggedInAsync(async (Client c) =>
            {
                await c.SendAsync("st");
                Assert.Contains("System 19999, 1 console user(s), 1 of 2 route(s) up", await c.ExpectAsync("> "));

                await c.SendAsync("w");
                Assert.Contains("ronny", await c.ExpectAsync("> "));

                await c.SendAsync("s");
                Assert.Contains("Ambiguous command: s", await c.ExpectAsync("> "));

                await c.SendAsync("frobnicate");
                Assert.Contains("No such command: frobnicate", await c.ExpectAsync("> "));
            });
        }

        [Fact]
        public async Task Connect_SaysItIsNotBuiltYet()
        {
            await RunLoggedInAsync(async (Client c) =>
            {
                await c.SendAsync("connect 100");
                Assert.Contains("connect is not built yet.", await c.ExpectAsync("> "));
            });
        }

        [Fact]
        public async Task Quit_SaysGoodbyeAndTheUserIsGone()
        {
            XmsgConsole console = NewConsole();
            await RunAsync(console, async (Client c) =>
            {
                await LogInAsync(c);
                Assert.Equal(1, console.UserCount);
                await c.SendAsync("quit");
                await c.ExpectAsync("Goodbye.");
            });

            Assert.Equal(0, console.UserCount);
        }

        [Fact]
        public async Task Node_StartsTheConsole_OnItsPort()
        {
            await WithNodeAsync((string user, string password) => user == "ronny" && password == "secret", async (int port) =>
            {
                using TcpClient tcp = await ConnectWhenOpenAsync(port);
                NetworkStream stream = tcp.GetStream();
                await stream.WriteAsync(new byte[] { 0xFF, 0xFD, 0x01, 0xFF, 0xFD, 0x03 });
                Client c = new Client(stream);
                await c.ExpectAsync("RetroServer XMSG console, system 19998");
                await LogInAsync(c);
                await c.SendAsync("status");
                Assert.Contains("System 19998, 1 console user(s)", await c.ExpectAsync("> "));
            });
        }

        [Fact]
        public async Task Node_WithoutALoginCheck_StartsNoConsole()
        {
            await WithNodeAsync(null, async (int port) =>
            {
                // Give the node time to have started a console if it were going to.
                await Task.Delay(1000);
                using TcpClient tcp = new TcpClient();
                await Assert.ThrowsAnyAsync<SocketException>(() => tcp.ConnectAsync(IPAddress.Loopback, port));
            });
        }

        private delegate Task PortScript(int port);

        private static async Task WithNodeAsync(XmsgConsole.LoginCheck? login, PortScript script)
        {
            HubServer hub = new HubServer(IPAddress.Loopback, 0);
            hub.Start();
            string state = Path.Combine(Path.GetTempPath(), "xmsg-console-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(state);
            int consolePort = FreePort();
            XmsgNodeService service = new XmsgNodeService(
                new XmsgNodeServiceOptions
                {
                    SystemNumber = 19998,
                    PeerSystemNumber = 102,
                    Ethernet = "tcp:127.0.0.1:" + hub.Port,
                    PluginPort = FreePort(),
                    StateDirectory = state,
                    ConsolePort = consolePort,
                    ConsoleLogin = login,
                },
                null);
            try
            {
                await service.StartAsync(CancellationToken.None);
                await script(consolePort);
            }
            finally
            {
                await service.StopAsync(CancellationToken.None);
                service.Dispose();
                hub.Stop();
                Directory.Delete(state, true);
            }
        }

        private static async Task<TcpClient> ConnectWhenOpenAsync(int port)
        {
            DateTime until = DateTime.UtcNow + Wait;
            while (true)
            {
                TcpClient tcp = new TcpClient();
                try
                {
                    await tcp.ConnectAsync(IPAddress.Loopback, port);
                    return tcp;
                }
                catch (SocketException) when (DateTime.UtcNow < until)
                {
                    tcp.Dispose();
                    await Task.Delay(50);
                }
            }
        }

        private static int FreePort()
        {
            TcpListener probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            return port;
        }

        private delegate Task ClientScript(Client client);

        private static XmsgConsole NewConsole()
        {
            return new XmsgConsole(
                19999,
                (string user, string password) => user == "ronny" && password == "secret",
                () => TwoRoutes,
                () => new DateTime(2026, 12, 7, 18, 30, 0));
        }

        private static Task RunAsync(ClientScript script)
        {
            return RunAsync(NewConsole(), script);
        }

        private static Task RunLoggedInAsync(ClientScript script)
        {
            return RunAsync(NewConsole(), async (Client c) =>
            {
                await LogInAsync(c);
                await script(c);
            });
        }

        private static async Task LogInAsync(Client c)
        {
            await c.ExpectAsync("Name: ");
            await c.SendAsync("ronny");
            await c.ExpectAsync("Password: ");
            await c.SendAsync("secret");
            await c.ExpectAsync("> ");
        }

        private static async Task RunAsync(XmsgConsole console, ClientScript script)
        {
            using CancellationTokenSource stop = new CancellationTokenSource(Wait);
            using TelnetListener listener = new TelnetListener(
                IPAddress.Loopback, 0, (TelnetServerConnection conn, CancellationToken ct) => console.RunAsync(conn, ct), 4);
            listener.Start();
            Task run = listener.RunAsync(stop.Token);

            using (TcpClient tcp = new TcpClient())
            {
                await tcp.ConnectAsync(listener.LocalEndPoint, stop.Token);
                NetworkStream stream = tcp.GetStream();

                // Agree to the server's WILL ECHO and WILL SUPPRESS-GO-AHEAD, so it echoes.
                await stream.WriteAsync(new byte[] { 0xFF, 0xFD, 0x01, 0xFF, 0xFD, 0x03 }, stop.Token);
                await script(new Client(stream));

                // The user may still be logged in; closing the socket ends the session.
            }

            // Let the session see the closed socket before stopping.
            stop.CancelAfter(TimeSpan.FromMilliseconds(500));
            await run.WaitAsync(Wait);
        }

        // The test's end of the connection: sends lines and waits for text.
        private sealed class Client
        {
            private readonly NetworkStream _stream;
            private readonly StringBuilder _seen = new StringBuilder();
            private int _consumed;

            public Client(NetworkStream stream)
            {
                _stream = stream;
            }

            public async Task SendAsync(string line)
            {
                await _stream.WriteAsync(Encoding.ASCII.GetBytes(line + "\r\n"));
            }

            // Reads until the text appears after what earlier calls consumed; returns everything up to
            // and including it.
            public async Task<string> ExpectAsync(string wanted)
            {
                using CancellationTokenSource timeout = new CancellationTokenSource(Wait);
                byte[] buffer = new byte[512];
                while (true)
                {
                    int at = _seen.ToString().IndexOf(wanted, _consumed, StringComparison.Ordinal);
                    if (at >= 0)
                    {
                        int end = at + wanted.Length;
                        string text = _seen.ToString(_consumed, end - _consumed);
                        _consumed = end;
                        return text;
                    }

                    int n = await _stream.ReadAsync(buffer, timeout.Token);
                    if (n == 0)
                    {
                        throw new InvalidOperationException("closed before '" + wanted + "'; saw: " + _seen);
                    }

                    for (int i = 0; i < n; i++)
                    {
                        _seen.Append((char)buffer[i]);
                    }
                }
            }
        }
    }
}
