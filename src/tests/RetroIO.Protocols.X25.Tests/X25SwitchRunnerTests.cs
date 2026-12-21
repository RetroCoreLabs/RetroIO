//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using RetroIO.Protocols.X25.Common;
using RetroIO.Protocols.X25.Switch;
using RetroIO.Protocols.X25.Switch.Hosting;

namespace RetroIO.Protocols.X25.Tests
{
    /// <summary>
    /// Tests for <see cref="X25SwitchRunner"/>: a whole switch started from its configuration, as the x25switch
    /// program and RetroServer start it.
    /// </summary>
    [TestFixture]
    public class X25SwitchRunnerTests
    {
        [Test]
        public void Start_OpensThePortTheManagementConsoleAndTheMonitorStream_AndStopClosesThemAll()
        {
            int xot = FreePort();
            int mgmt = FreePort();
            int monitor = FreePort();
            SwitchConfig config = Config(xot, mgmt, monitor);

            X25SwitchRunner runner = X25SwitchRunner.Start(config, NullLogger.Instance, null, "127.0.0.1");
            try
            {
                Assert.That(runner.ManagementConsolePort, Is.EqualTo(mgmt));
                Assert.That(runner.MonitorPort, Is.EqualTo(monitor));
                Assert.That(runner.Name, Is.EqualTo("Runner Test"));
                Assert.That(CanConnect(xot), Is.True, "the XOT port listens");
                Assert.That(CanConnect(mgmt), Is.True, "the management console listens");
                Assert.That(CanConnect(monitor), Is.True, "the monitoring stream listens");
            }
            finally
            {
                runner.Stop();
            }

            Assert.That(CanConnect(xot), Is.False, "the XOT port is closed after Stop");
            Assert.That(CanConnect(mgmt), Is.False, "the management console is closed after Stop");
            Assert.That(CanConnect(monitor), Is.False, "the monitoring stream is closed after Stop");
        }

        [Test]
        public void ANewRunner_StartsTheSameSwitchAgainAfterTheFirstStopped()
        {
            // RetroServer's on/off switch: off, then on again in the same process, makes a new runner.
            int xot = FreePort();
            int mgmt = FreePort();
            SwitchConfig config = Config(xot, mgmt, 0);

            using (X25SwitchRunner first = X25SwitchRunner.Start(config, NullLogger.Instance, null, "127.0.0.1"))
            {
                Assert.That(CanConnect(mgmt), Is.True);
            }

            using X25SwitchRunner second = X25SwitchRunner.Start(Config(xot, mgmt, 0), NullLogger.Instance, null, "127.0.0.1");
            Assert.That(CanConnect(xot), Is.True);
            Assert.That(CanConnect(mgmt), Is.True);
        }

        [Test]
        public void APortThatCannotStart_StopsTheSwitch_AndLeavesNothingListening()
        {
            int mgmt = FreePort();
            int monitor = FreePort();
            TcpListener taken = new TcpListener(IPAddress.Any, 0);
            taken.Start();
            try
            {
                int xot = ((IPEndPoint)taken.LocalEndpoint).Port;
                InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
                    () => X25SwitchRunner.Start(Config(xot, mgmt, monitor), NullLogger.Instance, null, "127.0.0.1"))!;

                Assert.That(ex.Message, Does.Contain("1 of 1 ports did not start"));
                Assert.That(CanConnect(mgmt), Is.False, "no management console for a switch that did not start");
                Assert.That(CanConnect(monitor), Is.False, "no monitoring stream for a switch that did not start");
            }
            finally
            {
                taken.Stop();
            }
        }

        [Test]
        public void Start_WithNoConfiguration_Throws()
        {
            Assert.Throws<ArgumentNullException>(() => X25SwitchRunner.Start(null!, NullLogger.Instance, null, "127.0.0.1"));
        }

        /// <summary>
        /// A one-port switch: an XOT access port, the management console and, when asked, the monitoring stream.
        /// </summary>
        /// <param name="xotPort">
        /// The XOT port's TCP port.
        /// </param>
        /// <param name="mgmtPort">
        /// The management console's TCP port.
        /// </param>
        /// <param name="monitorPort">
        /// The monitoring stream's TCP port, or 0 for none.
        /// </param>
        /// <returns>
        /// The configuration.
        /// </returns>
        private static SwitchConfig Config(int xotPort, int mgmtPort, int monitorPort)
        {
            List<string> lines = new List<string>
            {
                "[switch]",
                "dnic = 2340",
                "name = Runner Test",
                "mgmt_port = " + mgmtPort,
                "monitor_port = " + monitorPort,
                "[port.0]",
                "type = access",
                "transport = xot",
                "mode = dce",
                "port = " + xotPort,
                "lci_count = 32",
                "[route.0]",
                "type = default",
                "port = 0",
            };
            return SwitchConfigLoader.Load(IniConfig.Parse(lines));
        }

        /// <summary>
        /// Finds a TCP port nobody listens on.
        /// </summary>
        /// <returns>
        /// The port number.
        /// </returns>
        private static int FreePort()
        {
            TcpListener probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            return port;
        }

        /// <summary>
        /// Tries to connect to a port on this machine.
        /// </summary>
        /// <param name="port">
        /// The port.
        /// </param>
        /// <returns>
        /// True when something accepted the connection.
        /// </returns>
        private static bool CanConnect(int port)
        {
            using TcpClient client = new TcpClient();
            try
            {
                client.Connect(IPAddress.Loopback, port);
                return true;
            }
            catch (SocketException)
            {
                return false;
            }
        }
    }
}
