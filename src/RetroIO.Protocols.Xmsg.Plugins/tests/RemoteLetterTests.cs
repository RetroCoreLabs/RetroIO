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

using Grpc.Net.Client;

using RetroIO.Protocols.Xmsg.Api;
using RetroIO.Protocols.Xmsg.Api.Node;
using RetroIO.Protocols.Xmsg.Hub;
using RetroIO.Protocols.Xmsg.Plugins.Client;
using RetroIO.Protocols.Xmsg.Plugins.Server;
using RetroIO.Telemetry;
using RetroIO.Tools.XmsgEcho;

using Xunit;

namespace RetroIO.Protocols.Xmsg.Plugins.Tests
{
    /// <summary>
    /// A program's letter to a name on ANOTHER machine (XSLET with a system name), sent through the
    /// program port and out of the node as a datagram.
    /// </summary>
    /// <remarks>
    /// The expected wire form is D100's own letter to <c>*FA-SERVER</c> on D102 (NDInsight
    /// <c>SINTRAN/XMSG/DOC/captures/XMSG-DEGRADE-2026-08-24/segment.pcap</c>, frame 146): to port 0
    /// of the remote machine, from the sending task's own port, frame flags 86, role E4, and the
    /// body <c>serial 41 len | FF n name | FE n system</c> followed by the data.
    /// </remarks>
    public sealed class RemoteLetterTests
    {
        private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

        /// <summary>
        /// The letter leaves the node byte for byte in the shape a real SINTRAN sends.
        /// </summary>
        /// <returns>
        /// A task that completes when the test is done.
        /// </returns>
        [Fact]
        public async Task LetterToAnotherMachine_LeavesAsTheRealWireForm()
        {
            await using XmsgEchoProgramTests.InMemoryNode node = await XmsgEchoProgramTests.InMemoryNode.StartAsync();
            node.Host.FindSystem = (string name) => name == "D100" ? (ushort)100 : (ushort?)null;
            // Called on the pump thread, which owns the node.
            node.Host.OpenLink = (ushort machine) => node.Node.OpenLink(machine);
            await using PluginConnection plugin = await PluginConnection.ConnectAsync(node.Channel, "letters", "1");

            XmsgMagicNumber me = OpenPort(plugin);
            XroutError sent = plugin.Names.SendLetter("CHAT-TRUNK", "D100", 0x1B, me, Encoding.ASCII.GetBytes("HI"));
            Assert.Equal(XroutError.XRSOK, sent);

            XmsgFrame? frame = await node.WaitForFrameAsync(Patience);
            Assert.NotNull(frame);
            Assert.Equal(100, frame!.Header.DestinationNode);
            Assert.Equal(100, frame.SubHeader!.DestinationSystem);
            Assert.Equal(0, frame.SubHeader.DestinationPort);
            Assert.Equal(102, frame.SubHeader.SourceSystem);
            Assert.Equal(me.PortWord, frame.SubHeader.SourcePort);
            Assert.Equal(0x86, frame.SubHeader.FrameFlags);
            Assert.Equal(0xE4, frame.SubHeader.Role);

            byte[] raw = frame.ToArray();
            byte[] body = raw.AsSpan(28).ToArray();
            byte[] expected = new byte[]
            {
                0x1B, 0x41, 0x00, 0x12,
                0xFF, 0x0A, (byte)'C', (byte)'H', (byte)'A', (byte)'T', (byte)'-', (byte)'T', (byte)'R', (byte)'U', (byte)'N', (byte)'K',
                0xFE, 0x04, (byte)'D', (byte)'1', (byte)'0', (byte)'0',
                (byte)'H', (byte)'I',
            };
            Assert.Equal(expected, body);

            // XMCSM is the body length, in the SINTRAN header and the sub-header alike.
            Assert.Equal(expected.Length, (raw[10] << 8) | raw[11]);
            Assert.Equal(expected.Length, (raw[26] << 8) | raw[27]);
        }

        /// <summary>
        /// A letter with parameters in its header (feature <c>letter-parameters</c>) leaves the node as exactly the
        /// APPEND-REMOTE-BATCH letter RetroIO builds against the captured one: every parameter counted in the header's
        /// length.
        /// </summary>
        /// <returns>
        /// A task that completes when the test is done.
        /// </returns>
        [Fact]
        public async Task LetterWithHeaderParameters_LeavesAsTheBatchLetter()
        {
            await using XmsgEchoProgramTests.InMemoryNode node = await XmsgEchoProgramTests.InMemoryNode.StartAsync();
            node.Host.FindSystem = (string name) => name == "D100" ? (ushort)100 : (ushort?)null;
            node.Host.OpenLink = (ushort machine) => node.Node.OpenLink(machine);
            await using PluginConnection plugin = await PluginConnection.ConnectAsync(node.Channel, "letters", "1");
            Assert.Contains("letter-parameters", plugin.NodeFeatures);

            byte[] whole = XftraRequests.AppendRemoteBatch(0x1B, "D100", "SYSTEM", "JOB:BATC", "ARBOUT:SYMB", null).ToArray();
            byte[] plain = XroutLetter.Build(0x1B, XftraRequests.ServerName, "D100", ReadOnlySpan<byte>.Empty);
            int dataAt = XroutLetter.UserDataOffset(whole);
            byte[] parameters = whole.AsSpan(plain.Length, dataAt - plain.Length).ToArray();

            XmsgMagicNumber me = OpenPort(plugin);
            Assert.Equal(XroutError.XRSOK, plugin.Names.SendLetter(XftraRequests.ServerName, "D100", 0x1B, me, parameters, whole.AsSpan(dataAt)));

            XmsgFrame? frame = await node.WaitForFrameAsync(Patience);
            Assert.NotNull(frame);
            Assert.Equal(whole, frame!.ToArray().AsSpan(28).ToArray());
        }

        /// <summary>
        /// A letter to another machine with serial 0 is refused with XRIIV, and nothing is sent.
        /// </summary>
        /// <returns>
        /// A task that completes when the test is done.
        /// </returns>
        /// <remarks>
        /// MEASURED 2026-12-09 on a copy of D100: the same letter to <c>*FA-SERVER</c> was answered with serial
        /// <c>1B</c> and never answered with serial 0, so sending one would only make the program wait forever.
        /// </remarks>
        [Fact]
        public async Task LetterWithSerialZero_IsRefused()
        {
            await using XmsgEchoProgramTests.InMemoryNode node = await XmsgEchoProgramTests.InMemoryNode.StartAsync();
            node.Host.FindSystem = (string name) => name == "D100" ? (ushort)100 : (ushort?)null;
            node.Host.OpenLink = (ushort machine) => node.Node.OpenLink(machine);
            await using PluginConnection plugin = await PluginConnection.ConnectAsync(node.Channel, "letters", "1");

            XmsgMagicNumber me = OpenPort(plugin);
            Assert.Equal(XroutError.XRIIV, plugin.Names.SendLetter("CHAT-TRUNK", "D100", 0, me, Encoding.ASCII.GetBytes("HI")));
            Assert.Null(await node.WaitForFrameAsync(TimeSpan.FromMilliseconds(300)));
        }

        /// <summary>
        /// A machine name nobody knows is refused with XRUNN, and nothing is sent.
        /// </summary>
        /// <returns>
        /// A task that completes when the test is done.
        /// </returns>
        [Fact]
        public async Task LetterToAnUnknownMachine_IsRefused()
        {
            await using XmsgEchoProgramTests.InMemoryNode node = await XmsgEchoProgramTests.InMemoryNode.StartAsync();
            node.Host.FindSystem = (string name) => name == "D100" ? (ushort)100 : (ushort?)null;
            await using PluginConnection plugin = await PluginConnection.ConnectAsync(node.Channel, "letters", "1");

            XmsgMagicNumber me = OpenPort(plugin);
            Assert.Equal(XroutError.XRUNN, plugin.Names.SendLetter("CHAT-TRUNK", "D999", 0x1B, me, Encoding.ASCII.GetBytes("HI")));
            Assert.Null(await node.WaitForFrameAsync(TimeSpan.FromMilliseconds(300)));
        }

        /// <summary>
        /// The node's own machine name means "here": the letter goes to the local name table.
        /// </summary>
        /// <returns>
        /// A task that completes when the test is done.
        /// </returns>
        [Fact]
        public async Task LetterToOwnMachineName_StaysLocal()
        {
            await using XmsgEchoProgramTests.InMemoryNode node = await XmsgEchoProgramTests.InMemoryNode.StartAsync();
            node.Host.FindSystem = (string name) => name == "D102" ? (ushort)102 : (ushort?)null;
            await using PluginConnection plugin = await PluginConnection.ConnectAsync(node.Channel, "letters", "1");

            XmsgMagicNumber me = OpenPort(plugin);
            Assert.Equal(XroutError.XRUNN, plugin.Names.SendLetter("NOBODY", "D102", 0x1B, me, Encoding.ASCII.GetBytes("HI")));
            Assert.Null(await node.WaitForFrameAsync(TimeSpan.FromMilliseconds(300)));
        }

        /// <summary>
        /// Two nodes on one hub, each with its program port on TCP. A program on the first node sends a letter to
        /// XECHO, a program on the second node, naming the second machine; XECHO gets it and its PONG comes back
        /// to the sending program's own port.
        /// </summary>
        /// <returns>
        /// A task that completes when the test is done.
        /// </returns>
        /// <remarks>
        /// The second machine's name is the one the first node's name table gives it, "D" + its number
        /// (HostedNameTable.DefaultSystemName). Both nodes are ours: this proves the two ends agree with each other,
        /// not with SINTRAN. The live test ProgramLetterToFaServerOnD100_IsAnswered is the check against a real machine.
        /// </remarks>
        [Fact]
        public async Task LetterToAProgramOnASecondNode_IsAnsweredOverTheProgramPorts()
        {
            HubServer hub = new HubServer(IPAddress.Loopback, 0);
            hub.Start();
            string stateA = Path.Combine(Path.GetTempPath(), "xmsg-letter-a-" + Guid.NewGuid().ToString("N"));
            string stateB = Path.Combine(Path.GetTempPath(), "xmsg-letter-b-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stateA);
            Directory.CreateDirectory(stateB);
            XmsgNodeService nodeA = new XmsgNodeService(
                new XmsgNodeServiceOptions
                {
                    SystemNumber = 19998,
                    PeerSystemNumber = 19997,
                    Ethernet = "tcp:127.0.0.1:" + hub.Port,
                    PluginPort = 0,
                    StateDirectory = stateA,
                },
                null);
            XmsgNodeService nodeB = new XmsgNodeService(
                new XmsgNodeServiceOptions
                {
                    SystemNumber = 19997,
                    PeerSystemNumber = 19998,
                    Ethernet = "tcp:127.0.0.1:" + hub.Port,
                    PluginPort = 0,
                    StateDirectory = stateB,
                },
                null);
            try
            {
                await nodeA.StartAsync(CancellationToken.None);
                await nodeB.StartAsync(CancellationToken.None);

                // Port 0 above: the system picks each node's program port when the node binds it, and the node says
                // which. A port taken as free beforehand could be taken by another test process before the bind.
                int portA = await nodeA.ProgramPortOpened.WaitAsync(Patience);
                int portB = await nodeB.ProgramPortOpened.WaitAsync(Patience);
                using GrpcChannel channelA = GrpcChannel.ForAddress("http://127.0.0.1:" + portA);
                using GrpcChannel channelB = GrpcChannel.ForAddress("http://127.0.0.1:" + portB);

                await using PluginConnection echoSide = await ConnectWhenOpenAsync(channelB, "xecho");
                StringWriter echoLines = new StringWriter();
                XechoServer echo = new XechoServer(echoSide.Kernel, echoSide.Names, echoLines);
                Assert.Equal(XroutError.XRSOK, echo.Open("XECHO"));

                await using PluginConnection sender = await ConnectWhenOpenAsync(channelA, "letters");
                XmsgPortNumber port;
                Assert.False(sender.Kernel.OpenPort(out port).IsError);
                XmsgMagicNumber me;
                Assert.False(sender.Kernel.ConvertPortToMagic(port, out me).IsError);

                Assert.Equal(XroutError.XRSOK, sender.Names.SendLetter("XECHO", "D19997", 0x1B, me, Encoding.ASCII.GetBytes("PING 5")));

                string? answer = null;
                string answerKind = "nothing";
                byte[] got = new byte[300];
                Stopwatch waited = Stopwatch.StartNew();
                while (answer == null && waited.Elapsed < Patience)
                {
                    echo.Poll();
                    XmsgReceiveResult arrived = sender.Kernel.Receive(port, XmsgWaitOptions.None);
                    if (arrived.Received)
                    {
                        int read;
                        sender.Kernel.Read(arrived.Message, got, 0, out read);
                        sender.Kernel.ReleaseBuffer(arrived.Message);
                        answer = Encoding.ASCII.GetString(got, 0, read);
                        answerKind = arrived.MessageType + " from 0x" + arrived.RemotePort.Value.ToString("X4")
                            + (arrived.MessageType == XmsgMessageType.XMTRE ? ", returned with " + arrived.ReturnReason : string.Empty);
                    }
                    else
                    {
                        await Task.Delay(5);
                    }
                }

                // On a failure the message says what the sender read and what both nodes logged, in order: this test
                // failed now and then in CI with nothing else to go on (BUGS.md).
                bool echoed = echoLines.ToString() == "XECHO READY\r\nXECHO GOT PING 5\r\n";
                if (!echoed || answer != "PONG 5")
                {
                    StringWriter why = new StringWriter();
                    why.WriteLine("XECHO wrote: " + echoLines.ToString().Replace("\r\n", " | "));
                    why.WriteLine("the sender read: " + answerKind + ": " + (answer ?? "(nothing)"));
                    AppendLog(why, "[node A] ", nodeA);
                    AppendLog(why, "[node B] ", nodeB);
                    Assert.Fail(why.ToString());
                }
            }
            finally
            {
                await nodeA.StopAsync(CancellationToken.None);
                nodeA.Dispose();
                await nodeB.StopAsync(CancellationToken.None);
                nodeB.Dispose();
                hub.Stop();
                Directory.Delete(stateA, true);
                Directory.Delete(stateB, true);
            }
        }

        private static void AppendLog(StringWriter output, string tag, XmsgNodeService node)
        {
            List<TelemetryLogRecord> said = new List<TelemetryLogRecord>();
            node.Telemetry.CollectLog(0, said);
            for (int i = 0; i < said.Count; i++)
            {
                output.WriteLine(tag + said[i].Message);
            }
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

        private static XmsgMagicNumber OpenPort(PluginConnection plugin)
        {
            XmsgPortNumber port;
            Assert.False(plugin.Kernel.OpenPort(out port).IsError);
            XmsgMagicNumber magic;
            Assert.False(plugin.Kernel.ConvertPortToMagic(port, out magic).IsError);
            return magic;
        }
    }
}
