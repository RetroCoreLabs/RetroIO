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
    }
}
