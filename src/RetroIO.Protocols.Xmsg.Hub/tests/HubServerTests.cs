//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Net.Sockets;
using System.Threading;

using RetroIO.Protocols.Xmsg.Hub;

using Xunit;

namespace RetroIO.Protocols.Xmsg.Hub.Tests
{
    /// <summary>
    /// Gate for the virtual Ethernet segment: a frame from one member reaches every other member
    /// and never the sender, a member that stops reading cannot stall the others, and a hub refuses
    /// a frame that has been round a loop.
    /// </summary>
    public sealed class HubServerTests
    {
        /// <summary>
        /// Handshake magic 'R' 'E' 'T' 'H'.
        /// </summary>
        private static readonly byte[] Magic = { 0x52, 0x45, 0x54, 0x48 };

        /// <summary>
        /// A test client that joins a hub the same way a machine does.
        /// </summary>
        private sealed class TestMember : IDisposable
        {
            private readonly TcpClient _client;
            private readonly NetworkStream _stream;

            /// <summary>
            /// Connects and completes the handshake.
            /// </summary>
            /// <param name="port">
            /// The hub's port.
            /// </param>
            /// <param name="role">
            /// The role byte to announce (1 machine, 2 hub).
            /// </param>
            public TestMember(int port, byte role)
            {
                _client = new TcpClient();
                _client.Connect("127.0.0.1", port);
                _client.NoDelay = true;
                _stream = _client.GetStream();

                byte[] hello = { Magic[0], Magic[1], Magic[2], Magic[3], role };
                _stream.Write(hello, 0, hello.Length);
                _stream.Flush();

                byte[] peer = new byte[5];
                ReadExactly(peer, 5);
                Role = role;
            }

            /// <summary>
            /// Gets the role this member announced.
            /// </summary>
            public byte Role { get; }

            /// <summary>
            /// Sends one frame with the length prefix.
            /// </summary>
            /// <param name="payload">
            /// The bytes to send.
            /// </param>
            public void Send(byte[] payload)
            {
                byte[] buffer = new byte[2 + payload.Length];
                buffer[0] = (byte)(payload.Length >> 8);
                buffer[1] = (byte)(payload.Length & 0xFF);
                Buffer.BlockCopy(payload, 0, buffer, 2, payload.Length);
                _stream.Write(buffer, 0, buffer.Length);
                _stream.Flush();
            }

            /// <summary>
            /// Reads one frame, or returns null when nothing arrives in time.
            /// </summary>
            /// <param name="timeoutMs">
            /// How long to wait.
            /// </param>
            /// <returns>
            /// The frame payload, or null.
            /// </returns>
            public byte[]? Receive(int timeoutMs)
            {
                _client.ReceiveTimeout = timeoutMs;
                byte[] prefix = new byte[2];
                if (!TryReadExactly(prefix, 2))
                {
                    return null;
                }

                int length = (prefix[0] << 8) | prefix[1];
                byte[] body = new byte[length];
                return TryReadExactly(body, length) ? body : null;
            }

            /// <inheritdoc />
            public void Dispose()
            {
                try { _stream.Dispose(); } catch (Exception) { }
                try { _client.Dispose(); } catch (Exception) { }
            }

            private void ReadExactly(byte[] buffer, int count)
            {
                if (!TryReadExactly(buffer, count))
                {
                    throw new InvalidOperationException("handshake did not complete");
                }
            }

            private bool TryReadExactly(byte[] buffer, int count)
            {
                int got = 0;
                while (got < count)
                {
                    int n;
                    try
                    {
                        n = _stream.Read(buffer, got, count - got);
                    }
                    catch (Exception)
                    {
                        return false;
                    }

                    if (n <= 0)
                    {
                        return false;
                    }

                    got += n;
                }

                return true;
            }
        }

        /// <summary>
        /// Builds a frame that looks like ND/COSMOS traffic, with a marker byte to identify it.
        /// </summary>
        /// <param name="marker">
        /// A byte placed in the payload.
        /// </param>
        /// <returns>
        /// The frame bytes.
        /// </returns>
        private static byte[] Frame(byte marker)
        {
            byte[] frame = new byte[64];
            for (int i = 0; i < 6; i++)
            {
                frame[i] = 0xFF;             // broadcast destination
            }

            frame[6] = 0x08;
            frame[7] = 0x00;
            frame[8] = 0x26;                 // ND vendor prefix
            frame[12] = 0x00;
            frame[13] = 0x0E;                // 802.3 LENGTH, not an EtherType
            frame[14] = 0xA8;                // LLC DSAP
            frame[15] = 0xA8;                // LLC SSAP
            frame[16] = 0x03;                // UI
            frame[17] = marker;
            return frame;
        }

        /// <summary>
        /// Builds a full-size frame, used where the point is to move enough bytes to fill a
        /// socket buffer rather than to check the contents.
        /// </summary>
        /// <param name="marker">
        /// A byte placed in the payload.
        /// </param>
        /// <param name="size">
        /// Total frame size in bytes.
        /// </param>
        /// <returns>
        /// The frame bytes.
        /// </returns>
        private static byte[] BigFrame(byte marker, int size)
        {
            byte[] frame = new byte[size];
            for (int i = 0; i < 6; i++)
            {
                frame[i] = 0xFF;
            }

            frame[6] = 0x08;
            frame[7] = 0x00;
            frame[8] = 0x26;
            frame[14] = 0xA8;
            frame[15] = 0xA8;
            frame[16] = 0x03;
            frame[17] = marker;
            return frame;
        }

        /// <summary>
        /// Memory over many rounds (plan Phase 14): 30 rounds, each of 16 machines that join, each
        /// send 50 frames that every other machine must receive, and leave. After every round no
        /// member may be left; the memory in use after a full collection is printed per round.
        /// </summary>
        /// <remarks>
        /// SENT IN STEPS. Each step every machine sends one frame, and the next step waits until every
        /// machine has received the 15 frames of this one. The hub drops copies for a member that falls
        /// more than <see cref="HubServer.MemberQueueDepth"/> frames behind, on purpose (a slow member must
        /// not stall the segment). Until 2026-11-30 all 800 frames went out in about 50 ms, so on a busy
        /// machine one member's sending thread could fall 256 behind and the hub dropped by design: GitHub
        /// run 46431593920, "round 5: machine 0 got 691 of 750 frames". That is the hub doing what it says,
        /// not a lost frame. This test is about frames arriving and members leaving round after round, so
        /// it keeps every member far below the queue depth and checks the hub dropped nothing.
        /// </remarks>
        [Fact]
        [Trait("Category", "Load")]
        public void Memory_ThirtyRoundsOfJoinSendLeave_EveryFrameArrives_NoMemberIsLeft()
        {
            const int Machines = 16;
            const int FramesEach = 50;
            HubServer hub = new HubServer(0);
            hub.Start();
            try
            {
                for (int round = 0; round < 30; round++)
                {
                    TestMember[] members = new TestMember[Machines];
                    for (int i = 0; i < Machines; i++)
                    {
                        members[i] = new TestMember(hub.Port, HubServer.RoleMachine);
                    }

                    Stopwatch joined = Stopwatch.StartNew();
                    while (hub.MemberCount != Machines && joined.ElapsedMilliseconds < 10000)
                    {
                        Thread.Sleep(10);
                    }

                    Assert.Equal(Machines, hub.MemberCount);

                    long droppedBefore = hub.FramesDroppedSlow;
                    int[] got = new int[Machines];
                    Thread[] readers = new Thread[Machines];
                    for (int i = 0; i < Machines; i++)
                    {
                        int me = i;
                        readers[me] = new Thread(() =>
                        {
                            int expected = (Machines - 1) * FramesEach;
                            while (Volatile.Read(ref got[me]) < expected && members[me].Receive(10000) != null)
                            {
                                Interlocked.Increment(ref got[me]);
                            }
                        });
                        readers[me].Start();
                    }

                    for (int n = 0; n < FramesEach; n++)
                    {
                        for (int i = 0; i < Machines; i++)
                        {
                            byte[] frame = Frame((byte)i);
                            frame[11] = (byte)i;
                            members[i].Send(frame);
                        }

                        // Wait for the real signal: every machine has this step's frames from the other 15.
                        int stepTotal = (n + 1) * (Machines - 1);
                        for (int i = 0; i < Machines; i++)
                        {
                            Stopwatch step = Stopwatch.StartNew();
                            while (Volatile.Read(ref got[i]) < stepTotal && step.ElapsedMilliseconds < 10000)
                            {
                                Thread.Sleep(1);
                            }

                            Assert.True(Volatile.Read(ref got[i]) >= stepTotal,
                                $"round {round} step {n}: machine {i} got {Volatile.Read(ref got[i])} of {stepTotal} frames, hub dropped {hub.FramesDroppedSlow - droppedBefore} as slow");
                        }
                    }

                    for (int i = 0; i < Machines; i++)
                    {
                        readers[i].Join(30000);
                        Assert.True(got[i] == (Machines - 1) * FramesEach, $"round {round}: machine {i} got {got[i]} of {(Machines - 1) * FramesEach} frames");
                        members[i].Dispose();
                    }

                    Assert.Equal(droppedBefore, hub.FramesDroppedSlow);

                    Stopwatch gone = Stopwatch.StartNew();
                    while (hub.MemberCount != 0 && gone.ElapsedMilliseconds < 10000)
                    {
                        Thread.Sleep(20);
                    }

                    Assert.Equal(0, hub.MemberCount);
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    GC.Collect();
                    Console.WriteLine($"round {round}: {GC.GetTotalMemory(false)} bytes in use, members {hub.MemberCount}");
                }
            }
            finally
            {
                hub.Stop();
            }
        }

        /// <summary>
        /// Load (plan Phase 14): 16 machines each send 200 broadcast frames at the same time, at a
        /// steady pace, while reading. Every machine must receive every frame of every other machine, exactly once, and
        /// none of its own; nothing may be dropped as slow; and once all have hung up the hub has no
        /// member left.
        /// </summary>
        [Fact]
        [Trait("Category", "Load")]
        public void Load_ManyMachinesSendAtOnce_EveryFrameReachesEveryOther_AndNoMemberIsLeft()
        {
            const int Machines = 16;
            const int FramesEach = 200;
            HubServer hub = new HubServer(0);
            hub.Start();

            try
            {
                TestMember[] members = new TestMember[Machines];
                for (int i = 0; i < Machines; i++)
                {
                    members[i] = new TestMember(hub.Port, HubServer.RoleMachine);
                }

                // Wait for the real signal: the hub has every machine as a member.
                Stopwatch joined = Stopwatch.StartNew();
                while (hub.MemberCount != Machines && joined.ElapsedMilliseconds < 10000)
                {
                    Thread.Sleep(10);
                }

                Assert.Equal(Machines, hub.MemberCount);

                // seen[receiver][sender * FramesEach + n]: how often that frame arrived.
                int[][] seen = new int[Machines][];
                int[] received = new int[Machines];
                Thread[] readers = new Thread[Machines];
                for (int i = 0; i < Machines; i++)
                {
                    int me = i;
                    seen[me] = new int[Machines * FramesEach];
                    readers[me] = new Thread(() =>
                    {
                        int expected = (Machines - 1) * FramesEach;
                        int got = 0;
                        while (got < expected)
                        {
                            byte[]? frame = members[me].Receive(10000);
                            if (frame == null)
                            {
                                return;
                            }

                            seen[me][frame[17] * FramesEach + ((frame[18] << 8) | frame[19])]++;
                            got++;
                            Interlocked.Increment(ref received[me]);
                        }
                    });
                    readers[me].Start();
                }

                // SENT IN STEPS. In each step all 16 machines send 10 frames at the same time from their
                // own threads, and the next step starts only when every machine has the step's 150 frames
                // from the other 15. The hub drops copies for a member that falls more than
                // HubServer.MemberQueueDepth (256) frames behind, on purpose, so a slow member cannot stall
                // the segment. Until 2026-11-30 the senders only paused 1 ms every 10 frames, so all 3,000
                // frames to a member could pile up in its queue when its sending thread was held up on a
                // busy machine, and the hub dropped them as designed. With one member's sending thread
                // held 2 s that failed 3 of 3. This test is about every frame reaching every other machine
                // when all send at once, so each member stays far below the queue depth.
                const int FramesPerStep = 10;
                const int Steps = FramesEach / FramesPerStep;
                using Barrier stepStart = new Barrier(Machines + 1);
                using Barrier stepSent = new Barrier(Machines + 1);
                System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
                Thread[] senders = new Thread[Machines];
                for (int i = 0; i < Machines; i++)
                {
                    int me = i;
                    senders[me] = new Thread(() =>
                    {
                        for (int s = 0; s < Steps; s++)
                        {
                            stepStart.SignalAndWait();
                            for (int k = 0; k < FramesPerStep; k++)
                            {
                                int n = s * FramesPerStep + k;
                                byte[] frame = Frame((byte)me);
                                frame[11] = (byte)me;            // each machine its own source address
                                frame[18] = (byte)(n >> 8);
                                frame[19] = (byte)n;
                                members[me].Send(frame);
                            }

                            stepSent.SignalAndWait();
                        }
                    });
                    senders[me].Start();
                }

                for (int s = 0; s < Steps; s++)
                {
                    stepStart.SignalAndWait();
                    stepSent.SignalAndWait();

                    // Wait for the real signal: every machine has this step's frames from the other 15.
                    int stepTotal = (s + 1) * FramesPerStep * (Machines - 1);
                    for (int i = 0; i < Machines; i++)
                    {
                        System.Diagnostics.Stopwatch step = System.Diagnostics.Stopwatch.StartNew();
                        while (Volatile.Read(ref received[i]) < stepTotal && step.ElapsedMilliseconds < 10000)
                        {
                            Thread.Sleep(1);
                        }

                        Assert.True(Volatile.Read(ref received[i]) >= stepTotal,
                            $"step {s}: machine {i} got {Volatile.Read(ref received[i])} of {stepTotal} frames, hub dropped {hub.FramesDroppedSlow} as slow");
                    }
                }

                for (int i = 0; i < Machines; i++)
                {
                    senders[i].Join(60000);
                    readers[i].Join(60000);
                }

                clock.Stop();

                int missing = 0;
                for (int r = 0; r < Machines; r++)
                {
                    for (int k = 0; k < Machines * FramesEach; k++)
                    {
                        if (k / FramesEach != r && seen[r][k] == 0)
                        {
                            missing++;
                        }
                    }
                }

                Console.WriteLine($"hub: in {hub.FramesIn}, forwarded {hub.FramesForwarded}, dropped slow {hub.FramesDroppedSlow}, loop {hub.FramesDroppedLoop}, ttl {hub.FramesDroppedTtl}; frames missing at the machines {missing}");

                for (int r = 0; r < Machines; r++)
                {
                    for (int sender = 0; sender < Machines; sender++)
                    {
                        for (int n = 0; n < FramesEach; n++)
                        {
                            int expectedCount = sender == r ? 0 : 1;
                            Assert.True(seen[r][sender * FramesEach + n] == expectedCount,
                                $"machine {r} got frame {n} of machine {sender} {seen[r][sender * FramesEach + n]} times, expected {expectedCount}");
                        }
                    }
                }

                Assert.Equal(0, hub.FramesDroppedSlow);
                Console.WriteLine($"{Machines} machines, {Machines * FramesEach} frames in, {hub.FramesForwarded} forwarded, in {clock.ElapsedMilliseconds} ms");

                for (int i = 0; i < Machines; i++)
                {
                    members[i].Dispose();
                }

                System.Diagnostics.Stopwatch gone = System.Diagnostics.Stopwatch.StartNew();
                while (hub.MemberCount != 0 && gone.ElapsedMilliseconds < 10000)
                {
                    Thread.Sleep(50);
                }

                Assert.Equal(0, hub.MemberCount);
            }
            finally
            {
                hub.Stop();
            }
        }

        /// <summary>
        /// A frame from one member is delivered to every other member and is not echoed back to
        /// the member that sent it.
        /// </summary>
        [Fact]
        public void FrameReachesEveryOtherMember_ButNotTheSender()
        {
            HubServer hub = new HubServer(0);
            hub.Start();

            try
            {
                using TestMember a = new TestMember(hub.Port, HubServer.RoleMachine);
                using TestMember b = new TestMember(hub.Port, HubServer.RoleMachine);
                using TestMember c = new TestMember(hub.Port, HubServer.RoleMachine);

                Thread.Sleep(200);
                a.Send(Frame(0x5A));

                byte[]? gotB = b.Receive(5000);
                byte[]? gotC = c.Receive(5000);

                Assert.NotNull(gotB);
                Assert.NotNull(gotC);
                Assert.Equal(0x5A, gotB![17]);
                Assert.Equal(0x5A, gotC![17]);

                // A hub never sends a frame back out of the port it arrived on.
                Assert.Null(a.Receive(500));
            }
            finally
            {
                hub.Stop();
            }
        }

        /// <summary>
        /// THE ONE THAT MATTERS. A member that stops reading must not stop the others being served.
        /// The same mistake in the UDP backend - delivering on the receive thread - let one stuck
        /// consumer silently kill all traffic.
        /// </summary>
        [Fact]
        public void SlowMember_DoesNotStallTheOthers()
        {
            HubServer hub = new HubServer(0);
            hub.Start();

            try
            {
                using TestMember sender = new TestMember(hub.Port, HubServer.RoleMachine);
                using TestMember healthy = new TestMember(hub.Port, HubServer.RoleMachine);
                using TestMember stuck = new TestMember(hub.Port, HubServer.RoleMachine);

                Thread.Sleep(200);

                // A member that simply does not call read is NOT yet backed up: the operating
                // system's own receive buffer swallows tens of kilobytes first, and only when THAT
                // is full does our queue start filling. Small frames therefore prove nothing - the
                // first version of this test sent 768 x 64 bytes, which fits in the socket buffer,
                // so nothing ever overflowed and the test failed for the wrong reason.
                //
                // Full-size frames and enough of them push past the socket buffer and into the
                // queue, which is what actually exercises the drop path.
                const int count = 2000;
                const int frameSize = 1500;
                int healthyGot = 0;

                Thread drain = new Thread(() =>
                {
                    for (int i = 0; i < count; i++)
                    {
                        if (healthy.Receive(3000) == null)
                        {
                            break;
                        }

                        Interlocked.Increment(ref healthyGot);
                    }
                });
                drain.IsBackground = true;
                drain.Start();

                // The sender stays at most 64 frames ahead of the healthy member. Unpaced, it sent all
                // 2000 faster than a slow machine (the GitHub runner) could read them, so the healthy
                // member's own queue filled too and the hub rightly dropped ITS frames as well: it got
                // exactly MemberQueueDepth (256) and then nothing. Paced, only the member that reads
                // nothing at all falls behind, which is what this test is about.
                for (int i = 0; i < count; i++)
                {
                    int sent = i;
                    Assert.True(
                        SpinWait.SpinUntil(() => Volatile.Read(ref healthyGot) > sent - 64, 10000),
                        $"the healthy member stopped receiving at {Volatile.Read(ref healthyGot)} of {count}");
                    sender.Send(BigFrame((byte)(i & 0xFF), frameSize));
                }

                drain.Join(30000);

                // The healthy member keeps being served even though "stuck" never read a byte.
                Assert.True(
                    healthyGot > HubServer.MemberQueueDepth,
                    $"healthy member only received {healthyGot} of {count} - a stuck member stalled the segment");

                Assert.True(
                    hub.FramesDroppedSlow > 0,
                    $"the stuck member should have overflowed and been counted (dropped {hub.FramesDroppedSlow})");
            }
            finally
            {
                hub.Stop();
            }
        }

        /// <summary>
        /// A frame arriving from another hub carrying THIS hub's own origin id has been round a
        /// circle, and must be dropped rather than repeated forever.
        /// </summary>
        [Fact]
        public void FrameThatHasBeenRoundALoop_IsDropped()
        {
            HubServer hub = new HubServer(0);
            hub.Start();

            try
            {
                using TestMember peerHub = new TestMember(hub.Port, HubServer.RoleHub);
                using TestMember machine = new TestMember(hub.Port, HubServer.RoleMachine);

                Thread.Sleep(200);

                // A hub link's unit is [ttl][originId(4)][frame]. Stamp it with the hub's OWN id.
                byte[] frame = Frame(0x77);
                byte[] unit = new byte[5 + frame.Length];
                unit[0] = HubServer.InitialTtl;
                unit[1] = (byte)(hub.OriginId >> 24);
                unit[2] = (byte)(hub.OriginId >> 16);
                unit[3] = (byte)(hub.OriginId >> 8);
                unit[4] = (byte)hub.OriginId;
                Buffer.BlockCopy(frame, 0, unit, 5, frame.Length);

                peerHub.Send(unit);

                Assert.Null(machine.Receive(1000));
                Assert.True(hub.FramesDroppedLoop > 0, "the looped frame should have been counted as such");
            }
            finally
            {
                hub.Stop();
            }
        }

        /// <summary>
        /// A frame whose hop count has run out is dropped, so a chain of hubs cannot carry it for
        /// ever even if the origin check somehow misses it.
        /// </summary>
        [Fact]
        public void FrameWithNoHopsLeft_IsDropped()
        {
            HubServer hub = new HubServer(0);
            hub.Start();

            try
            {
                using TestMember peerHub = new TestMember(hub.Port, HubServer.RoleHub);
                using TestMember machine = new TestMember(hub.Port, HubServer.RoleMachine);

                Thread.Sleep(200);

                byte[] frame = Frame(0x33);
                byte[] unit = new byte[5 + frame.Length];
                unit[0] = 0;            // no hops left
                unit[1] = 0xDE;         // some other hub's id, so the loop check does not fire
                unit[2] = 0xAD;
                unit[3] = 0xBE;
                unit[4] = 0xEF;
                Buffer.BlockCopy(frame, 0, unit, 5, frame.Length);

                peerHub.Send(unit);

                Assert.Null(machine.Receive(1000));
                Assert.True(hub.FramesDroppedTtl > 0);
            }
            finally
            {
                hub.Stop();
            }
        }

        /// <summary>
        /// A machine's frame reaches a hub member wrapped in the loop markers, and the frame itself
        /// is unchanged - a machine link stays byte-identical to what machines already speak.
        /// </summary>
        [Fact]
        public void FrameToAHubMember_CarriesTheMarkers_AndTheFrameIsUnchanged()
        {
            HubServer hub = new HubServer(0);
            hub.Start();

            try
            {
                using TestMember machine = new TestMember(hub.Port, HubServer.RoleMachine);
                using TestMember peerHub = new TestMember(hub.Port, HubServer.RoleHub);

                Thread.Sleep(200);
                machine.Send(Frame(0x42));

                byte[]? unit = peerHub.Receive(5000);
                Assert.NotNull(unit);
                Assert.True(unit!.Length > 5);

                Assert.Equal(HubServer.InitialTtl - 1, unit[0]);   // one hop consumed

                uint origin = ((uint)unit[1] << 24) | ((uint)unit[2] << 16)
                            | ((uint)unit[3] << 8) | unit[4];
                Assert.Equal(hub.OriginId, origin);

                // The frame after the markers is exactly what the machine sent.
                Assert.Equal(0x42, unit[5 + 17]);
                Assert.Equal(0xA8, unit[5 + 14]);
            }
            finally
            {
                hub.Stop();
            }
        }
    }
}
