//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.Text;
using RetroIO.Protocols.Xmsg;
using RetroIO.Protocols.Xmsg.Node.Services;
using RetroIO.Protocols.Xmsg.Node.Tad;
using RetroIO.Protocols.Xmsg.Servers.Tad;
using Xunit;

namespace RetroIO.Protocols.Xmsg.Node.Tests
{
    /// <summary>
    /// The TAD server reads the caller's connect request (7CORQ) the way TADADM does.
    /// </summary>
    /// <remarks>
    /// The rules were READ 2026-12-07 in TADADM's code (version K, NDInsight
    /// SINTRAN/TAD/TADADM-CARVE.md section 5a2): an 18-byte request asks for one particular TAD and
    /// gets it only with the right 7PASS value and a free, existing TAD; a refusal is the 4-byte
    /// 7CORS <c>00 07 01 code</c>. Our TAD number n is told to the caller as logical unit 768 + 1 + n.
    /// </remarks>
    public sealed class TadConnectRequestTests
    {
        private const ushort ServerSystem = 19999;
        private const ushort FirstLogicalUnit = 769;

        [Fact]
        public void FullForm_RightPassword_GetsTheTadItAsksFor()
        {
            TadServer server = NewServer(out XmsgServerHost host);
            TadConnectClient client = Connect(host, 0x0211);

            // TAD 3 = logical unit 769 + 3 = 772 = 0x0304; the lowest free one would have been TAD 1.
            string reply = Hex(host.Route(client.BuildFullSessionSetup(0x00, FirstLogicalUnit + 3, 0)));

            Assert.Contains("0B020304", reply);
            Assert.Equal(1, server.SessionCount);
        }

        [Fact]
        public void FullForm_WrongPassword_IsRefusedWithCode6()
        {
            TadServer server = NewServer(out XmsgServerHost host);
            TadConnectClient client = Connect(host, 0x0211);

            string reply = Hex(host.Route(client.BuildFullSessionSetup(0x00, FirstLogicalUnit + 1, 0x1234)));

            Assert.Contains("00070106", reply);
            Assert.DoesNotContain("0705", reply);
            Assert.Equal(0, server.SessionCount);
        }

        [Fact]
        public void FullForm_NoSuchTad_IsRefusedWithCode4()
        {
            TadServer server = NewServer(out XmsgServerHost host);
            TadConnectClient client = Connect(host, 0x0211);

            // 768 is index 0, which this server never hands out; TAD numbers start at 1.
            string reply = Hex(host.Route(client.BuildFullSessionSetup(0x00, 768, 0)));

            Assert.Contains("00070104", reply);
            Assert.Equal(0, server.SessionCount);
        }

        [Fact]
        public void FullForm_TadInUse_IsRefusedWithCode5()
        {
            TadServer server = NewServer(out XmsgServerHost host);
            TadConnectClient first = Connect(host, 0x0211);
            host.Route(first.BuildSessionSetup());   // short form: TAD 1

            TadConnectClient second = Connect(host, 0x02C6);
            string reply = Hex(host.Route(second.BuildFullSessionSetup(0x00, FirstLogicalUnit + 1, 0)));

            Assert.Contains("00070105", reply);
            Assert.Equal(1, server.SessionCount);
        }

        [Fact]
        public void FullForm_PasswordIsTheServersSetting()
        {
            TadServer server = NewServer(out XmsgServerHost host);
            server.ConnectPassword = 0x1234;
            TadConnectClient client = Connect(host, 0x0211);

            string reply = Hex(host.Route(client.BuildFullSessionSetup(0x00, FirstLogicalUnit + 2, 0x1234)));

            Assert.Contains("0B020303", reply);
        }

        /// <summary>
        /// A request whose first element word is not 06 00 gets 7REJE and no TAD.
        /// </summary>
        /// <remarks>
        /// READ 2026-12-09 in Ghidra (TADADM K, 0x9861-0x9864): TADADM answers 00 FE 01 xx after the
        /// 4-byte head, xx being the second byte of the received first element.
        /// </remarks>
        [Theory]
        [InlineData(0x0B, 0x02, "00FE0102")]
        [InlineData(0x06, 0x03, "00FE0103")]
        public void NotAConnectRequest_IsAnsweredWithReje_AndGetsNoTad(byte first, byte second, string expected)
        {
            TadServer server = NewServer(out XmsgServerHost host);
            TadConnectClient client = Connect(host, 0x0211);
            XmsgFrame setup = client.BuildSessionSetup();
            byte[] body = (byte[])setup.TrailingBytes.Clone();
            body[4] = first;
            body[5] = second;
            setup.TrailingBytes = body;

            string reply = Hex(host.Route(setup));

            Assert.Contains("00000004" + expected + "|", reply);
            Assert.DoesNotContain("0705", reply);
            Assert.DoesNotContain("000701", reply);
            Assert.Equal(0, server.SessionCount);
        }

        [Fact]
        public void FullFormRequest_IsEighteenBytes()
        {
            TadConnectClient client = new TadConnectClient(100, ServerSystem, 0x0211, seed: 0x5B);

            byte[] body = client.BuildFullSessionSetup(0x00, 0x0304, 0).GetBodyBytes();

            // 4-byte head (two bytes, then the length word), then the chain.
            Assert.Equal("00000012" + "0600" + "1B00" + "1C0100" + "00" + "0B020304" + "11020000" + "FF00",
                Convert.ToHexString(body));
        }

        private static TadServer NewServer(out XmsgServerHost host)
        {
            TadServer server = new TadServer(() => new DateTime(2026, 12, 7, 10, 0, 0));
            host = new XmsgServerHost(ServerSystem);
            host.Register(server);
            return server;
        }

        private static TadConnectClient Connect(XmsgServerHost host, ushort clientPort)
        {
            TadConnectClient client = new TadConnectClient(100, ServerSystem, clientPort, seed: 0x5B);
            // TADADM's answer names its port; the client learns it there, as the real CONNECT-TO does.
            IReadOnlyList<XmsgFrame> answer = host.Route(client.BuildConnect("D19999"));
            for (int i = 0; i < answer.Count; i++)
            {
                client.NoteServerFrame(answer[i]);
            }

            return client;
        }

        private static string Hex(IReadOnlyList<XmsgFrame> frames)
        {
            StringBuilder all = new StringBuilder();
            for (int i = 0; i < frames.Count; i++)
            {
                all.Append(Convert.ToHexString(frames[i].ToArray())).Append('|');
            }

            return all.ToString();
        }
    }
}
