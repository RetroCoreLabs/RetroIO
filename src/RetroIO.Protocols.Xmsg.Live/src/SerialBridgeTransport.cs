//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.IO;
using System.IO.Ports;
using System.Threading;
using System.Threading.Tasks;

namespace RetroIO.Protocols.Xmsg.Live
{
    /// <summary>
    /// An <see cref="IByteDuplex"/> over a serial port: the HDLC byte stream of an ND machine's
    /// HDLC line, carried on a real serial cable instead of the TCP bridge.
    /// </summary>
    /// <remarks>
    /// <para><b>Only bytes</b></para>
    /// <para>
    /// The same job as <see cref="TcpBridgeTransport"/>: it moves bytes in both directions and
    /// nothing else. Flags, bit stuffing, the CRC and LAPB are all in
    /// <see cref="Seam.LapbLayerAdapter"/>, which reads and writes this the same way it reads and
    /// writes the TCP bridge.
    /// </para>
    /// <para><b>The port settings</b></para>
    /// <para>
    /// Always 8 data bits, no parity, one stop bit, and no flow control (neither RTS/CTS nor
    /// XON/XOFF; XON/XOFF would eat bytes out of the HDLC frames). Only the port name and the speed
    /// are chosen. Read and write timeouts are left at "wait for ever": LAPB has its own timers.
    /// DTR and RTS are raised, which many USB serial adapters (USB CDC) need before they pass data.
    /// </para>
    /// <para><b>What has been tried</b></para>
    /// <para>
    /// The unit tests run this over a pair of crossed in-memory streams. It has not yet been run
    /// against a real serial port and a real ND machine.
    /// </para>
    /// </remarks>
    public sealed class SerialBridgeTransport : IByteDuplex, IDisposable
    {
        /// <summary>
        /// The speeds that can be chosen, in bits per second.
        /// </summary>
        public static readonly int[] Speeds = { 9600, 19200, 38400, 57600, 115200, 230400, 460800, 921600 };

        /// <summary>
        /// The speed used when none is chosen; the usual speed of a USB serial adapter.
        /// </summary>
        public const int DefaultSpeed = 115200;

        private readonly Stream _stream;
        private int _disposed;

        /// <summary>
        /// Initialises the transport around an open byte stream, such as a serial port's
        /// <see cref="SerialPort.BaseStream"/> or a test's in-memory stream.
        /// </summary>
        /// <param name="stream">
        /// The open stream; this transport closes it on dispose.
        /// </param>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="stream"/> is null.
        /// </exception>
        public SerialBridgeTransport(Stream stream)
        {
            _stream = stream ?? throw new ArgumentNullException(nameof(stream));
        }

        /// <summary>
        /// Opens a serial port at 8N1 with no flow control and returns its stream.
        /// </summary>
        /// <param name="portName">
        /// The port, such as <c>COM3</c> or <c>/dev/ttyUSB0</c>.
        /// </param>
        /// <param name="speed">
        /// The speed in bits per second.
        /// </param>
        /// <returns>
        /// The open port's stream; disposing it closes the port.
        /// </returns>
        /// <exception cref="IOException">
        /// Thrown with a plain message when the port cannot be opened.
        /// </exception>
        public static Stream OpenPort(string portName, int speed)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(portName);
            SerialPort port = NewPort(portName, speed);
            try
            {
                port.Open();
            }
            catch (UnauthorizedAccessException e)
            {
                port.Dispose();
                throw new IOException("The serial port " + portName + " is in use by another program, or this program may not open it.", e);
            }
            catch (Exception e) when (e is IOException || e is ArgumentException || e is InvalidOperationException)
            {
                port.Dispose();
                throw new IOException("The serial port " + portName + " could not be opened at " + speed + " bits per second: " + e.Message, e);
            }

            return new PortStream(port);
        }

        /// <summary>
        /// Opens a serial port at 8N1 with no flow control and returns a transport over it.
        /// </summary>
        /// <param name="portName">
        /// The port, such as <c>COM3</c> or <c>/dev/ttyUSB0</c>.
        /// </param>
        /// <param name="speed">
        /// The speed in bits per second.
        /// </param>
        /// <returns>
        /// The open transport.
        /// </returns>
        /// <exception cref="IOException">
        /// Thrown with a plain message when the port cannot be opened.
        /// </exception>
        public static SerialBridgeTransport Open(string portName, int speed)
        {
            return new SerialBridgeTransport(OpenPort(portName, speed));
        }

        /// <summary>
        /// Lists the serial ports present on this computer.
        /// </summary>
        /// <returns>
        /// The port names, sorted; empty when there are none or they cannot be listed.
        /// </returns>
        public static string[] ListPorts()
        {
            string[] names;
            try
            {
                names = SerialPort.GetPortNames();
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is PlatformNotSupportedException)
            {
                // No way to list them here; the window then asks for the name as text.
                return Array.Empty<string>();
            }

            Array.Sort(names, StringComparer.OrdinalIgnoreCase);
            return names;
        }

        /// <summary>
        /// Reads the next bytes that arrived on the line.
        /// </summary>
        /// <param name="buffer">
        /// The destination buffer.
        /// </param>
        /// <param name="offset">
        /// Where in <paramref name="buffer"/> to start.
        /// </param>
        /// <param name="count">
        /// The most bytes to read.
        /// </param>
        /// <param name="cancellationToken">
        /// Stops the read.
        /// </param>
        /// <returns>
        /// The number of bytes read, or 0 when the line is closed.
        /// </returns>
        public Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            return _stream.ReadAsync(buffer, offset, count, cancellationToken);
        }

        /// <summary>
        /// Writes bytes to the line.
        /// </summary>
        /// <param name="data">
        /// The bytes.
        /// </param>
        /// <param name="cancellationToken">
        /// Stops the write.
        /// </param>
        /// <returns>
        /// A task that ends when the bytes are handed to the port.
        /// </returns>
        public Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
        {
            return _stream.WriteAsync(data, cancellationToken).AsTask();
        }

        /// <summary>
        /// Closes the port. A read that is waiting ends.
        /// </summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            _stream.Dispose();
        }

        private static SerialPort NewPort(string portName, int speed)
        {
            return new SerialPort(portName, speed, Parity.None, 8, StopBits.One)
            {
                Handshake = Handshake.None,
                DtrEnable = true,
                RtsEnable = true,
                ReadTimeout = SerialPort.InfiniteTimeout,
                WriteTimeout = SerialPort.InfiniteTimeout,
            };
        }

        // The port's own stream, which also closes the port when it is closed.
        private sealed class PortStream : Stream
        {
            private readonly SerialPort _port;
            private readonly Stream _inner;

            public PortStream(SerialPort port)
            {
                _port = port;
                _inner = port.BaseStream;
            }

            public override bool CanRead => true;

            public override bool CanSeek => false;

            public override bool CanWrite => true;

            public override long Length => throw new NotSupportedException();

            public override long Position
            {
                get => throw new NotSupportedException();
                set => throw new NotSupportedException();
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                return _inner.Read(buffer, offset, count);
            }

            public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            {
                return _inner.ReadAsync(buffer, offset, count, cancellationToken);
            }

            public override void Write(byte[] buffer, int offset, int count)
            {
                _inner.Write(buffer, offset, count);
            }

            public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
            {
                return _inner.WriteAsync(buffer, cancellationToken);
            }

            public override void Flush()
            {
                _inner.Flush();
            }

            public override long Seek(long offset, SeekOrigin origin)
            {
                throw new NotSupportedException();
            }

            public override void SetLength(long value)
            {
                throw new NotSupportedException();
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    // Closing the port ends a read that is waiting inside it.
                    _port.Dispose();
                }

                base.Dispose(disposing);
            }
        }
    }
}
