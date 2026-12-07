//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.Threading;
using RetroIO.Network.Pcap;
using RetroIO.Protocols.Xmsg.Ethernet;
using RetroIO.Protocols.Xmsg.Hosting.FileSources;
using Xunit;
using Xunit.Abstractions;
using NetworkBackend = RetroIO.Network.Ethernet.IEthernetBackend;
using NetworkFrameHandler = RetroIO.Network.Ethernet.EthernetFrameHandler;

namespace RetroIO.Protocols.Xmsg.Hosting.Tests
{
    /// <summary>
    /// COSMOS Ethernet straight on a network adapter: the parts that need no adapter, and one live
    /// test that runs only when Npcap lists an adapter on this computer.
    /// </summary>
    public sealed class AdapterEthernetBackendTests
    {
        private readonly ITestOutputHelper _output;

        public AdapterEthernetBackendTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public void Factory_Pcap_UsesTheRegisteredMaker_AndGivesNullWithoutOne()
        {
            try
            {
                EthernetBackendFactory.RegisterAdapterBackend(null);
                Assert.Null(EthernetBackendFactory.FromSpec("pcap:Ethernet 2"));

                string? asked = null;
                FakeWire wire = new FakeWire();
                EthernetBackendFactory.RegisterAdapterBackend(name =>
                {
                    asked = name;
                    return new AdapterEthernetBackend(wire, "fake");
                });
                IEthernetBackend? made = EthernetBackendFactory.FromSpec("pcap:Ethernet 2");
                Assert.IsType<AdapterEthernetBackend>(made);
                Assert.Equal("Ethernet 2", asked);
                made!.Dispose();
            }
            finally
            {
                AdapterEthernetBackend.Register();
            }
        }

        [Fact]
        public void Frames_GoBothWays_AndAFrameNotAtTheStartIsShifted()
        {
            FakeWire wire = new FakeWire();
            using AdapterEthernetBackend backend = new AdapterEthernetBackend(wire, "fake");
            List<string> got = new List<string>();
            backend.OnPacketReceived += (data, length) => got.Add(Convert.ToHexString(data, 0, length));
            backend.Start();
            Assert.True(backend.IsActive);

            byte[] frame = { 1, 2, 3, 4, 5, 6, 7, 8 };
            backend.SendPacket(frame, 2, 4);
            Assert.Equal("03040506", wire.Sent);

            wire.Arrive(new byte[] { 0xAA, 0xBB, 0xCC }, 0, 3);
            wire.Arrive(new byte[] { 0, 0, 0xDD, 0xEE }, 2, 2);
            backend.PollOnce();
            Assert.Contains("AABBCC", got);
            Assert.Contains("DDEE", got);

            backend.Stop();
            Assert.False(backend.IsActive);
        }

        [Fact]
        public void ASendTheAdapterRefuses_IsCounted_AndIsNotThrown()
        {
            FakeWire wire = new FakeWire { SendError = new InvalidOperationException("the adapter is gone") };
            using AdapterEthernetBackend backend = new AdapterEthernetBackend(wire, "fake");
            backend.Start();
            Assert.Equal(0, backend.FailedSends);

            backend.SendPacket(new byte[] { 1, 2, 3 }, 0, 3);

            Assert.Equal(1, backend.FailedSends);
            Assert.Equal("the adapter is gone", backend.LastError);
        }

        [Fact]
        public void MissingNpcap_SaysNpcapIsNeeded_AndWhereToGetIt()
        {
            FakeWire wire = new FakeWire
            {
                StartError = new InvalidOperationException("adapters could not be listed", new DllNotFoundException("wpcap")),
            };
            using AdapterEthernetBackend backend = new AdapterEthernetBackend(wire, "fake");
            InvalidOperationException e = Assert.Throws<InvalidOperationException>(() => backend.Start());
            Assert.Contains("needs Npcap", e.Message);
            Assert.Contains("https://npcap.com", e.Message);
            Assert.False(backend.IsActive);
        }

        [Fact]
        public void AdapterMode_TakesAdapterAndPeer()
        {
            CosmosLinkConfig config = CosmosLinkSettings.Resolve(new Dictionary<string, string>
            {
                [CosmosLinkSettings.SystemId] = "19999",
                [CosmosLinkSettings.LinkId] = CosmosLinkSettings.LinkEthernet,
                [CosmosLinkSettings.EthernetModeId] = CosmosLinkSettings.EthernetAdapter,
                [CosmosLinkSettings.AdapterId] = @"\Device\NPF_{0000}",
                [CosmosLinkSettings.PeerSystemId] = "100",
            });

            Assert.Equal(CosmosLinkKind.EthernetAdapter, config.Kind);
            Assert.Equal(@"\Device\NPF_{0000}", config.Host);
            Assert.Equal((ushort)100, config.PeerSystem);
            Assert.False(config.IsHdlc);
        }

        [LiveNpcapFact]
        [Trait("Category", "RealNetwork")]
        public void Live_TwoBackendsOnOneAdapter_SeeEachOthersBroadcast()
        {
            PcapAdapter[] adapters = AdapterEthernetBackend.ListAdapters();
            for (int i = 0; i < adapters.Length; i++)
            {
                _output.WriteLine("adapter: " + adapters[i].ConnectionName + " | " + adapters[i].Description + " | " + adapters[i].PcapName);
            }

            // The default adapter: ND-Loopback when it exists, else the first.
            using AdapterEthernetBackend sender = new AdapterEthernetBackend(string.Empty);
            using AdapterEthernetBackend listener = new AdapterEthernetBackend(string.Empty);
            using ManualResetEventSlim seen = new ManualResetEventSlim(false);
            byte[] marker = { 0x52, 0x49, 0x4F, 0x2D, 0x43, 0x4F, 0x53, 0x4D };
            listener.OnPacketReceived += (data, length) =>
            {
                if (length >= 22 && data[12] == 0x88 && data[13] == 0xB5 && data.AsSpan(14, 8).SequenceEqual(marker))
                {
                    seen.Set();
                }
            };
            sender.Start();
            listener.Start();

            // Broadcast, from a locally made address, with the local experimental type 0x88B5.
            byte[] frame = new byte[60];
            for (int i = 0; i < 6; i++)
            {
                frame[i] = 0xFF;
            }

            frame[6] = 0x02;
            frame[11] = 0x01;
            frame[12] = 0x88;
            frame[13] = 0xB5;
            marker.CopyTo(frame, 14);
            // The sender learns its own address from its first frame and its next poll sets its kernel
            // filter, which drops frames from that address. Made to happen before the frames that are
            // counted: when both backends shared one pcap handle that filter hid the frames from the
            // listener too (2026-12-07), and the test failed only when the sender's poll thread got
            // there first. The first frame is waited for before the filter is set, so it cannot
            // arrive late and be counted.
            sender.SendPacket(frame, 0, frame.Length);
            Assert.True(seen.Wait(2000), "the first broadcast frame was not captured by the second backend");
            sender.PollOnce();
            seen.Reset();
            for (int tries = 0; tries < 10 && !seen.IsSet; tries++)
            {
                sender.SendPacket(frame, 0, frame.Length);
                seen.Wait(200);
            }

            _output.WriteLine("sender: " + sender.Description + "; frame seen by the second handle: " + seen.IsSet);
            _output.WriteLine("sender: " + sender.FailedSends + " failed sends, " + sender.FailedPolls + " failed reads, " + sender.LastError);
            _output.WriteLine("listener: " + listener.FailedSends + " failed sends, " + listener.FailedPolls + " failed reads, " + listener.LastError);
            Assert.True(seen.IsSet, "the broadcast frame was not captured by the second backend");
        }

        /// <summary>
        /// Runs only when Npcap lists at least one adapter on this computer.
        /// </summary>
        public sealed class LiveNpcapFactAttribute : FactAttribute
        {
            public LiveNpcapFactAttribute()
            {
                if (AdapterEthernetBackend.ListAdapters().Length == 0)
                {
                    Skip = "Npcap is not installed or lists no network adapter on this computer.";
                }
            }
        }

        // A polled backend with no wire: sends are recorded, arrivals wait for the next poll.
        private sealed class FakeWire : NetworkBackend
        {
            private readonly Queue<(byte[] Frame, int Offset, int Length)> _arrived = new Queue<(byte[] Frame, int Offset, int Length)>();

            public event NetworkFrameHandler? OnFrameReceived;

            public Exception? StartError { get; set; }

            public bool IsRunning { get; private set; }

            public Exception? SendError { get; set; }

            public string Sent { get; private set; } = string.Empty;

            public void Arrive(byte[] frame, int offset, int length)
            {
                _arrived.Enqueue((frame, offset, length));
            }

            public void Send(byte[] frame, int offset, int length)
            {
                if (SendError != null)
                {
                    throw SendError;
                }

                Sent = Convert.ToHexString(frame, offset, length);
            }

            public void Poll()
            {
                while (_arrived.Count > 0)
                {
                    (byte[] frame, int offset, int length) = _arrived.Dequeue();
                    OnFrameReceived?.Invoke(frame, offset, length);
                }
            }

            public void Start()
            {
                if (StartError != null)
                {
                    throw StartError;
                }

                IsRunning = true;
            }

            public void Stop()
            {
                IsRunning = false;
            }
        }
    }
}
