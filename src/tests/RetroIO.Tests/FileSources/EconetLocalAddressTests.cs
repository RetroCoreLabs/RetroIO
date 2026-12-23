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
using System.Threading.Tasks;
using NUnit.Framework;
using RetroIO.Protocols.Econet.Client;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;
using RetroIO.Storage.Providers.FileSources;

namespace RetroIO.Tests.FileSources
{
    /// <summary>
    /// The Econet kind's own-address settings: our net, our station and the local UDP port.
    /// </summary>
    [TestFixture]
    public class EconetLocalAddressTests
    {
        [Test]
        public void TheKind_OffersTheThreeSettings_EachWithAPlainDescription()
        {
            EconetFileSourceKind kind = new EconetFileSourceKind();
            string[] ids = { EconetFileSourceKind.LocalNetId, EconetFileSourceKind.LocalStationId, EconetFileSourceKind.LocalPortId };
            for (int i = 0; i < ids.Length; i++)
            {
                OptionDescription? found = null;
                for (int j = 0; j < kind.ConnectionOptions.Count; j++)
                {
                    if (kind.ConnectionOptions[j].Id == ids[i])
                    {
                        found = kind.ConnectionOptions[j];
                    }
                }

                Assert.That(found, Is.Not.Null, ids[i]);
                Assert.That(found!.Default, Is.EqualTo(string.Empty), ids[i]);
                Assert.That(found.Description, Does.Contain("BeebEm"), ids[i]);
            }
        }

        [Test]
        public void TheSettings_RoundTripThroughTheMetadata()
        {
            EconetFileSourceKind kind = new EconetFileSourceKind();
            Dictionary<string, string> given = new Dictionary<string, string>
            {
                { ConnectionSettings.HostId, "127.0.0.1" },
                { EconetFileSourceKind.LocalNetId, "0" },
                { EconetFileSourceKind.LocalStationId, "101" },
                { EconetFileSourceKind.LocalPortId, "10101" },
            };
            Dictionary<string, string> resolved = ConnectionSettings.Resolve(kind.ConnectionOptions, given);
            Assert.That(resolved[EconetFileSourceKind.LocalNetId], Is.EqualTo("0"));
            Assert.That(resolved[EconetFileSourceKind.LocalStationId], Is.EqualTo("101"));
            Assert.That(resolved[EconetFileSourceKind.LocalPortId], Is.EqualTo("10101"));

            EconetFileSourceKind.ReadLocalAddress(resolved, out byte net, out byte station, out int port);
            Assert.That(net, Is.EqualTo(0));
            Assert.That(station, Is.EqualTo(101));
            Assert.That(port, Is.EqualTo(10101));
        }

        /// <summary>
        /// A local port Windows will not give (held by another program, or in a range Windows keeps for
        /// itself) is named in the error, with what to do: set another local port. RetroCommander BUGS.md
        /// B16: GitHub's machine refused the default 50000 once with only Windows' own words.
        /// </summary>
        [Test]
        public void ALocalPortThatCannotBeTaken_IsNamed_WithWhatToDo()
        {
            using Socket holder = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { ExclusiveAddressUse = true };
            holder.Bind(new IPEndPoint(IPAddress.Any, 0));
            int held = ((IPEndPoint)holder.LocalEndPoint!).Port;

            FileSourceException ex = Assert.ThrowsAsync<FileSourceException>(() =>
                EconetFileSource.OpenAsync("127.0.0.1", 32768, "SYST", string.Empty, 0, 101, held))!;

            Assert.That(ex.Message, Does.Contain("local UDP port " + held.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            Assert.That(ex.Message, Does.Contain("set another local port"));
        }

        [Test]
        public void ABadValue_IsRefused()
        {
            EconetFileSourceKind kind = new EconetFileSourceKind();
            Dictionary<string, string> given = new Dictionary<string, string>
            {
                { ConnectionSettings.HostId, "127.0.0.1" },
                { EconetFileSourceKind.LocalStationId, "256" },
            };
            Assert.Throws<FileSourceException>(() => ConnectionSettings.Resolve(kind.ConnectionOptions, given));
        }

        [Test]
        public void EmptySettings_KeepTodaysBehaviour()
        {
            EconetFileSourceKind kind = new EconetFileSourceKind();
            Dictionary<string, string> given = new Dictionary<string, string> { { ConnectionSettings.HostId, "127.0.0.1" } };
            Dictionary<string, string> resolved = ConnectionSettings.Resolve(kind.ConnectionOptions, given);
            EconetFileSourceKind.ReadLocalAddress(resolved, out byte net, out byte station, out int port);

            // What the client used before these settings existed: net 1, station 1, UDP port 50000.
            Assert.That(net, Is.EqualTo(1));
            Assert.That(station, Is.EqualTo(1));
            Assert.That(port, Is.EqualTo(EconetClientConstants.DefaultClientPort));
        }

        [Test]
        public async Task TheClient_SendsFromTheGivenLocalPort()
        {
            using Socket server = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            server.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            int serverPort = ((IPEndPoint)server.LocalEndPoint!).Port;

            // A free port: the operating system picks one, and it is let go again for the client.
            int localPort;
            using (Socket probe = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
            {
                probe.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                localPort = ((IPEndPoint)probe.LocalEndPoint!).Port;
            }

            EconetFileSourceKind kind = new EconetFileSourceKind();
            Dictionary<string, string> given = new Dictionary<string, string>
            {
                { ConnectionSettings.HostId, "127.0.0.1" },
                { ConnectionSettings.PortId, serverPort.ToString(System.Globalization.CultureInfo.InvariantCulture) },
                { ConnectionSettings.UserId, "SYST" },
                { EconetFileSourceKind.LocalStationId, "101" },
                { EconetFileSourceKind.LocalPortId, localPort.ToString(System.Globalization.CultureInfo.InvariantCulture) },
            };

            // Nobody answers the login, so the open fails; only the first datagram is looked at.
            Task<IFileSource> open = kind.OpenAsync(given);
            byte[] buffer = new byte[4096];
            EndPoint from = new IPEndPoint(IPAddress.Any, 0);
            server.ReceiveTimeout = 10000;
            server.ReceiveFrom(buffer, ref from);
            Assert.That(((IPEndPoint)from).Port, Is.EqualTo(localPort));

            try
            {
                using IFileSource source = await open.ConfigureAwait(false);
                Assert.Fail("The login was not answered, so the open should fail.");
            }
            catch (FileSourceException)
            {
            }
        }
    }
}
