//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using Grpc.Net.Client;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

using RetroIO.Protocols.Xmsg.Api;
using RetroIO.Protocols.Xmsg.Api.Node;
using RetroIO.Protocols.Xmsg.Hub;
using RetroIO.Protocols.Xmsg.Node.Services;
using RetroIO.Protocols.Xmsg.Plugins.Client;
using RetroIO.Protocols.Xmsg.Plugins.Server;
using RetroIO.Tools.XmsgEcho;

using Xunit;

namespace RetroIO.Protocols.Xmsg.Plugins.Tests
{
    /// <summary>
    /// The echo program (<c>xmsg-echo</c>: XECHO and XPING) plugged into RetroServer's node over the program
    /// port - the end-to-end proof that a separate program can be an XMSG server and client through RetroServer.
    /// </summary>
    /// <remarks>
    /// These replace the plug-in tests RetroIO had while the chat lived here (moved to ndchat 2026-12-07).
    /// Three levels: the answer rules alone; two programs over a real TCP program port of a running node
    /// service; and a letter from another machine reaching XECHO off the wire and the answer leaving as a frame.
    /// </remarks>
    public sealed class XmsgEchoProgramTests
    {
        private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

        /// <summary>
        /// The answer rules of the spec: PING becomes PONG, STOP becomes STOPPED, anything else gets ERR.
        /// </summary>
        /// <param name="text">
        /// The message.
        /// </param>
        /// <param name="expected">
        /// The answer.
        /// </param>
        /// <param name="stops">
        /// Whether the server stops after it.
        /// </param>
        [Theory]
        [InlineData("PING 1", "PONG 1", false)]
        [InlineData("PING hello there", "PONG hello there", false)]
        [InlineData("STOP", "STOPPED", true)]
        [InlineData("STOPX", "ERR STOPX", false)]
        [InlineData("PING", "ERR PING", false)]
        [InlineData("", "ERR ", false)]
        public void Answer_FollowsTheSpec(string text, string expected, bool stops)
        {
            byte[] answer = new byte[XechoServer.MaxMessage + 4];
            bool stopping;
            int length = XechoServer.MakeAnswer(Encoding.ASCII.GetBytes(text), answer, out stopping);

            Assert.Equal(expected, Encoding.ASCII.GetString(answer, 0, length));
            Assert.Equal(stops, stopping);
        }

        /// <summary>
        /// XECHO and XPING as two programs on a running node, over its program port on TCP: three pings,
        /// the first by name and the rest straight to the server, then STOP ends the server.
        /// </summary>
        /// <returns>
        /// The test.
        /// </returns>
        [Fact]
        public async Task EchoAndPing_OverTheProgramPortOnTcp()
        {
            HubServer hub = new HubServer(IPAddress.Loopback, 0);
            hub.Start();
            string state = Path.Combine(Path.GetTempPath(), "xmsg-echo-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(state);
            XmsgNodeService service = new XmsgNodeService(
                new XmsgNodeServiceOptions
                {
                    SystemNumber = 19998,
                    PeerSystemNumber = 102,
                    Ethernet = "tcp:127.0.0.1:" + hub.Port,

                    // Port 0: the system picks the program port when the node binds it; the node says which. A port
                    // taken as free beforehand could be taken by another test process before the bind.
                    PluginPort = 0,
                    StateDirectory = state,
                },
                null);
            try
            {
                await service.StartAsync(CancellationToken.None);
                int programPort = await service.ProgramPortOpened.WaitAsync(Patience);
                using GrpcChannel channel = GrpcChannel.ForAddress("http://127.0.0.1:" + programPort);

                await using PluginConnection echoSide = await ConnectWhenOpenAsync(channel, "xecho");
                Assert.Equal(19998, echoSide.SystemNumber);
                StringWriter echoLines = new StringWriter();
                XechoServer echo = new XechoServer(echoSide.Kernel, echoSide.Names, echoLines);
                Assert.Equal(XroutError.XRSOK, echo.Open("XECHO"));

                // The server runs on its own thread, as it would in its own process.
                using CancellationTokenSource stop = new CancellationTokenSource();
                Task serving = Task.Run(() =>
                {
                    while (!echo.Stopped && !stop.IsCancellationRequested)
                    {
                        if (echo.Poll() == 0)
                        {
                            Thread.Sleep(2);
                        }
                    }
                });

                await using PluginConnection pingSide = await PluginConnection.ConnectAsync(channel, "xping", "1");
                StringWriter pingLines = new StringWriter();
                XpingClient ping = new XpingClient(pingSide.Kernel, pingSide.Names, pingLines);
                bool passed = await Task.Run(() => ping.Run("XECHO", 3, Patience, null));

                Assert.True(passed, pingLines.ToString());
                Assert.Equal(
                    "XPING 1 SENT\r\nXPING 1 GOT PONG 1\r\nXPING 2 SENT\r\nXPING 2 GOT PONG 2\r\n" +
                    "XPING 3 SENT\r\nXPING 3 GOT PONG 3\r\nXPING DONE\r\n",
                    pingLines.ToString());

                // STOP, sent straight to the server's magic number that the pings learned.
                await using PluginConnection stopSide = await PluginConnection.ConnectAsync(channel, "xstop", "1");
                Assert.Equal("STOPPED", await Task.Run(() => SendAndWait(stopSide, ping.Server, "STOP")));

                Task finished = await Task.WhenAny(serving, Task.Delay(Patience));
                stop.Cancel();
                Assert.Same(serving, finished);
                Assert.True(echo.Stopped);
                Assert.Equal(
                    "XECHO READY\r\nXECHO GOT PING 1\r\nXECHO GOT PING 2\r\nXECHO GOT PING 3\r\n" +
                    "XECHO GOT STOP\r\nXECHO STOPPED\r\n",
                    echoLines.ToString());
            }
            finally
            {
                await service.StopAsync(CancellationToken.None);
                service.Dispose();
                hub.Stop();
                Directory.Delete(state, true);
            }
        }

        /// <summary>
        /// A letter from a task on system 100 reaches XECHO off the wire, and the PONG leaves the node as a
        /// frame addressed back to that task.
        /// </summary>
        /// <returns>
        /// The test.
        /// </returns>
        /// <remarks>
        /// NOT VERIFIED against a machine: the frame around the letter is built by our own frame builder (the
        /// same shape as the chat's off-the-wire test, which came from the TAD connect frames).
        /// </remarks>
        [Fact]
        public async Task LetterFromAnotherMachine_IsAnsweredAsAFrame()
        {
            await using InMemoryNode node = await InMemoryNode.StartAsync();
            await using PluginConnection plugin = await PluginConnection.ConnectAsync(node.Channel, "xecho", "1");

            StringWriter lines = new StringWriter();
            XechoServer echo = new XechoServer(plugin.Kernel, plugin.Names, lines);
            Assert.Equal(XroutError.XRSOK, echo.Open("XECHO"));

            XmsgMagicNumber asker = XmsgMagicNumber.Create(100, 5, 43);
            XmsgFrame letter = new XmsgFrameBuilder()
                .Between(102, 100)
                .WithDatagramSequence(1)
                .WithProtocol(SintranProtocolId.Tad)
                .WithFlags2(0x0108)
                .WithSubHeaderControl(0x10, 0x86, 0x84)
                .WithEndpoints(102, 0, 100, asker.PortWord)
                .WithControlService(0x04000041)
                .Build();
            letter.TrailingBytes = XroutLetter.Build(123, "XECHO", Encoding.ASCII.GetBytes("PING 7"));
            node.OnPump(n => n.Route(letter));

            Stopwatch waited = Stopwatch.StartNew();
            while (echo.Answered == 0 && waited.Elapsed < Patience)
            {
                echo.Poll();
                await Task.Delay(5);
            }

            Assert.Equal(1, echo.Answered);
            Assert.Equal("XECHO READY\r\nXECHO GOT PING 7\r\n", lines.ToString());

            XmsgFrame? sent = await node.WaitForFrameAsync(Patience);
            Assert.NotNull(sent);
            Assert.Equal(100, sent!.SubHeader!.DestinationSystem);
            Assert.Equal(asker.PortWord, sent.SubHeader!.DestinationPort);

            // The data sits at offset 28 of the frame, as from a SINTRAN task.
            byte[] raw = sent.ToArray();
            Assert.Equal("PONG 7", Encoding.ASCII.GetString(raw, 28, raw.Length - 28));
        }

        private static string? SendAndWait(PluginConnection side, XmsgMagicNumber server, string text)
        {
            XmsgPortNumber port;
            Assert.False(side.Kernel.OpenPort(out port).IsError);
            byte[] data = Encoding.ASCII.GetBytes(text);
            XmsgMessageIdentifier buffer;
            Assert.False(side.Kernel.ReserveBuffer(data.Length, XmsgBufferOptions.None, out buffer).IsError);
            int written;
            side.Kernel.Write(buffer, data, 0, false, out written);
            Assert.False(side.Kernel.Send(server, port, XmsgSendFlags.Secure).IsError);

            byte[] got = new byte[300];
            Stopwatch waited = Stopwatch.StartNew();
            while (waited.Elapsed < Patience)
            {
                XmsgReceiveResult arrived = side.Kernel.Receive(port, XmsgWaitOptions.None);
                if (arrived.Received)
                {
                    int read;
                    side.Kernel.Read(arrived.Message, got, 0, out read);
                    side.Kernel.ReleaseBuffer(arrived.Message);
                    return Encoding.ASCII.GetString(got, 0, read);
                }

                Thread.Sleep(2);
            }

            return null;
        }

        private static async Task<PluginConnection> ConnectWhenOpenAsync(GrpcChannel channel, string name)
        {
            Stopwatch waited = Stopwatch.StartNew();
            while (true)
            {
                try
                {
                    return await PluginConnection.ConnectAsync(channel, name, "1");
                }
                catch (Exception) when (waited.Elapsed < Patience)
                {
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

        /// <summary>
        /// A node with the plug-in host behind an in-memory gRPC server, and one pump thread that is the only
        /// thread touching the node, as in a real node. Frames the node sends are collected.
        /// </summary>
        internal sealed class InMemoryNode : IAsyncDisposable
        {
            private readonly IHost _web;
            private readonly Thread _pump;
            private readonly CancellationTokenSource _stop;
            private readonly ConcurrentQueue<Action<XmsgServerHost>> _onPump;
            private readonly ConcurrentQueue<XmsgFrame> _frames;
            private readonly XmsgServerHost _node;
            private readonly PluginServerHost _host;

            private InMemoryNode(IHost web, XmsgServerHost node, PluginServerHost host)
            {
                _web = web;
                _node = node;
                _host = host;
                _stop = new CancellationTokenSource();
                _onPump = new ConcurrentQueue<Action<XmsgServerHost>>();
                _frames = new ConcurrentQueue<XmsgFrame>();
                TestServer server = web.GetTestServer();
                Channel = GrpcChannel.ForAddress(server.BaseAddress, new GrpcChannelOptions { HttpHandler = server.CreateHandler() });
                _pump = new Thread(PumpLoop) { IsBackground = true, Name = "node pump" };
                _pump.Start();
            }

            internal GrpcChannel Channel { get; }

            internal PluginServerHost Host => _host;

            internal XmsgServerHost Node => _node;

            internal static async Task<InMemoryNode> StartAsync()
            {
                XmsgKernelServer bridge = XmsgKernelServer.Create(102, 0x1111, "*PLUGINS", 4);
                XroutDirectory directory = new XroutDirectory();
                PluginServerHost host = new PluginServerHost(bridge, directory);
                XmsgServerHost node = new XmsgServerHost(102);
                node.Register(bridge);

                IHost web = await new HostBuilder()
                    .ConfigureWebHost(builder => builder
                        .UseTestServer()
                        .ConfigureServices(services =>
                        {
                            services.AddGrpc();
                            services.AddSingleton(host);
                        })
                        .Configure(app =>
                        {
                            app.UseRouting();
                            app.UseEndpoints(endpoints => endpoints.MapGrpcService<PluginConnectionService>());
                        }))
                    .StartAsync();

                return new InMemoryNode(web, node, host);
            }

            internal void OnPump(Action<XmsgServerHost> action)
            {
                _onPump.Enqueue(action);
            }

            internal async Task<XmsgFrame?> WaitForFrameAsync(TimeSpan patience)
            {
                Stopwatch waited = Stopwatch.StartNew();
                while (waited.Elapsed < patience)
                {
                    XmsgFrame? frame;
                    if (_frames.TryDequeue(out frame))
                    {
                        return frame;
                    }

                    await Task.Delay(5);
                }

                return null;
            }

            public async ValueTask DisposeAsync()
            {
                _stop.Cancel();
                _pump.Join();
                Channel.Dispose();
                await _web.StopAsync();
                _web.Dispose();
                _stop.Dispose();
            }

            private void PumpLoop()
            {
                while (!_stop.IsCancellationRequested)
                {
                    Action<XmsgServerHost>? action;
                    while (_onPump.TryDequeue(out action))
                    {
                        action(_node);
                    }

                    _host.Pump();

                    IReadOnlyList<XmsgFrame> frames = _node.DrainPending();
                    for (int i = 0; i < frames.Count; i++)
                    {
                        _frames.Enqueue(frames[i]);
                    }

                    Thread.Sleep(2);
                }
            }
        }
    }
}
