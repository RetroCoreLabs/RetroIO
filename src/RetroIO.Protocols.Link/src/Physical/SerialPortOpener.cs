//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.IO.Ports;

namespace RetroIO.Protocols.Link.Physical
{
    /// <summary>
    /// What to open a serial port with: the line settings, flow control, the two control lines and the timeouts.
    /// </summary>
    public sealed class SerialPortSettings
    {
        /// <summary>
        /// The port name, for example COM3 or /dev/ttyUSB0.
        /// </summary>
        public string PortName { get; set; } = string.Empty;

        /// <summary>
        /// The speed in bit/s.
        /// </summary>
        public int BaudRate { get; set; } = 9600;

        /// <summary>
        /// Data bits per character.
        /// </summary>
        public int DataBits { get; set; } = 8;

        /// <summary>
        /// The parity.
        /// </summary>
        public Parity Parity { get; set; } = Parity.None;

        /// <summary>
        /// The stop bits.
        /// </summary>
        public StopBits StopBits { get; set; } = StopBits.One;

        /// <summary>
        /// True for RTS/CTS flow control. The driver then drives RTS, and <see cref="Rts"/> is not used.
        /// </summary>
        public bool RtsCts { get; set; }

        /// <summary>
        /// DTR on while the port is open. On by default.
        /// </summary>
        public bool Dtr { get; set; } = true;

        /// <summary>
        /// RTS on while the port is open, when there is no RTS/CTS flow control. On by default.
        /// </summary>
        public bool Rts { get; set; } = true;

        /// <summary>
        /// The read timeout in milliseconds; <see cref="SerialPort.InfiniteTimeout"/> waits for ever.
        /// </summary>
        public int ReadTimeoutMs { get; set; } = SerialPort.InfiniteTimeout;

        /// <summary>
        /// The write timeout in milliseconds.
        /// </summary>
        public int WriteTimeoutMs { get; set; } = 5000;
    }

    /// <summary>
    /// The one place RetroIO's X.25, SLIP and serial link code makes and opens a serial port, so every line gets
    /// the control lines set the same way.
    /// </summary>
    /// <remarks>
    /// <para>
    /// DTR and RTS are both on unless asked otherwise, and they are set before the port opens, so the device sees
    /// one change when the port opens and one when it closes. Before 2026-12-04 the openers differed: the X.25
    /// switch port had DTR on and RTS off, the SLIP line left both off, the others had both on. An ESP32-S2 board
    /// with the Arduino core USB serial restarts into its ROM download mode when the lines go RTS only, both on,
    /// DTR only, both off in a row (USBCDC.cpp _onLineState, core 3.3.12); the switch port's DTR-only setting
    /// left an HDLC gateway board stuck that way on the bench (RetroX25 BUGS.md B1, fixed in 88c8b3f).
    /// </para>
    /// <para>
    /// With RTS/CTS flow control the driver owns RTS, and setting RTS by hand would throw, so it is left alone.
    /// </para>
    /// <para>
    /// The XMSG serial bridge (RetroIO.Protocols.Xmsg.Live) still opens its own port; it already sets both lines on.
    /// </para>
    /// </remarks>
    public static class SerialPortOpener
    {
        /// <summary>
        /// Makes a serial port with the settings, not yet open.
        /// </summary>
        /// <param name="settings">
        /// The settings to use.
        /// </param>
        /// <returns>
        /// The port, closed; the caller owns it.
        /// </returns>
        /// <exception cref="ArgumentException">
        /// Thrown when <paramref name="settings"/> has no port name.
        /// </exception>
        public static SerialPort Create(SerialPortSettings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            if (string.IsNullOrWhiteSpace(settings.PortName))
            {
                throw new ArgumentException("A serial port needs a port name.", nameof(settings));
            }

            SerialPort port = new SerialPort(settings.PortName, settings.BaudRate, settings.Parity, settings.DataBits, settings.StopBits)
            {
                Handshake = settings.RtsCts ? Handshake.RequestToSend : Handshake.None,
                ReadTimeout = settings.ReadTimeoutMs,
                WriteTimeout = settings.WriteTimeoutMs,
                DtrEnable = settings.Dtr,
            };

            if (!settings.RtsCts)
            {
                port.RtsEnable = settings.Rts;
            }

            return port;
        }

        /// <summary>
        /// Makes and opens a serial port with the settings.
        /// </summary>
        /// <param name="settings">
        /// The settings to use.
        /// </param>
        /// <returns>
        /// The open port; the caller owns it and closes it.
        /// </returns>
        /// <remarks>
        /// When the port cannot be opened, it is disposed and the exception from the driver is thrown on.
        /// </remarks>
        public static SerialPort Open(SerialPortSettings settings)
        {
            SerialPort port = Create(settings);
            try
            {
                port.Open();
            }
            catch (Exception)
            {
                port.Dispose();
                throw;
            }

            return port;
        }
    }
}
