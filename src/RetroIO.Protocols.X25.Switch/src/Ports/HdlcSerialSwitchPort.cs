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
using Microsoft.Extensions.Logging;

namespace RetroIO.Protocols.X25.Switch.Ports
{
    /// <summary>
    /// A trunk port that carries X.25 over LAPB over 0x7E HDLC framing on a serial line (RS-422 or a plain
    /// rx/tx cable, full duplex). The configuration name is <c>hdlc-serial</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The framing, LAPB and X.25 are the same as for <see cref="HdlcTcpSwitchPort"/>, and live in
    /// <see cref="HdlcSwitchPortBase"/>. Only the line differs: here it is the serial device named by
    /// <c>device</c> in the configuration (<c>COM3</c> on Windows, <c>/dev/ttyUSB0</c> on Linux), opened with
    /// <c>baud</c>, <c>stopbits</c> and <c>flow</c>, with 8 data bits and no parity (the only line settings it takes:
    /// <c>databits</c> and <c>parity</c> other than 8 and none are refused, because the octets of a frame need all
    /// 8 bits).
    /// </para>
    /// <para>
    /// A serial line has no listening end and no dialling end, so who sends the first SABM is set with
    /// <c>starts_link = yes</c> or <c>no</c>; when both ends start, the LAPB layer settles two that cross. Whether
    /// control octets are escaped as well as the flag and the escape is set with <c>escape_control = yes</c> or
    /// <c>no</c>. Neither key has a default: a port without them is refused with the key named. <c>mode</c> says DCE
    /// or DTE, which decides the LAPB address pair as for TCP, so one end of a cable is <c>mode = dce</c> and the
    /// other <c>mode = dte</c>.
    /// </para>
    /// <para>
    /// A device that cannot be opened when the port starts stops the port: <see cref="HdlcSwitchPortBase.Start"/>
    /// returns false with an error that names the port and the device. A device that goes away while the port
    /// runs (a USB adapter pulled out) ends the link, clears the calls on it, and the port tries to open it again
    /// every <see cref="HdlcSwitchPortBase.RedialDelay"/> milliseconds.
    /// </para>
    /// <para>
    /// The device is opened through a function so a test can give the port the two ends of an in-memory line instead
    /// of a UART (see the second constructor). The default function opens a real <see cref="SerialPort"/>.
    /// </para>
    /// </remarks>
    public sealed class HdlcSerialSwitchPort : HdlcSwitchPortBase
    {
        private readonly Func<PortConfig, Stream> _openDevice;
        private Stream? _opened;

        /// <summary>
        /// Creates the port. The device is opened by <see cref="HdlcSwitchPortBase.Start"/>.
        /// </summary>
        /// <param name="config">
        /// The port's configuration: <c>SerialDevice</c>, <c>SerialBaud</c> and the line settings.
        /// </param>
        /// <param name="logger">
        /// Where the port reports what happens to its link. Null reports nothing.
        /// </param>
        /// <exception cref="InvalidDataException">
        /// Thrown when a serial setting cannot work (for example 7 data bits) or a setting with no default is missing.
        /// The message names the port and the key.
        /// </exception>
        public HdlcSerialSwitchPort(PortConfig config, ILogger? logger = null)
            : this(config, logger, OpenRealDevice)
        {
        }

        /// <summary>
        /// Creates the port with its own way of opening the line. For tests: the function returns the stream the
        /// port reads and writes, in place of a serial device.
        /// </summary>
        /// <param name="config">
        /// The port's configuration.
        /// </param>
        /// <param name="logger">
        /// Where the port reports what happens to its link. Null reports nothing.
        /// </param>
        /// <param name="openDevice">
        /// Opens the line for the configuration, or throws if it cannot. Called when the port starts and again each
        /// time the line has been lost.
        /// </param>
        /// <exception cref="InvalidDataException">
        /// Thrown when a serial setting cannot work (for example 7 data bits) or a setting with no default is missing.
        /// The message names the port and the key.
        /// </exception>
        public HdlcSerialSwitchPort(PortConfig config, ILogger? logger, Func<PortConfig, Stream> openDevice)
            : base(Validated(config), logger, "serial", config.HdlcStartsLink.GetValueOrDefault(), config.HdlcEscapeControlOctets.GetValueOrDefault())
        {
            _openDevice = openDevice ?? throw new ArgumentNullException(nameof(openDevice));
        }

        /// <inheritdoc/>
        protected override void OpenLine()
        {
            _opened = _openDevice(PortSettings);
            Logger.LogInformation("Port {Id} ({Mode} {Type}, HDLC over serial): device {Device} open at {Baud} baud",
                Id, PortSettings.Mode, PortSettings.Type, PortSettings.SerialDevice, PortSettings.SerialBaud);
        }

        /// <inheritdoc/>
        protected override Stream? TakeOpenedStream()
        {
            Stream? opened = _opened;
            _opened = null;
            return opened;
        }

        /// <inheritdoc/>
        protected override void CloseLine()
        {
            // The stream of an attached line is closed with its connection. One that was opened but never attached
            // is closed here.
            Stream? opened = _opened;
            _opened = null;
            opened?.Dispose();
        }

        /// <inheritdoc/>
        protected override string RetryText()
        {
            return "; opening the device again in " + RedialDelay / 1000 + " seconds";
        }

        /// <inheritdoc/>
        protected override void RunSupervisor()
        {
            while (IsRunning)
            {
                if (HasLine)
                {
                    Thread.Sleep(100);
                    continue;
                }

                string what = "open of " + PortSettings.SerialDevice;
                Stream stream;
                try
                {
                    NoteConnectAttempt();
                    stream = _openDevice(PortSettings);
                }
                catch (Exception ex)
                {
                    NoteConnectFailure(what, ex.Message);
                    WaitRedialDelay();
                    continue;
                }

                if (!IsRunning)
                {
                    stream.Dispose();
                    return;
                }

                AttachStream(stream, "device opened again");
            }
        }

        /// <summary>
        /// Checks the serial settings of a configuration before the base class builds the line. A value that cannot
        /// work, or a missing value that has no default, is refused with the key named, not changed to something else.
        /// </summary>
        private static PortConfig Validated(PortConfig c)
        {
            if (c == null)
            {
                throw new ArgumentNullException(nameof(c));
            }

            Validate(c);
            return c;
        }

        private static void Validate(PortConfig c)
        {
            string who = "Port " + c.Id + ": ";
            if (string.IsNullOrWhiteSpace(c.SerialDevice))
            {
                throw new InvalidDataException(who + "an hdlc-serial port needs 'device =' (for example COM3 or /dev/ttyUSB0)");
            }

            if (c.SerialBaud < 300 || c.SerialBaud > 921600)
            {
                throw new InvalidDataException(who + "baud = " + c.SerialBaud + " is not usable (300 to 921600)");
            }

            // Ronny, 2026-12-03: 8 data bits and no parity only. Every octet of an HDLC frame, the FCS included, uses all
            // 8 bits, so 7 bits cannot carry it, and parity has no use on a line that checks each frame with its FCS.
            if (c.SerialDataBits != 8)
            {
                throw new InvalidDataException(who + "databits = " + c.SerialDataBits + " is not usable (only 8)");
            }

            if (c.SerialParity != "none")
            {
                throw new InvalidDataException(who + "parity = " + c.SerialParity + " is not usable (only none)");
            }

            if (!c.HdlcStartsLink.HasValue)
            {
                throw new InvalidDataException(who + "an hdlc-serial port needs 'starts_link = yes' (this end sends the first SABM) or 'starts_link = no' (it waits for the peer's); there is no default");
            }

            if (!c.HdlcEscapeControlOctets.HasValue)
            {
                throw new InvalidDataException(who + "an hdlc-serial port needs 'escape_control = yes' (escape every octet below 0x20 too) or 'escape_control = no' (escape only 0x7E and 0x7D); there is no default");
            }

            if (c.SerialStopBits != 1 && c.SerialStopBits != 2)
            {
                throw new InvalidDataException(who + "stopbits = " + c.SerialStopBits + " is not usable (1 or 2)");
            }

            if (c.SerialFlow != "rtscts" && c.SerialFlow != "none")
            {
                throw new InvalidDataException(who + "flow = " + c.SerialFlow + " is not usable (rtscts or none)");
            }
        }

        /// <summary>
        /// Opens the real UART.
        /// </summary>
        private static Stream OpenRealDevice(PortConfig c)
        {
            SerialPort port = new SerialPort
            {
                PortName = c.SerialDevice,
                BaudRate = (int)c.SerialBaud,
                DataBits = c.SerialDataBits,
                Parity = Parity.None,
                StopBits = c.SerialStopBits == 2 ? StopBits.Two : StopBits.One,
                Handshake = c.SerialFlow == "rtscts" ? Handshake.RequestToSend : Handshake.None,
                ReadTimeout = Timeout.Infinite,
                WriteTimeout = 5000,
                DtrEnable = true,

                // RTS on as well when there is no flow control (with rtscts the driver drives RTS and it cannot be set),
                // as every other RetroIO serial opener does. With DTR on and RTS off, closing this port left an ESP32-S2
                // gateway board (Arduino core USB serial) in its ROM download mode: on 2026-12-04 the test
                // ACallCrossesTheSerialTrunk_AndDataRoundTrips (RetroX25) passed and the board was gone afterwards, while
                // five tests opening the same board with both on left it running. The core restarts into download mode
                // when the lines go RTS only, both on, DTR only, both off in a row (USBCDC.cpp _onLineState, core 3.3.12).
                RtsEnable = c.SerialFlow != "rtscts",
            };

            try
            {
                port.Open();
            }
            catch (Exception)
            {
                port.Dispose();
                throw;
            }

            return new SerialPortStream(port);
        }

        /// <summary>
        /// A stream over an open serial port that closes the port when it is disposed.
        /// </summary>
        private sealed class SerialPortStream : Stream
        {
            private readonly SerialPort _port;

            public SerialPortStream(SerialPort port)
            {
                _port = port;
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
                return _port.BaseStream.Read(buffer, offset, count);
            }

            public override void Write(byte[] buffer, int offset, int count)
            {
                _port.BaseStream.Write(buffer, offset, count);
            }

            public override void Flush()
            {
                _port.BaseStream.Flush();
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
                    try
                    {
                        _port.Dispose();
                    }
                    catch (Exception)
                    {
                        // Already closed, or the adapter is gone.
                    }
                }

                base.Dispose(disposing);
            }
        }
    }
}
