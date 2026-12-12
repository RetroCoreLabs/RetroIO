//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using RetroIO.Protocols.Xmsg.Fa;
using RetroIO.Protocols.Xmsg.Hosting.FileSources;
using RetroIO.Protocols.Xmsg.Node.Services;
using RetroIO.Protocols.Xmsg.Servers.Fa;
using Xunit;
using Xunit.Abstractions;

namespace RetroIO.Protocols.Xmsg.Hosting.Tests
{
    /// <summary>
    /// A measurement on a PRIVATE D100 copy, not a check: fills the seats of D100's real
    /// <c>*FA-SERVER</c> with connect letters that are never closed, and records every frame,
    /// so the answer to the letter that finds no free seat can be read.
    /// </summary>
    /// <remarks>
    /// Written 2026-12-12 for BUGS.md "FaServer full": our file server says nothing when all its
    /// seats are taken, because what a real SINTRAN file server answers was never captured. It
    /// sends one letter at a time from a new session port of its own, each after the one before
    /// was answered or 20 s passed, and stops at the first answer that is not a connection
    /// confirmation (<c>07D2</c>), at the first letter nothing answers, or after
    /// <see cref="MostLetters"/>. The seats are left taken, so the copy must be restarted after.
    /// NEVER run it against the real D100.
    /// </remarks>
    public sealed class CosmosSeatsLiveTests
    {
        private const int MostLetters = 40;

        private readonly ITestOutputHelper _output;
        private readonly List<string> _lines = new List<string>();

        public CosmosSeatsLiveTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [LiveD100Fact]
        public async Task Seats_FilledWithConnectLetters_RecordsTheAnswerToTheFirstThatFindsNone()
        {
            using TempFolder state = new TempFolder();
            string? kept = Environment.GetEnvironmentVariable("RETROIO_D100_STATE_FOLDER");
            CosmosLinkConfig config = CosmosLinkSettings.Resolve(new Dictionary<string, string>
            {
                [CosmosLinkSettings.SystemId] = "19999",
                [CosmosLinkSettings.LinkId] = CosmosLinkSettings.LinkHdlc,
                [CosmosLinkSettings.HdlcModeId] = CosmosLinkSettings.HdlcTcpClient,
                [CosmosLinkSettings.HdlcHostId] = "127.0.0.1",
                [CosmosLinkSettings.HdlcPortId] = LiveD100FactAttribute.Port.ToString(),
            });
            XmsgLogHandler log = line => { lock (_lines) { _lines.Add(DateTime.Now.ToString("HH:mm:ss.fff") + " " + line); } };
            using CosmosLink link = await CosmosLink.OpenAsync(
                config, string.IsNullOrWhiteSpace(kept) ? state.Path : kept, log, TimeSpan.FromSeconds(30), CancellationToken.None, null, true);
            try
            {
                ConnectLettersJob job = new ConnectLettersJob(MostLetters);
                await link.RunAsync(job, CancellationToken.None);
                log("[test] letters sent " + job.Sent + ", confirmed " + job.Confirmed + ", ended because: " + job.EndReason);
            }
            finally
            {
                StringBuilder all = new StringBuilder();
                lock (_lines)
                {
                    for (int i = 0; i < _lines.Count; i++)
                    {
                        _output.WriteLine(_lines[i]);
                        all.Append(_lines[i]).Append('\n');
                    }
                }

                string folder = Path.Combine(AppContext.BaseDirectory, "live-logs");
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder, "Seats-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".log"), all.ToString());
            }
        }

        /// <summary>
        /// Sends <c>*FA-SERVER</c> connect letters one after another from new session ports and
        /// never closes a conversation.
        /// </summary>
        private sealed class ConnectLettersJob : ICosmosJob
        {
            private static readonly TimeSpan AnswerWait = TimeSpan.FromSeconds(20);

            // After the letter that ended the run, keep the line open to catch repeats.
            private static readonly TimeSpan TailWait = TimeSpan.FromSeconds(60);

            private readonly int _most;
            private readonly TaskCompletionSource<bool> _done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            private readonly HashSet<ushort> _ports = new HashSet<ushort>();
            private ushort _port;
            private bool _waiting;
            private DateTime _sentAt;
            private DateTime _endAt;

            // Set when the peer sends a reachability request (19h) while a letter waits for its
            // answer: the exchange that follows hands that letter back to us (measured on D100
            // 2026-12-12, the same as the name-table walk), so it must be sent again.
            private volatile bool _handedBack;

            // The peer's system number, kept from the last Tick for OnFrame.
            private ushort _peer;
            private volatile bool _finished;

            public ConnectLettersJob(int most)
            {
                _most = most;
                EndReason = "not ended";
            }

            public int Sent { get; private set; }

            public int Confirmed { get; private set; }

            public string EndReason { get; private set; }

            public Task Completion => _done.Task;

            public bool IsFinished => _finished;

            public ushort Port => _port;

            public void OnFrame(XmsgFrame frame)
            {
                if (_waiting && frame.Header.Subtype == SintranPacketSubtype.ReachabilityRequest && frame.Header.SourceNode == _peer)
                {
                    _handedBack = true;
                    return;
                }

                if (!_waiting || frame.SubHeader == null || frame.SubHeader.DestinationPort != _port)
                {
                    return;
                }

                byte[] body = frame.GetBodyBytes();
                if (body.Length < 2)
                {
                    return;
                }

                _waiting = false;
                ushort type = (ushort)((body[0] << 8) | body[1]);
                if (type == 0x07D2)
                {
                    Confirmed++;
                    return;
                }

                End("letter " + Sent + " answered with message type 0x" + type.ToString("X4"));
            }

            public void Tick(CosmosLink link)
            {
                if (_endAt != default)
                {
                    if (DateTime.UtcNow >= _endAt)
                    {
                        _finished = true;
                        _done.TrySetResult(true);
                    }

                    return;
                }

                _peer = link.PeerSystem;
                if (_waiting && _handedBack)
                {
                    _handedBack = false;
                    link.Write("[seats] letter " + Sent + " handed back by a reachability exchange; sent again");
                    SendLetter(link);
                    return;
                }

                if (_waiting)
                {
                    if (DateTime.UtcNow - _sentAt > AnswerWait)
                    {
                        End("letter " + Sent + " not answered in " + AnswerWait.TotalSeconds + " s");
                    }

                    return;
                }

                if (Sent >= _most)
                {
                    End(_most + " letters sent, all confirmed");
                    return;
                }

                _port = link.Host.ServerHost.AllocateSessionPort();
                _ports.Add(_port);
                Sent++;
                link.Write("[seats] letter " + Sent + " from port 0x" + _port.ToString("X4"));
                SendLetter(link);
            }

            /// <summary>
            /// Sends the connect letter from the current session port, at the next datagram count.
            /// </summary>
            /// <param name="link">
            /// The open link.
            /// </param>
            private void SendLetter(CosmosLink link)
            {
                byte[] body = FaConnectLetter.BuildBody(0x1B, FaServer.ServerName, "D" + link.PeerSystem, 0x0002);
                XmsgFrame letter = link.Host.ServerHost.BuildBodyDatagram(
                    link.PeerSystem,
                    link.PeerSystem,
                    clientPort: 0x0000,
                    sourcePort: _port,
                    xmcsm: (ushort)body.Length,
                    frameFlags: (byte)XmsgFrameFlags.Setup,
                    role: (byte)(XmsgSendOptions.WaitForTransfer | XmsgSendOptions.WakeOnStatus
                        | XmsgSendOptions.HighPriority | XmsgSendOptions.RoutedLetter),
                    body: body,
                    answeredFlags1: XmsgAnsweredFlags1.None);
                link.Host.Transport.Send(new ReadOnlySpan<byte>(letter.ToArray()));
                _sentAt = DateTime.UtcNow;
                _waiting = true;
            }

            public void Fail(Exception error)
            {
                EndReason = "failed: " + error.Message;
                _finished = true;
                _done.TrySetResult(true);
            }

            public void Cancel()
            {
                _finished = true;
                _done.TrySetResult(true);
            }

            private void End(string reason)
            {
                EndReason = reason;
                _endAt = DateTime.UtcNow + TailWait;
            }
        }
    }
}
