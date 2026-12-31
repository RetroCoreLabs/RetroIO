//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using Microsoft.Extensions.Logging.Abstractions;
using RetroIO.Protocols.Link;
using RetroIO.Protocols.Link.Framing;
using RetroIO.Protocols.X25.PacketLayer;

namespace RetroIO.Protocols.X25.Tests
{
    /// <summary>
    /// A minimal DCE-side X.25 peer for interop tests: a listening <see cref="TcpLinkTransport"/> plus an
    /// <see cref="XotFrameCodec"/> and an <see cref="X25Layer"/> that auto-accepts incoming calls and echoes
    /// any received data back on the same circuit. Built from the same clean stack as the client under test,
    /// so tests exercise real on-the-wire packets over a loopback TCP connection.
    /// </summary>
    internal sealed class LoopbackX25Peer : IX25PacketSink, IDisposable
    {
        private readonly TcpLinkTransport _transport;
        private readonly XotFrameCodec _codec;
        private readonly X25Layer _x25;

        /// <summary>
        /// The OS-assigned TCP port the peer is listening on.
        /// </summary>
        public int Port => _transport.Port;

        /// <summary>
        /// Starts the peer listening on an ephemeral loopback port.
        /// </summary>
        /// <param name="localAddress">
        /// The X.121 address the peer answers as.
        /// </param>
        public LoopbackX25Peer(string localAddress = "200")
        {
            _transport = new TcpLinkTransport(NullLogger.Instance, "peer", isServer: true, "127.0.0.1", 0);
            _codec = new XotFrameCodec("peer", new FrameSink(_transport));
            _x25 = new X25Layer(this, new X25Config { LocalAddress = localAddress, LciBase = 1, LciCount = 16 });

            // Bytes up: transport -> codec -> whole packets -> layer (all on the peer's read thread).
            _transport.DataReceived += (name, bytes) => _codec.ProcessBytes(bytes);
            _codec.FrameReceived += (id, frame) =>
            {
                Note("in ", frame);
                _x25.ProcessPacket(frame);
            };

            // Accept every incoming call, then echo every data packet straight back.
            _x25.IncomingCall += (layer, lci, called, calling, cud) =>
            {
                _lastLci = lci;
                layer.AcceptCall(lci);
            };
            _x25.Reset += (layer, lci, cause, diagnostic) => System.Threading.Interlocked.Increment(ref _resetsSeen);
            _x25.DataReceived += (layer, lci, data, length, qBit, mBit, dBit) =>
            {
                byte[] echo = new byte[length];
                Array.Copy(data, 0, echo, 0, length);
                layer.SendData(lci, echo, qBit, mBit, dBit);
            };

            if (!_transport.Open())
            {
                throw new InvalidOperationException("LoopbackX25Peer could not start listening.");
            }
        }

        /// <summary>
        /// Frames a complete X.25 packet with the XOT codec and writes it to the peer's transport.
        /// </summary>
        /// <remarks>
        /// Never returns <see cref="X25SendResult.Refused"/>; any exception from the codec or the
        /// transport is caught and reported as <see cref="X25SendResult.LinkDown"/>.
        /// </remarks>
        /// <param name="packet">
        /// The packet bytes (GFI + LCN + PTI + body).
        /// </param>
        /// <returns>
        /// <see cref="X25SendResult.Sent"/> when the frame was written; <see cref="X25SendResult.LinkDown"/>
        /// when writing threw.
        /// </returns>
        public X25SendResult SendPacket(ReadOnlySpan<byte> packet)
        {
            try
            {
                Note("out", packet);
                _codec.SendFrame(packet);
                return X25SendResult.Sent;
            }
            catch (Exception)
            {
                return X25SendResult.LinkDown;
            }
        }

        private ushort _lastLci;
        private int _resetsSeen;
        private readonly System.Text.StringBuilder _trace = new System.Text.StringBuilder();
        private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();

        /// <summary>
        /// Every packet the peer took in and sent out, in order, one line each: milliseconds since
        /// the peer started, "in" or "out", and the packet in hex. For a test's failure message.
        /// </summary>
        public string Trace
        {
            get
            {
                lock (_trace)
                {
                    return _trace.ToString();
                }
            }
        }

        private void Note(string direction, ReadOnlySpan<byte> packet)
        {
            string hex = Convert.ToHexString(packet);
            lock (_trace)
            {
                _trace.Append(_clock.ElapsedMilliseconds).Append(' ').Append(direction).Append(' ').Append(hex).Append('\n');
            }
        }

        /// <summary>
        /// How many resets of a call the peer has been told of (the client's, after the peer confirmed them).
        /// </summary>
        public int ResetsSeen => System.Threading.Volatile.Read(ref _resetsSeen);

        /// <summary>
        /// Resets the call the peer answered last (sends a Reset Request).
        /// </summary>
        /// <param name="cause">
        /// Resetting cause.
        /// </param>
        /// <param name="diagnostic">
        /// Diagnostic code.
        /// </param>
        /// <returns>
        /// False when the packet layer would not send it.
        /// </returns>
        public bool ResetLastCall(byte cause, byte diagnostic)
        {
            return _x25.ResetCall(_lastLci, cause, diagnostic);
        }

        /// <summary>
        /// Clears the call the peer answered last (sends a Clear Request).
        /// </summary>
        /// <param name="cause">
        /// Clearing cause.
        /// </param>
        /// <param name="diagnostic">
        /// Diagnostic code.
        /// </param>
        /// <returns>
        /// False when the packet layer would not send it.
        /// </returns>
        public bool ClearLastCall(byte cause, byte diagnostic)
        {
            return _x25.ClearCall(_lastLci, cause, diagnostic);
        }

        /// <summary>
        /// Closes and disposes the listening transport.
        /// </summary>
        public void Dispose()
        {
            _transport.Close();
            _transport.Dispose();
        }

        /// <summary>
        /// Adapts the transport to the codec's send interface.
        /// </summary>
        private sealed class FrameSink : IFrameTransport
        {
            private readonly TcpLinkTransport _transport;

            /// <summary>
            /// Creates the sink over a transport.
            /// </summary>
            /// <param name="transport">
            /// The transport that writes framed bytes to the wire.
            /// </param>
            public FrameSink(TcpLinkTransport transport)
            {
                _transport = transport;
            }

            /// <summary>
            /// Writes fully framed bytes to the transport.
            /// </summary>
            /// <param name="bytes">
            /// The framed bytes to transmit.
            /// </param>
            public void Send(ReadOnlySpan<byte> bytes)
            {
                _transport.Write(bytes);
            }
        }
    }
}
