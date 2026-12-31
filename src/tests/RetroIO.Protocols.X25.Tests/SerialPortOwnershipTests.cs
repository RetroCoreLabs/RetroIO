//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using RetroIO.Protocols.Link.Lines;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using RetroIO.Protocols.X25.Runtime;
using RetroIO.Protocols.X25.Runtime.Transport;
using RetroIO.Protocols.X25.Transport;

namespace RetroIO.Protocols.X25.Tests
{
    /// <summary>
    /// Who opens a configured serial line. The runtime opens every configured serial line itself
    /// when it starts, and each line is opened by exactly one part of the program: a line whose
    /// <c>X25Link</c> options are complete is run by the serial transport, so the runtime opens it;
    /// any other line belongs to the link manager (<c>InitializeLinksFromConfig</c>), so the runtime
    /// leaves it alone.
    /// </summary>
    /// <remarks>
    /// Before 2026-11-17 nothing in the program opened the port: only tests called
    /// <c>PhysicalLayer.InitializeSerialPorts</c> and <c>PhysicalLayer.Start</c>, so a serial
    /// transport configured through <c>RuntimeConfig</c> ended in Error ("interface not active").
    /// The line here is a mock port of the physical layer (test mode); no hardware is used.
    /// </remarks>
    [TestFixture]
    public class SerialPortOwnershipTests
    {
        private const string InterfaceName = "ser0";

        private ProtocolRuntime? _runtime;

        [TearDown]
        public void TearDown()
        {
            _runtime?.Dispose();
            _runtime = null;
        }

        private static RuntimeConfig ConfigWithOneSerialLine(HdlcLapbLineOptions? options)
        {
            SerialInterfaceConfig serial = new SerialInterfaceConfig
            {
                Name = InterfaceName,
                PortName = "MOCK1",
                RemoteMachineId = "REMOTE1",
                X25Link = options,
            };

            RuntimeConfig config = new RuntimeConfig { TestMode = true };
            config.X25.LocalMachineId = "200";
            config.Routing.Enabled = true;
            config.Routing.SerialInterfaces.Add(serial);
            return config;
        }

        [Test]
        public void ASerialLineWithX25LinkOptions_IsOpenedByTheRuntime_AndItsTransportIsActiveAfterStart()
        {
            // The same options the serial incoming call tests use: a DCE that waits for the peer.
            _runtime = new ProtocolRuntime(NullLogger.Instance, ConfigWithOneSerialLine(new HdlcLapbLineOptions(HdlcLapbLineRole.Dce, false) { EscapeControlOctets = true }));

            SerialTransport transport = (SerialTransport)_runtime.TransportInterfaces[InterfaceName];

            Assert.That(transport.Status, Is.EqualTo(TransportStatus.Active),
                "the serial transport must be active after start, not in Error with \"interface not active\"");
            Assert.That(_runtime.PhysicalLayer.IsSerialInterfaceActive(InterfaceName), Is.True,
                "the runtime must open the serial line itself when it starts");
        }

        /// <summary>
        /// An X.25 serial line with a setting missing, or with other than 8 data bits and no parity, stops
        /// the start with that setting named (one-serial-path plan, step 4). Until 2026-12-04 a line with no
        /// X25Link settings went to the old link-manager serial link instead.
        /// </summary>
        [TestCase("none", "X25Link is not set")]
        [TestCase("role", "X25Link.Role")]
        [TestCase("start", "X25Link.InitiateLinkSetup")]
        [TestCase("escape", "X25Link.EscapeControlOctets")]
        [TestCase("bits", "DataBits")]
        [TestCase("parity", "Parity")]
        public void AnX25SerialLineWithASettingMissing_StopsTheStart_AndNamesIt(string missing, string named)
        {
            HdlcLapbLineOptions? options = missing == "none" ? null : new HdlcLapbLineOptions
            {
                Role = missing == "role" ? null : HdlcLapbLineRole.Dce,
                InitiateLinkSetup = missing == "start" ? null : false,
                EscapeControlOctets = missing == "escape" ? null : true,
            };
            RuntimeConfig config = ConfigWithOneSerialLine(options);
            if (missing == "bits")
            {
                config.Routing.SerialInterfaces[0].DataBits = 7;
            }

            if (missing == "parity")
            {
                config.Routing.SerialInterfaces[0].Parity = System.IO.Ports.Parity.Even;
            }

            InvalidOperationException? refused = Assert.Throws<InvalidOperationException>(() => _runtime = new ProtocolRuntime(NullLogger.Instance, config));
            Assert.That(refused!.Message, Does.Contain(named));
            Assert.That(refused.Message, Does.Contain(InterfaceName));
        }

        [Test]
        public void ASerialLineTheRuntimeOpens_GetsNoLinkFromTheLinkManager()
        {
            _runtime = new ProtocolRuntime(NullLogger.Instance, ConfigWithOneSerialLine(new HdlcLapbLineOptions(HdlcLapbLineRole.Dce, false) { EscapeControlOctets = true }));

            _runtime.InitializeLinksFromConfig();

            Assert.That(_runtime.PhysicalLayer.IsSerialInterfaceActive(InterfaceName), Is.True);
            Assert.That(_runtime.GetLink(InterfaceName), Is.Null, "the link manager must not open the same line again");
        }
    }
}
