//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using RetroIO.Protocols.Telnet;
using RetroIO.Protocols.Xmsg.Fa;
using RetroIO.Protocols.Xmsg.Hub;
using RetroIO.Protocols.Xmsg.Plugins.Server;
using RetroIO.Telemetry;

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
        public async Task Connect_WithoutAGateway_SaysItCannot()
        {
            await RunLoggedInAsync(async (Client c) =>
            {
                await c.SendAsync("connect 100");
                Assert.Contains("This console cannot connect to machines.", await c.ExpectAsync("> "));

                // Since names are accepted (2026-12-09), a word is looked up in the name table, which is empty here.
                await c.SendAsync("connect x");
                Assert.Contains("No machine is named x", await c.ExpectAsync("> "));

                await c.SendAsync("connect");
                Assert.Contains("Use: connect N", await c.ExpectAsync("> "));
            });
        }

        [Fact]
        public async Task Connect_ByNameOrNumber_PicksTheNameTheLetterCarries()
        {
            XmsgTadGateway gateway = new XmsgTadGateway(19999);
            XmsgConsole console = NewConsole();
            Assert.True(XmsgRemoteNames.TryParse("ARCHIVE:102, D102:102", out XmsgRemoteNames names, out _));
            console.RemoteNames = names;
            System.Collections.Generic.List<string> opened = new System.Collections.Generic.List<string>();
            console.Opener = (ushort machine, string name, string user) =>
            {
                opened.Add(machine.ToString(System.Globalization.CultureInfo.InvariantCulture) + "=" + name);
                return gateway.Open(machine, name, user);
            };

            await RunAsync(console, async (Client c) =>
            {
                await LogInAsync(c);
                string[] typed = { "connect archive", "connect d102", "connect 102", "connect 100" };
                for (int i = 0; i < typed.Length; i++)
                {
                    await c.SendAsync(typed[i]);
                    await c.ExpectAsync("Ctrl+] returns to the menu.");
                    await c.SendRawAsync(new byte[] { 0x1D });
                    await c.ExpectAsync("Back in the menu.");
                    await c.ExpectAsync("> ");
                }
            });

            // A name is looked up without regard to case and sent as written in the table; a number takes the
            // machine's first name, and a machine with none is named D and its number.
            Assert.Equal(new[] { "102=ARCHIVE", "102=D102", "102=ARCHIVE", "100=D100" }, opened.ToArray());
        }

        [Fact]
        public async Task Connect_AnUnknownName_IsRefusedHere_AndNothingIsOpened()
        {
            XmsgConsole console = NewConsole();
            Assert.True(XmsgRemoteNames.TryParse("ARCHIVE:102", out XmsgRemoteNames names, out _));
            console.RemoteNames = names;
            int opened = 0;
            console.Opener = (ushort machine, string name, string user) =>
            {
                opened++;
                return new XmsgTadGateway(19999).Open(machine, name, user);
            };

            await RunAsync(console, async (Client c) =>
            {
                await LogInAsync(c);
                await c.SendAsync("connect NOSUCH");
                Assert.Contains("No machine is named NOSUCH", await c.ExpectAsync("> "));
            });

            Assert.Equal(0, opened);
        }

        [Fact]
        public async Task Connect_ToAMachineWithNoLink_TellsTheUser_AndReturnsToTheMenu()
        {
            await WithGatewayAsync(linkTo100: false, async (Client c) =>
            {
                await c.SendAsync("connect 100");
                string text = await c.ExpectAsync("The session has ended.");
                Assert.Contains("Cannot reach machine 100", text);
                await c.ExpectAsync("> ");
            });
        }

        /// <summary>
        /// C7 (Ronny, 2026-12-12): a machine that never answers the connect letter (link down, its XMSG not running, or
        /// whatever else keeps it quiet) used to leave the user waiting for ever. Now the console says so after its time
        /// limit and returns to the menu.
        /// </summary>
        [Fact]
        public async Task Connect_ToASilentMachine_SaysSoAfterTheTimeLimit_AndReturnsToTheMenu()
        {
            await WithGatewayAsync(linkTo100: true, async (Client c) =>
            {
                await c.SendAsync("connect 100");
                string text = await c.ExpectAsync("> ");
                Assert.Contains("did not answer within 1 s", text);
            }, answerTimeout: TimeSpan.FromSeconds(1));
        }

        /// <summary>
        /// C7 (Ronny, 2026-12-12): the machine's XROUT hands the connect letter back with a status over the service byte
        /// (for example XRBUS when no terminal is free). The user gets the status in ND's words at once, not a hang.
        /// </summary>
        [Fact]
        public async Task Connect_TheLetterComesBack_TheUserIsToldWhy()
        {
            await WithGatewayAsync(linkTo100: true, async (Client c) =>
            {
                await c.SendAsync("connect 100");
                string text = await c.ExpectAsync("> ");
                Assert.Contains("XRBUS (30): Service points busy", text);
            }, sent: (XmsgFrame frame, XmsgTadGateway gateway, RetroIO.Protocols.Xmsg.Node.Services.XmsgServerHost node) =>
            {
                // The connect letter, returned as XROUT returns it: the same bytes with the status in the service byte,
                // to the port that sent it.
                byte[] whole = frame.ToArray();
                byte[] body = frame.GetBodyBytes();
                if (body.Length < 2 || body[1] != FaConnectLetter.XsletService)
                {
                    return;
                }

                whole[whole.Length - body.Length + 1] = (byte)XroutError.XRBUS;
                XmsgFrame back = XmsgFrame.Parse(whole);
                ushort ours = back.SubHeader!.SourcePort;
                back.SubHeader.SourcePort = back.SubHeader.DestinationPort;
                back.SubHeader.DestinationPort = ours;
                gateway.Handle(back, node);
            });
        }

        [Fact]
        public async Task Connect_CtrlRightBracket_ClosesTheSession_AndReturnsToTheMenu()
        {
            XmsgTadGateway? used = null;
            await WithGatewayAsync(linkTo100: true, async (Client c) =>
            {
                await c.SendAsync("connect 100");
                await c.ExpectAsync("Ctrl+] returns to the menu.");
                await c.SendRawAsync(new byte[] { 0x1D });
                await c.ExpectAsync("Back in the menu.");
                await c.ExpectAsync("> ");
            }, (XmsgTadGateway g) => used = g);

            Assert.NotNull(used);
            Assert.Equal(0, used!.SessionCount);
        }

        [Fact]
        public async Task Connect_ATypedLine_GoesWithItsReturn_AndABlankLineIsAReturn()
        {
            // MEASURED: a real CONNECT-TO sends the typed name and its Return in one letter, "sys" + CR as
            // F3 F9 F3 8D (NDInsight captures ARCHIVE-2026-07/conn-to-d102-from-100.pcapng frame 706). Without
            // the Return SINTRAN waits for ever at ENTER, and a blank password line sent nothing at all
            // (live on retroserver's D100 copy, 2026-12-09). The machine has not granted input here, so the
            // typed bytes stay counted as waiting.
            GatewaySession? opened = null;
            RetroIO.Protocols.Xmsg.Node.Services.XmsgServerHost node = new RetroIO.Protocols.Xmsg.Node.Services.XmsgServerHost(19999);
            Assert.True(node.OpenLink(100));
            XmsgTadGateway gateway = new XmsgTadGateway(19999);
            XmsgConsole console = NewConsole();
            console.Opener = (ushort machine, string name, string user) =>
            {
                opened = gateway.Open(machine, name, user);
                return opened;
            };

            using CancellationTokenSource stop = new CancellationTokenSource();
            Task pump = Task.Run(async () =>
            {
                while (!stop.IsCancellationRequested)
                {
                    gateway.DrainPending(node);
                    await Task.Delay(10);
                }
            });

            try
            {
                await RunAsync(console, async (Client c) =>
                {
                    await LogInAsync(c);
                    await c.SendAsync("connect 100");
                    await c.ExpectAsync("Ctrl+] returns to the menu.");
                    await c.SendAsync("SYS");
                    await WaitForPendingAsync(() => opened, 4);
                    await c.SendAsync(string.Empty);
                    await WaitForPendingAsync(() => opened, 5);
                    await c.SendRawAsync(new byte[] { 0x1D });
                    await c.ExpectAsync("Back in the menu.");
                });
            }
            finally
            {
                stop.Cancel();
                await pump;
            }
        }

        private delegate GatewaySession? SessionSource();

        // Waits, with a deadline, until the session holds the expected number of typed bytes.
        private static async Task WaitForPendingAsync(SessionSource source, int expected)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(5);
            int seen = -1;
            while (DateTime.UtcNow < deadline)
            {
                GatewaySession? session = source();
                seen = session != null ? session.PendingInputLength : -1;
                if (seen == expected)
                {
                    return;
                }

                await Task.Delay(10);
            }

            Assert.Fail("typed bytes waiting: expected " + expected + ", saw " + seen);
        }

        private delegate void GatewaySeen(XmsgTadGateway gateway);

        // A console whose connect goes through a gateway on a stand-in node; a loop plays the node's
        // thread and drains the gateway.
        private delegate void FrameSent(XmsgFrame frame, XmsgTadGateway gateway, RetroIO.Protocols.Xmsg.Node.Services.XmsgServerHost node);

        private static async Task WithGatewayAsync(bool linkTo100, ClientScript script, GatewaySeen? seen = null, FrameSent? sent = null, TimeSpan? answerTimeout = null)
        {
            RetroIO.Protocols.Xmsg.Node.Services.XmsgServerHost node = new RetroIO.Protocols.Xmsg.Node.Services.XmsgServerHost(19999);
            if (linkTo100)
            {
                Assert.True(node.OpenLink(100));
            }

            XmsgTadGateway gateway = new XmsgTadGateway(19999);
            seen?.Invoke(gateway);
            XmsgConsole console = NewConsole();
            console.Opener = (ushort machine, string name, string user) => gateway.Open(machine, name, user);
            if (answerTimeout.HasValue)
            {
                console.ConnectAnswerTimeout = answerTimeout.Value;
            }

            using CancellationTokenSource stop = new CancellationTokenSource();
            Task pump = Task.Run(async () =>
            {
                while (!stop.IsCancellationRequested)
                {
                    System.Collections.Generic.IReadOnlyList<XmsgFrame> frames = gateway.DrainPending(node);
                    for (int i = 0; sent != null && i < frames.Count; i++)
                    {
                        sent(frames[i], gateway, node);
                    }

                    await Task.Delay(10);
                }
            });

            try
            {
                await RunAsync(console, async (Client c) =>
                {
                    await LogInAsync(c);
                    await script(c);
                });
            }
            finally
            {
                stop.Cancel();
                await pump;
            }

            // The close was queued before the menu came back; one more drain carries it.
            gateway.DrainPending(node);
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
        public async Task Node_Connect_GoesThroughTheNodesGateway()
        {
            await WithNodeAsync((string user, string password) => user == "ronny" && password == "secret", async (int port) =>
            {
                using TcpClient tcp = await ConnectWhenOpenAsync(port);
                NetworkStream stream = tcp.GetStream();
                await stream.WriteAsync(new byte[] { 0xFF, 0xFD, 0x01, 0xFF, 0xFD, 0x03 });
                Client c = new Client(stream);
                await LogInAsync(c);

                // Machine 5 is on no route: only the node's own loop, draining the gateway, can say so.
                await c.SendAsync("connect 5");
                string text = await c.ExpectAsync("The session has ended.");
                Assert.Contains("No route to machine 5", text);
            });
        }

        [Fact]
        public async Task Node_WithoutALoginCheck_StartsNoConsole()
        {
            await WithNodeAsync(null, async (XmsgNodeService service) =>
            {
                // The node decides about the console once, right after its program port opens, and logs why it did
                // not start one. Wait for that line, then check no console port was ever reported.
                await service.ProgramPortOpened.WaitAsync(Wait);
                Stopwatch waited = Stopwatch.StartNew();
                bool said = false;
                while (!said)
                {
                    List<TelemetryLogRecord> log = new List<TelemetryLogRecord>();
                    service.Telemetry.CollectLog(0, log);
                    for (int i = 0; i < log.Count; i++)
                    {
                        said |= log[i].Message.Contains("the console is not started", StringComparison.Ordinal);
                    }

                    Assert.True(said || waited.Elapsed < Wait, "the node never said it left the console off");
                    if (!said)
                    {
                        await Task.Delay(20);
                    }
                }

                Assert.False(service.ConsolePortOpened.IsCompleted, "the node opened a console without a login check");
            });
        }

        private delegate Task PortScript(int port);

        private delegate Task NodeScript(XmsgNodeService service);

        private static Task WithNodeAsync(XmsgConsole.LoginCheck? login, PortScript script)
        {
            return WithNodeAsync(login, async (XmsgNodeService service) =>
            {
                // The console listens on a port the system picks when the node binds it (ConsoleAnyPort); a port
                // taken as free beforehand could be taken by another test process before the bind.
                int port = await service.ConsolePortOpened.WaitAsync(Wait);
                await script(port);
            });
        }

        private static async Task WithNodeAsync(XmsgConsole.LoginCheck? login, NodeScript script)
        {
            HubServer hub = new HubServer(IPAddress.Loopback, 0);
            hub.Start();
            string state = Path.Combine(Path.GetTempPath(), "xmsg-console-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(state);
            XmsgNodeService service = new XmsgNodeService(
                new XmsgNodeServiceOptions
                {
                    SystemNumber = 19998,
                    PeerSystemNumber = 102,
                    Ethernet = "tcp:127.0.0.1:" + hub.Port,
                    PluginPort = 0,
                    StateDirectory = state,
                    ConsoleAnyPort = true,
                    ConsoleLogin = login,
                },
                null);
            try
            {
                await service.StartAsync(CancellationToken.None);
                await script(service);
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

            public async Task SendRawAsync(byte[] bytes)
            {
                await _stream.WriteAsync(bytes);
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
