//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using NUnit.Framework;

namespace RetroIO.Network.Nat.Tests
{
    /// <summary>
    /// A guest made by hand on the built-in NAT: the frames it sends, and those it waits for.
    /// </summary>
    public abstract class NatGuestTests
    {
        // ── Constants ──

        private protected const uint Guest = 0x0A00020F;

        private protected const uint Gateway = 0x0A000202;

        private protected const int WaitMilliseconds = 5000;

        // ── Fields ──

        private protected static readonly byte[] GuestMac = { 0x02, 0x00, 0x00, 0x11, 0x22, 0x33 };

        private protected static readonly byte[] GatewayMac = { 0x02, 0x52, 0x43, 0x00, 0x02, 0x02 };

        private protected static readonly byte[] Broadcast = { 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF };

        private protected NatEthernetBackend _nat = null!;

        private protected List<byte[]> _received = null!;

        // ── Public methods ──

        [SetUp]
        public void SetUp()
        {
            _received = new List<byte[]>();
            _nat = new NatEthernetBackend();
            _nat.OnFrameReceived += (frame, offset, length) => _received.Add(new ReadOnlySpan<byte>(frame, offset, length).ToArray());
            _nat.Start();
        }

        [TearDown]
        public void TearDown()
        {
            _nat.Stop();
        }

        // ── Private methods ──

        // A port nobody uses on 127.0.0.1 right now.
        private protected static int FreePort(SocketType type)
        {
            using Socket s = new Socket(AddressFamily.InterNetwork, type, type == SocketType.Stream ? ProtocolType.Tcp : ProtocolType.Udp);
            s.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            return ((IPEndPoint)s.LocalEndPoint!).Port;
        }

        // The guest sends one frame (an ARP request for the gateway), so the NAT knows its
        // address and MAC, as after any real guest's first packet.
        private protected void GuestSpeaks()
        {
            byte[] frame = new byte[60];
            Ether(frame, Broadcast, 0x0806);
            Span<byte> body = frame.AsSpan(14);
            BinaryPrimitives.WriteUInt16BigEndian(body, 1);
            BinaryPrimitives.WriteUInt16BigEndian(body.Slice(2), 0x0800);
            body[4] = 6;
            body[5] = 4;
            BinaryPrimitives.WriteUInt16BigEndian(body.Slice(6), 1);
            GuestMac.CopyTo(body.Slice(8));
            NatPacket.WriteAddress(body.Slice(14), Guest);
            NatPacket.WriteAddress(body.Slice(24), Gateway);
            _nat.Send(frame, 0, frame.Length);
            WaitFor(f => Type(f) == 0x0806 && BinaryPrimitives.ReadUInt16BigEndian(f.AsSpan(20)) == 2);
        }

        private protected string ReadExactly(NetworkStream stream, int count)
        {
            byte[] got = new byte[count];
            int read = 0;
            Stopwatch clock = Stopwatch.StartNew();
            while (read < count && clock.ElapsedMilliseconds < WaitMilliseconds)
            {
                _nat.Poll();
                if (stream.DataAvailable)
                {
                    read += stream.Read(got, read, count - read);
                }
                else
                {
                    Thread.Sleep(2);
                }
            }
            return Encoding.ASCII.GetString(got, 0, read);
        }

        private protected int ReceiveWhilePolling(Socket s, byte[] buffer, ref EndPoint from)
        {
            Stopwatch clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < WaitMilliseconds)
            {
                _nat.Poll();
                if (s.Poll(2000, SelectMode.SelectRead))
                {
                    return s.ReceiveFrom(buffer, ref from);
                }
            }
            Assert.Fail("no datagram back within " + WaitMilliseconds + " ms");
            return 0;
        }

        // Polls (one emulated host frame each) until a frame matching the test comes, or fails.
        private protected byte[] WaitFor(Predicate<byte[]> match)
        {
            Stopwatch clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < WaitMilliseconds)
            {
                _nat.Poll();
                for (int i = 0; i < _received.Count; i++)
                {
                    if (match(_received[i]))
                    {
                        byte[] f = _received[i];
                        _received.RemoveAt(i);
                        return f;
                    }
                }
                Thread.Sleep(2);
            }
            Assert.Fail("no matching frame from the NAT within " + WaitMilliseconds + " ms; got " + _received.Count + " other frames");
            return Array.Empty<byte>();
        }

        private protected static void Ether(byte[] frame, byte[] destination, ushort type)
        {
            destination.CopyTo(frame, 0);
            GuestMac.CopyTo(frame, 6);
            BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(12), type);
        }

        private protected void SendIp(byte protocol, uint source, uint destination, byte[] payload)
        {
            byte[] frame = new byte[14 + 20 + payload.Length];
            Ether(frame, GatewayMac, 0x0800);
            payload.CopyTo(frame, 34);
            NatPacket.WriteIpv4(frame.AsSpan(14), 20 + payload.Length, 1, protocol, source, destination);
            _nat.Send(frame, 0, frame.Length);
        }

        // A TCP segment from the guest to the gateway.
        private protected void SendTcp(ushort sourcePort, ushort destinationPort, uint seq, uint ack, int flags, ushort window, byte[] data, ushort mss)
        {
            int header = mss != 0 ? 24 : 20;
            byte[] tcp = new byte[header + data.Length];
            data.CopyTo(tcp, header);
            NatPacket.WriteTcp(tcp, header, Guest, Gateway, sourcePort, destinationPort, seq, ack, (byte)flags, window, mss);
            SendIp(NatPacket.ProtocolTcp, Guest, Gateway, tcp);
        }

        private protected static ushort Type(byte[] f)
        {
            return BinaryPrimitives.ReadUInt16BigEndian(f.AsSpan(12));
        }

        private protected static ushort SourcePort(byte[] f)
        {
            return BinaryPrimitives.ReadUInt16BigEndian(f.AsSpan(34));
        }

        private protected static ushort DestinationPort(byte[] f)
        {
            return BinaryPrimitives.ReadUInt16BigEndian(f.AsSpan(36));
        }

        private protected static bool IsTcp(byte[] f, int flags)
        {
            return Type(f) == 0x0800 && f[23] == NatPacket.ProtocolTcp && (f[34 + 13] & 0x1F) == flags;
        }

        private protected static uint TcpSeq(byte[] f)
        {
            return BinaryPrimitives.ReadUInt32BigEndian(f.AsSpan(34 + 4));
        }

        private protected static uint TcpAck(byte[] f)
        {
            return BinaryPrimitives.ReadUInt32BigEndian(f.AsSpan(34 + 8));
        }

        private protected static int TcpHeaderBytes(byte[] f)
        {
            return (f[34 + 12] >> 4) * 4;
        }

        private protected static byte[] TcpData(byte[] f)
        {
            int ipLength = BinaryPrimitives.ReadUInt16BigEndian(f.AsSpan(16));
            int header = TcpHeaderBytes(f);
            return f.AsSpan(34 + header, ipLength - 20 - header).ToArray();
        }
    }
}
