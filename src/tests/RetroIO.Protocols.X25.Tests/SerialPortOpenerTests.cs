//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.IO.Ports;
using NUnit.Framework;
using RetroIO.Protocols.Link.Physical;

namespace RetroIO.Protocols.X25.Tests
{
    /// <summary>
    /// The shared serial port opener sets the control lines the same way for every RetroIO line.
    /// </summary>
    /// <remarks>
    /// These look at the port before it is opened, so no serial hardware is needed. Why the lines matter: an ESP32-S2
    /// gateway board restarts into its download mode on one order of DTR and RTS changes (SerialPortOpener remarks).
    /// </remarks>
    [TestFixture]
    public class SerialPortOpenerTests
    {
        /// <summary>
        /// With nothing said about the control lines, DTR and RTS are both on and there is no flow control.
        /// </summary>
        [Test]
        public void ByDefault_DtrAndRtsAreBothOn()
        {
            using SerialPort port = SerialPortOpener.Create(new SerialPortSettings { PortName = "COM99" });

            Assert.That(port.DtrEnable, Is.True);
            Assert.That(port.RtsEnable, Is.True);
            Assert.That(port.Handshake, Is.EqualTo(Handshake.None));
        }

        /// <summary>
        /// With RTS/CTS flow control the driver owns RTS: the port gets the handshake and RTS is not set by hand, even
        /// when the settings say RTS off.
        /// </summary>
        [Test]
        public void WithRtsCts_TheDriverOwnsRts()
        {
            using SerialPort port = SerialPortOpener.Create(new SerialPortSettings { PortName = "COM99", RtsCts = true, Rts = false });

            Assert.That(port.Handshake, Is.EqualTo(Handshake.RequestToSend));
            Assert.That(port.DtrEnable, Is.True);
        }

        /// <summary>
        /// The line settings and timeouts reach the port as given.
        /// </summary>
        [Test]
        public void TheLineSettings_ReachThePort()
        {
            SerialPortSettings settings = new SerialPortSettings
            {
                PortName = "COM99",
                BaudRate = 307200,
                DataBits = 7,
                Parity = Parity.Even,
                StopBits = StopBits.Two,
                ReadTimeoutMs = 123,
                WriteTimeoutMs = 456,
                Dtr = false,
                Rts = false,
            };

            using SerialPort port = SerialPortOpener.Create(settings);

            Assert.That(port.PortName, Is.EqualTo("COM99"));
            Assert.That(port.BaudRate, Is.EqualTo(307200));
            Assert.That(port.DataBits, Is.EqualTo(7));
            Assert.That(port.Parity, Is.EqualTo(Parity.Even));
            Assert.That(port.StopBits, Is.EqualTo(StopBits.Two));
            Assert.That(port.ReadTimeout, Is.EqualTo(123));
            Assert.That(port.WriteTimeout, Is.EqualTo(456));
            Assert.That(port.DtrEnable, Is.False);
            Assert.That(port.RtsEnable, Is.False);
        }

        /// <summary>
        /// A port with no name is refused before anything is made.
        /// </summary>
        [Test]
        public void ANameIsRequired()
        {
            Assert.Throws<ArgumentException>(() => SerialPortOpener.Create(new SerialPortSettings()));
        }

        /// <summary>
        /// A port that cannot be opened throws the driver's error, and the half-made port is not kept.
        /// </summary>
        [Test]
        public void APortThatIsNotThere_Throws()
        {
            Assert.That(() => SerialPortOpener.Open(new SerialPortSettings { PortName = "COM_NOT_THERE_RETROIO" }), Throws.Exception);
        }
    }
}
