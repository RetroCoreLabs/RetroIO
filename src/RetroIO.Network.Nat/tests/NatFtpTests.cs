//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using NUnit.Framework;

namespace RetroIO.Network.Nat.Tests
{
    /// <summary>
    /// Active FTP from a guest (RFC 959 PORT, RFC 2428 EPRT): the server connects back to the guest, whose address exists only inside the
    /// emulator. The FTP server is a listener of the test on 127.0.0.1, which the guest reaches as the gateway.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public sealed class NatFtpTests : NatGuestTests
    {
        private const ushort ControlPort = 40000;
        private const uint GuestStart = 5000;

        private TcpListener _listener = null!;
        private TcpClient _server = null!;
        private ushort _serverPort;
        private uint _guestNext;
        private uint _serverNext;

        /// <summary>
        /// Starts the server and logs the guest's control connection in.
        /// </summary>
        [SetUp]
        public void Connect()
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            _serverPort = (ushort)((IPEndPoint)_listener.LocalEndpoint).Port;
            _nat.Router!.FtpControlPort = _serverPort;
            GuestSpeaks();
            OpenControl();
        }

        /// <summary>
        /// Closes the server.
        /// </summary>
        [TearDown]
        public void Disconnect()
        {
            _server.Dispose();
            _listener.Dispose();
        }

        [TestCase("PORT 10,0,2,15,156,65\r\n")]
        [TestCase("port 10,0,2,15,156,65\r\n")]
        [TestCase("EPRT |1|10.0.2.15|40001|\r\n")]
        public void ServersDataConnection_ReachesTheGuest(string command)
        {
            Say("USER x\r\n" + command + "RETR a\r\n");
            Assert.That(ServerReads(), Is.EqualTo("USER x"));
            IPEndPoint place = PlaceIn(ServerReads());
            Assert.That(ServerReads(), Is.EqualTo("RETR a"));

            using TcpClient data = new TcpClient();
            data.Connect(place);
            ushort from = (ushort)((IPEndPoint)data.Client.LocalEndPoint!).Port;
            uint ours = GuestAccepts(40001, from);
            data.GetStream().Write(Encoding.ASCII.GetBytes("the file"));
            byte[] frame = WaitFor(f => IsTcp(f, NatPacket.TcpAck | NatPacket.TcpPsh) && DestinationPort(f) == 40001);
            Assert.That(Encoding.ASCII.GetString(TcpData(frame)), Is.EqualTo("the file"));

            // And the other way, as for the command STOR.
            SendTcp(40001, from, 7001, ours + 8, NatPacket.TcpAck | NatPacket.TcpPsh, 4096, Encoding.ASCII.GetBytes("from the guest"), 0);
            Assert.That(ReadExactly(data.GetStream(), 14), Is.EqualTo("from the guest"));
            Assert.That(CanConnect(place), Is.False, "one connection for one command");
        }

        [Test]
        public void CommandOverTwoPackets_IsChanged([Values(1, 4, 5, 12, 21, 22)] int first)
        {
            const string Command = "PORT 10,0,2,15,156,65\r\n";
            Say(Command.Substring(0, first));
            Say(Command.Substring(first));
            Assert.That(CanConnect(PlaceIn(ServerReads())), Is.True);
        }

        // The server is allowed to use the same port for all its data connections, 20 as a rule, and a guest can use its port again too.
        [Test]
        public void TwoFilesOneAfterTheOther_WithTheSamePorts()
        {
            int serverData = FreePort(SocketType.Stream);
            for (int i = 0; i < 2; i++)
            {
                Say("PORT 10,0,2,15,156,65\r\n");
                IPEndPoint place = PlaceIn(ServerReads());
                using Socket data = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                data.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                data.Bind(new IPEndPoint(IPAddress.Loopback, serverData));
                data.Connect(place);
                uint ours = GuestAccepts(40001, (ushort)serverData);
                data.Shutdown(SocketShutdown.Send);
                WaitFor(f => IsTcp(f, NatPacket.TcpFin | NatPacket.TcpAck) && DestinationPort(f) == 40001);
                SendTcp(40001, (ushort)serverData, 7001, ours + 1, NatPacket.TcpFin | NatPacket.TcpAck, 4096, Array.Empty<byte>(), 0);
                WaitFor(f => IsTcp(f, NatPacket.TcpAck) && DestinationPort(f) == 40001 && TcpAck(f) == 7002);
                Assert.That(data.Receive(new byte[1]), Is.Zero);
            }
        }

        // An address of another machine is not the guest's to open, and a server on another port or a wrong command is none of ours.
        [TestCase("PORT 10,0,2,16,156,65")]
        [TestCase("PORT 192,168,1,1,156,65")]
        [TestCase("PORT 10,0,2,15,156")]
        [TestCase("PORT 10,0,2,15,256,65")]
        [TestCase("PORT 10,0,2,15,0,0")]
        [TestCase("PORT 10,0,2,15,156,65,1")]
        [TestCase("PORT")]
        [TestCase("PORTABLE 1")]
        [TestCase("EPRT |2|::1|40001|")]
        [TestCase("EPRT |1|10.0.2.16|40001|")]
        [TestCase("EPRT |1|10.0.2.15|40001")]
        [TestCase("SITE PORT 10,0,2,15,156,65")]
        [TestCase("PASV")]
        public void OtherCommands_PassAsTheyAre(string command)
        {
            Say(command + "\r\n");
            Assert.That(ServerReads(), Is.EqualTo(command));
        }

        [Test]
        public void VeryLongCommand_PassesAsItIs()
        {
            string command = "PORT " + new string('1', 3000);
            Say(command.Substring(0, 1000));
            Say(command.Substring(1000, 1000));
            Say(command.Substring(2000) + "\r\n");
            Assert.That(ServerReads(), Is.EqualTo(command));
        }

        // The guest opens the data connection itself, to the address it knows for the server.
        [Test]
        public void Pasv_WorksAsBefore()
        {
            Say("PASV\r\n");
            Assert.That(ServerReads(), Is.EqualTo("PASV"));
            TcpListener data = new TcpListener(IPAddress.Loopback, 0);
            data.Start();
            try
            {
                ushort port = (ushort)((IPEndPoint)data.LocalEndpoint).Port;
                string reply = "227 Entering Passive Mode (10,0,2,2," + (port >> 8) + "," + (port & 255) + ")\r\n";
                _server.GetStream().Write(Encoding.ASCII.GetBytes(reply));
                byte[] frame = WaitFor(f => IsTcp(f, NatPacket.TcpAck | NatPacket.TcpPsh));
                Assert.That(Encoding.ASCII.GetString(TcpData(frame)), Is.EqualTo(reply));
                SendTcp(40001, port, 7000, 0, NatPacket.TcpSyn, 4096, Array.Empty<byte>(), 1024);
                WaitFor(f => IsTcp(f, NatPacket.TcpSyn | NatPacket.TcpAck) && DestinationPort(f) == 40001);
            }
            finally
            {
                data.Stop();
            }
        }

        // 127.0.0.2 is another address of this computer on Linux and Windows.
        [Test]
        public void OnlyTheServer_MayConnect()
        {
            if (OperatingSystem.IsMacOS())
            {
                Assert.Ignore("127.0.0.2 is no address here");
            }

            Say("PORT 10,0,2,15,156,65\r\n");
            IPEndPoint place = PlaceIn(ServerReads());
            using (Socket other = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
            {
                other.Bind(new IPEndPoint(IPAddress.Parse("127.0.0.2"), 0));
                other.Connect(place);
                Assert.That(Ended(other), Is.True);
            }

            using TcpClient data = new TcpClient();
            data.Connect(place);
            byte[] syn = WaitFor(f => IsTcp(f, NatPacket.TcpSyn));
            Assert.That(SourcePort(syn), Is.EqualTo((ushort)((IPEndPoint)data.Client.LocalEndPoint!).Port), "the first SYN the guest sees is the server's");
        }

        [Test]
        public void PortIsClosed_WithTheControlConnection()
        {
            Say("PORT 10,0,2,15,156,65\r\n");
            IPEndPoint place = PlaceIn(ServerReads());
            SendTcp(ControlPort, _serverPort, _guestNext, _serverNext, NatPacket.TcpRst, 4096, Array.Empty<byte>(), 0);
            Assert.That(ClosesSoon(place), Is.True);
        }

        [Test]
        public void PortIsClosed_AfterTheTimeLimit()
        {
            _nat.Router!.FtpWaitMilliseconds = 100;
            Say("PORT 10,0,2,15,156,65\r\n");
            Assert.That(ClosesSoon(PlaceIn(ServerReads())), Is.True);
        }

        [Test]
        public void OnlyTheLastPorts_StayOpen()
        {
            Say("PORT 10,0,2,15,156,65\r\n");
            IPEndPoint first = PlaceIn(ServerReads());
            for (int i = 0; i < NatRouter.MaxFtpPorts; i++)
            {
                Say("PORT 10,0,2,15,156,66\r\n");
                ServerReads();
            }

            Assert.That(CanConnect(first), Is.False);
        }

        // ── Private methods ──

        private void OpenControl()
        {
            SendTcp(ControlPort, _serverPort, GuestStart, 0, NatPacket.TcpSyn, 4096, Array.Empty<byte>(), 1024);
            _serverNext = TcpSeq(WaitFor(f => IsTcp(f, NatPacket.TcpSyn | NatPacket.TcpAck))) + 1;
            _guestNext = GuestStart + 1;
            _server = _listener.AcceptTcpClient();
            SendTcp(ControlPort, _serverPort, _guestNext, _serverNext, NatPacket.TcpAck, 4096, Array.Empty<byte>(), 0);
        }

        // The guest sends on the control connection, and gets its own count of bytes acknowledged, whatever goes to the server.
        private void Say(string text)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(text);
            SendTcp(ControlPort, _serverPort, _guestNext, _serverNext, NatPacket.TcpAck | NatPacket.TcpPsh, 4096, bytes, 0);
            _guestNext += (uint)bytes.Length;
            WaitFor(f => IsTcp(f, NatPacket.TcpAck) && TcpAck(f) == _guestNext);
        }

        // One line, without its end.
        private string ServerReads()
        {
            StringBuilder line = new StringBuilder();
            while (!line.ToString().EndsWith("\r\n", StringComparison.Ordinal))
            {
                string next = ReadExactly(_server.GetStream(), 1);
                Assert.That(next, Has.Length.EqualTo(1), "the server got only: " + line);
                line.Append(next);
            }

            return line.ToString().TrimEnd();
        }

        // Where the server is told to connect. An address outside this computer fails here: a connect to it would wait for minutes.
        private static IPEndPoint PlaceIn(string command)
        {
            bool isLong = command.StartsWith("EPRT", StringComparison.Ordinal);
            string[] parts = command.Substring(5).Split(isLong ? '|' : ',');
            IPAddress address = IPAddress.Parse(isLong ? parts[2] : string.Join('.', parts, 0, 4));
            Assert.That(address, Is.EqualTo(IPAddress.Loopback), "the address the control connection uses here, in " + command);
            return new IPEndPoint(address, isLong ? int.Parse(parts[3]) : int.Parse(parts[4]) * 256 + int.Parse(parts[5]));
        }

        // The guest answers the SYN of the data connection. Gives the next sequence number of the NAT.
        private uint GuestAccepts(ushort guestPort, ushort serverPort)
        {
            byte[] syn = WaitFor(f => IsTcp(f, NatPacket.TcpSyn));
            Assert.That(NatPacket.ReadAddress(syn.AsSpan(26)), Is.EqualTo(Gateway), "from the server as the guest knows it");
            Assert.That(NatPacket.ReadAddress(syn.AsSpan(30)), Is.EqualTo(Guest));
            Assert.That(SourcePort(syn), Is.EqualTo(serverPort));
            Assert.That(DestinationPort(syn), Is.EqualTo(guestPort));
            uint next = TcpSeq(syn) + 1;
            SendTcp(guestPort, serverPort, 7000, next, NatPacket.TcpSyn | NatPacket.TcpAck, 4096, Array.Empty<byte>(), 1024);
            WaitFor(f => IsTcp(f, NatPacket.TcpAck) && DestinationPort(f) == guestPort && TcpAck(f) == 7001);
            return next;
        }

        private static bool CanConnect(IPEndPoint place)
        {
            using Socket socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                socket.Connect(place);
                return true;
            }
            catch (SocketException)
            {
                return false;
            }
        }

        private bool Ended(Socket socket)
        {
            Stopwatch clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < WaitMilliseconds)
            {
                _nat.Poll();
                if (socket.Poll(2000, SelectMode.SelectRead))
                {
                    try
                    {
                        return socket.Receive(new byte[1]) == 0;
                    }
                    catch (SocketException)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        // Looks at the open ports of this computer, because a try to connect would use the port up.
        private bool ClosesSoon(IPEndPoint place)
        {
            Stopwatch clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < WaitMilliseconds)
            {
                _nat.Poll();
                if (Array.IndexOf(System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners(), place) < 0)
                {
                    return true;
                }

                Thread.Sleep(5);
            }

            return false;
        }
    }
}
