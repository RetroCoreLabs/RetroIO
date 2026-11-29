//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Collections.Generic;
using RetroIO.Protocols.Xmsg.Hosting.FileSources;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;
using Xunit;

namespace RetroIO.Protocols.Xmsg.Hosting.Tests
{
    /// <summary>
    /// The one COSMOS link-settings description: a choice opens its own fields, and only the
    /// fields that are shown are checked and returned.
    /// </summary>
    public sealed class CosmosLinkSettingsTests
    {
        [Fact]
        public void HdlcClient_TakesHostAndPort_AndDoesNotCheckTheHiddenEthernetFields()
        {
            CosmosLinkConfig config = CosmosLinkSettings.Resolve(new Dictionary<string, string>
            {
                [CosmosLinkSettings.SystemId] = "19999",
                [CosmosLinkSettings.LinkId] = CosmosLinkSettings.LinkHdlc,
                [CosmosLinkSettings.HdlcModeId] = CosmosLinkSettings.HdlcTcpClient,
                [CosmosLinkSettings.HdlcHostId] = "127.0.0.1",
                [CosmosLinkSettings.HdlcPortId] = "10362",

                // Under the Ethernet choice, so hidden: a bad value here is not checked.
                [CosmosLinkSettings.EthernetPortId] = "not a number",
            });

            Assert.Equal((ushort)19999, config.System);
            Assert.Equal(CosmosLinkKind.HdlcTcpClient, config.Kind);
            Assert.Equal("127.0.0.1", config.Host);
            Assert.Equal(10362, config.Port);
        }

        [Fact]
        public void EthernetUdp_TakesGroupPortAndPeer()
        {
            CosmosLinkConfig config = CosmosLinkSettings.Resolve(new Dictionary<string, string>
            {
                [CosmosLinkSettings.SystemId] = "19999",
                [CosmosLinkSettings.LinkId] = CosmosLinkSettings.LinkEthernet,
                [CosmosLinkSettings.EthernetModeId] = CosmosLinkSettings.EthernetUdp,
                [CosmosLinkSettings.PeerSystemId] = "100",
            });

            Assert.Equal(CosmosLinkKind.EthernetUdp, config.Kind);
            Assert.Equal("239.3.9.4", config.Host);
            Assert.Equal(3094, config.Port);
            Assert.Equal((ushort)100, config.PeerSystem);
        }

        [Fact]
        public void AShownField_IsStillChecked()
        {
            FileSourceException e = Assert.Throws<FileSourceException>(() => CosmosLinkSettings.Resolve(new Dictionary<string, string>
            {
                [CosmosLinkSettings.SystemId] = "19999",
                [CosmosLinkSettings.LinkId] = CosmosLinkSettings.LinkHdlc,
                [CosmosLinkSettings.HdlcPortId] = "not a number",
            }));
            Assert.Equal(FileSourceError.InvalidValue, e.Error);
        }

        [Fact]
        public void IsShown_FollowsTheChainOfChoices()
        {
            IReadOnlyList<OptionDescription> all = CosmosLinkSettings.Options;
            OptionDescription udpPort = Find(all, CosmosLinkSettings.UdpPortId);
            Dictionary<string, string> values = new Dictionary<string, string>
            {
                [CosmosLinkSettings.LinkId] = CosmosLinkSettings.LinkEthernet,
                [CosmosLinkSettings.EthernetModeId] = CosmosLinkSettings.EthernetUdp,
            };
            Assert.True(udpPort.IsShown(all, values));

            // The UDP mode is still chosen, but the choice above it is now HDLC.
            values[CosmosLinkSettings.LinkId] = CosmosLinkSettings.LinkHdlc;
            Assert.False(udpPort.IsShown(all, values));
        }

        private static OptionDescription Find(IReadOnlyList<OptionDescription> all, string id)
        {
            for (int i = 0; i < all.Count; i++)
            {
                if (all[i].Id == id)
                {
                    return all[i];
                }
            }

            throw new KeyNotFoundException(id);
        }
    }
}
