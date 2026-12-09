//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Collections.Generic;
using System.Threading.Tasks;

using RetroIO.Protocols.Xmsg.Node;
using RetroIO.Protocols.Xmsg.Node.Services;
using RetroIO.Protocols.Xmsg.Plugins.Server;

using Xunit;

namespace RetroIO.Protocols.Xmsg.Plugins.Tests
{
    /// <summary>
    /// The console gateway: one terminal session per console user, inside the node.
    /// </summary>
    public class XmsgTadGatewayTests
    {
        [Fact]
        public void TwoUsers_OnOneMachine_GetTheirOwnPorts_AndClosingOneKeepsTheOther()
        {
            XmsgServerHost node = new XmsgServerHost(19999);
            Assert.True(node.OpenLink(100));
            XmsgTadGateway gateway = new XmsgTadGateway(19999);
            GatewaySession a = gateway.Open(100, "ronny");
            GatewaySession b = gateway.Open(100, "guest");

            IReadOnlyList<XmsgFrame> sent = gateway.DrainPending(node);
            Assert.Equal(2, gateway.SessionCount);
            ushort first = sent[0].SubHeader!.SourcePort;
            ushort second = sent[sent.Count - 1].SubHeader!.SourcePort;
            Assert.NotEqual(first, second);
            Assert.True(gateway.OwnsPort(first));
            Assert.True(gateway.OwnsPort(second));

            // Each frame carries the node's own number, one counter for the machine: never the same twice.
            Assert.NotEqual(sent[0].Header.Flags1, sent[sent.Count - 1].Header.Flags1);

            a.Close();
            gateway.DrainPending(node);
            Assert.False(gateway.OwnsPort(first));
            Assert.True(gateway.OwnsPort(second));
            Assert.Equal(1, gateway.SessionCount);
            Assert.False(b.Completion.IsCompleted);
        }

        /// <summary>
        /// The connect letter carries the machine's name as parameter 2, <c>FE len name</c>, the way real SINTRAN
        /// sends it (capture ARCHIVE-2026-07/conn-to-d102-from-100.pcapng frame 508: <c>fe 04 "D102"</c>).
        /// </summary>
        [Fact]
        public void Open_WithAName_TheConnectLetterCarriesThatName()
        {
            XmsgServerHost node = new XmsgServerHost(19999);
            Assert.True(node.OpenLink(102));
            XmsgTadGateway gateway = new XmsgTadGateway(19999);
            gateway.Open(102, "ARCHIVE", "ronny");

            IReadOnlyList<XmsgFrame> connect = gateway.DrainPending(node);
            Assert.NotEmpty(connect);
            Assert.True(HasStringParameter(connect[0].ToArray(), 0xFE, "ARCHIVE"), "parameter 2 is FE 07 ARCHIVE");
            Assert.False(HasStringParameter(connect[0].ToArray(), 0xFE, "D102"), "no name built from the number");
        }

        [Fact]
        public void Open_WithoutAName_StillSendsDAndTheNumber()
        {
            XmsgServerHost node = new XmsgServerHost(19999);
            Assert.True(node.OpenLink(102));
            XmsgTadGateway gateway = new XmsgTadGateway(19999);
            gateway.Open(102, "ronny");

            IReadOnlyList<XmsgFrame> connect = gateway.DrainPending(node);
            Assert.True(HasStringParameter(connect[0].ToArray(), 0xFE, "D102"));
        }

        // True when the bytes hold the block: type, length, then the ASCII text.
        private static bool HasStringParameter(byte[] bytes, byte type, string text)
        {
            byte[] want = System.Text.Encoding.ASCII.GetBytes(text);
            for (int i = 0; i + 2 + want.Length <= bytes.Length; i++)
            {
                if (bytes[i] != type || bytes[i + 1] != want.Length)
                {
                    continue;
                }

                if (System.MemoryExtensions.SequenceEqual(System.MemoryExtensions.AsSpan(bytes, i + 2, want.Length), want))
                {
                    return true;
                }
            }

            return false;
        }

        [Fact]
        public void AMachineOnARoute_ThatHasNotSpokenYet_GetsALinkAndTheConnect()
        {
            XmsgServerHost node = new XmsgServerHost(19999);
            XmsgTadGateway gateway = new XmsgTadGateway(19999);
            gateway.OpenLink = (ushort machine) =>
            {
                node.OpenLink(machine);
                return true;
            };

            gateway.Open(102, "ronny");
            IReadOnlyList<XmsgFrame> connect = gateway.DrainPending(node);
            Assert.NotEmpty(connect);
            Assert.Equal(102, connect[0].Header.DestinationNode);
            Assert.Equal(1, gateway.SessionCount);
        }

        [Fact]
        public async Task AMachineOnNoRoute_IsToldPlainly_AndNothingIsSent()
        {
            XmsgServerHost node = new XmsgServerHost(19999);
            XmsgTadGateway gateway = new XmsgTadGateway(19999);
            gateway.OpenLink = (ushort machine) => false;

            GatewaySession s = gateway.Open(5, "ronny");
            Assert.Empty(gateway.DrainPending(node));
            Assert.Contains("No route to machine 5", await s.Output.Reader.ReadAsync());
            Assert.Equal(0, gateway.SessionCount);
        }

        [Fact]
        public async Task NoLink_SaysSoAndEndsTheSession()
        {
            XmsgServerHost node = new XmsgServerHost(19999);
            XmsgTadGateway gateway = new XmsgTadGateway(19999);
            GatewaySession s = gateway.Open(100, "ronny");

            Assert.Empty(gateway.DrainPending(node));
            string text = await s.Output.Reader.ReadAsync();
            Assert.Contains("Cannot reach machine 100", text);
            await s.Completion.WaitAsync(System.TimeSpan.FromSeconds(5));
            Assert.Equal(0, gateway.SessionCount);
        }

        [Fact]
        public void Open_SendsTheConnectThroughTheNode_AndOwnsThePort_UntilClosed()
        {
            XmsgServerHost node = new XmsgServerHost(19999);
            Assert.True(node.OpenLink(100));
            XmsgTadGateway gateway = new XmsgTadGateway(19999);
            GatewaySession s = gateway.Open(100, "ronny");

            IReadOnlyList<XmsgFrame> connect = gateway.DrainPending(node);
            Assert.NotEmpty(connect);
            Assert.Equal(100, connect[0].Header.DestinationNode);
            Assert.Equal(19999, connect[0].Header.SourceNode);
            ushort port = connect[0].SubHeader!.SourcePort;
            Assert.True(gateway.OwnsPort(port));
            Assert.Equal(1, gateway.SessionCount);

            // Closed before the far side named a TAD: there is no session there to hang up, so nothing is
            // sent (until 2026-12-09 a DCON went to a fixed port 0211 nobody had named), and the port is freed.
            s.Close();
            Assert.Empty(gateway.DrainPending(node));
            Assert.False(gateway.OwnsPort(port));
            Assert.Equal(0, gateway.SessionCount);
            Assert.True(s.Completion.IsCompleted);
        }

        [Fact]
        public void LogoutOnTheMachine_EndsTheSession_AndFreesThePort()
        {
            // D100's logout ladder as it reached RetroServer live on 2026-12-09: --EXIT-- with SYCN 0B, then
            // CESC 01. The session's port in the frames is replaced by the one this gateway handed out.
            XmsgServerHost node = new XmsgServerHost(19999);
            Assert.True(node.OpenLink(100));
            XmsgTadGateway gateway = new XmsgTadGateway(19999);
            GatewaySession s = gateway.Open(100, "ronny");
            IReadOnlyList<XmsgFrame> connect = gateway.DrainPending(node);
            ushort port = connect[0].SubHeader!.SourcePort;
            string ours = "4E1F" + port.ToString("X4", System.Globalization.CultureInfo.InvariantCulture);
            string exit = "2113000E4E1F0064000F01088F44210086004E1F02110064046B010800000012010C0D0A2D2D455849542D2D0D0A1302000B";
            string cesc = "2113000E4E1F0064001001088F43210086004E1F02110064046B0108000000030E0101";
            gateway.Handle(XmsgFrame.Parse(System.Convert.FromHexString(exit.Replace("4E1F0211", ours))), node);
            Assert.True(gateway.OwnsPort(port));
            Assert.False(s.Completion.IsCompleted);

            IReadOnlyList<XmsgFrame> answer = gateway.Handle(XmsgFrame.Parse(System.Convert.FromHexString(cesc.Replace("4E1F0211", ours))), node);
            Assert.NotEmpty(answer);
            Assert.False(gateway.OwnsPort(port));
            Assert.Equal(0, gateway.SessionCount);

            // The machine's last text is still there to read; after it, the output is finished.
            string text = string.Empty;
            while (s.Output.Reader.TryRead(out string? piece))
            {
                text += piece;
            }

            Assert.Contains("--EXIT--", text);
            Assert.True(s.Completion.IsCompleted);
        }
    }
}
