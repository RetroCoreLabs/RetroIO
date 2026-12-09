//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Text;
using System.Threading.Tasks;

using RetroIO.Protocols.Xmsg.Api;
using RetroIO.Protocols.Xmsg.Api.Node;
using RetroIO.Protocols.Xmsg.Plugins.Client;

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
