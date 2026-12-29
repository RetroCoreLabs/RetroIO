//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using RetroIO.Protocols.Xmsg.Hosting.FileSources;
using RetroIO.Protocols.Xmsg.Hosting.Tests;
using RetroIO.Protocols.Xmsg.Ndfs;
using RetroIO.Protocols.Xmsg.Plugins.Server;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;
using RetroIO.Telemetry;

using Xunit;
using Xunit.Abstractions;

namespace RetroIO.Protocols.Xmsg.Plugins.Tests
{
    /// <summary>
    /// The node with only its own system number set: the machine on an HDLC line is learned from the line, and the
    /// COSMOS file server follows its switch while the node runs.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Ronny, 2026-12-25: the node does not need the number of the machine it talks to; it learns it over the HDLC
    /// wire in the link start. Measured in the D100-D102 recording
    /// <c>2026-07-05-1629-tad-three-connect-sessions-with-d102-reboot-d100-d102.pcapng</c>: each side's SABM, UA and
    /// RR carry its own system number in their first two bytes (<c>01 3F 00 64</c> from D100, <c>01 3F 00 66</c> from
    /// D102). <c>LapbLayer.PeerNode</c> reads those bytes.
    /// </para>
    /// <para>
    /// The far end is the real COSMOS file source over a crossed in-memory serial cable, as in
    /// <see cref="XmsgNodeHdlcTests"/>.
    /// </para>
    /// </remarks>
    public sealed class XmsgNodeNoPeerTests
    {
        private const ushort ClientSystem = 19999;
        private const ushort NodeSystem = 102;
        private const string NodeMachine = "D102";

        /// <summary>
        /// How long the node gets to take up a file server switched on or off while it runs.
        /// </summary>
        private static readonly TimeSpan SwitchWait = TimeSpan.FromSeconds(20);

        /// <summary>
        /// How long a listing may take after the switch-off, when a conversation that was already open gets no answer.
        /// </summary>
        /// <remarks>
        /// Only for that step. A listing that is answered takes many questions and answers, and the first one also reads
        /// the node's whole name table; with this limit on them too, a slow computer ran out of time before the file
        /// server was asked (GitHub build 52546778838, 2026-12-29).
        /// </remarks>
        private static readonly TimeSpan DeadConversationLimit = TimeSpan.FromSeconds(5);

        private readonly ITestOutputHelper _output;
        private readonly List<string> _lines = new List<string>();

        public XmsgNodeNoPeerTests(ITestOutputHelper output)
        {
            _output = output;
        }

        /// <summary>
        /// No peer number set: the node starts, learns machine 19999 from the line's link start, routes to it, and the
        /// machine lists and reads the node's files.
        /// </summary>
        /// <returns>
        /// The test.
        /// </returns>
        [Fact]
        public async Task HdlcSerialLine_NoPeerNumber_NodeLearnsTheMachine_AndServesFiles()
        {
            using TestFolders folders = new TestFolders();
            CrossedStreams cable = new CrossedStreams();
            XmsgNodeService service = new XmsgNodeService(SerialNode(cable, folders, new FaUserFolders(folders.Served), null), null);
            try
            {
                await service.StartAsync(CancellationToken.None);
                using IFileSource source = await OpenClient(cable, folders).WaitAsync(TimeSpan.FromSeconds(30));

                IReadOnlyList<FileMetadata> files = await source.ListAsync("/" + NodeMachine);
                Assert.True(files.Count > 0, "the node's file server listed no files");

                XmsgNodeRoute[] routes = service.Routes();
                Assert.Single(routes);
                Assert.Equal(ClientSystem, routes[0].System);
                Assert.Equal(0, routes[0].Through);
                Assert.True(routes[0].Up, "the learned machine's route is up");
                Assert.True(service.PeerHeard);
            }
            finally
            {
                await Stop(service);
            }
        }

        /// <summary>
        /// The file server is off when the node starts, is switched on while it runs and is served without a restart,
        /// then switched off and no longer served.
        /// </summary>
        /// <returns>
        /// The test.
        /// </returns>
        [Fact]
        public async Task FileServer_SwitchedOnAndOffWhileTheNodeRuns_IsServedAndThenNot()
        {
            using TestFolders folders = new TestFolders();
            CrossedStreams cable = new CrossedStreams();
            FaPackSet packs = FaPackSet.Single(new FaUserFolders(folders.Served));
            FaPackSet? switchedOn = null;
            XmsgNodeService service = new XmsgNodeService(SerialNode(cable, folders, null, () => Volatile.Read(ref switchedOn)), null);
            try
            {
                await service.StartAsync(CancellationToken.None);
                using IFileSource source = await OpenClient(cable, folders).WaitAsync(TimeSpan.FromSeconds(30));
                Assert.Equal(Answer.Refused, await Lists(source, SwitchWait));

                Volatile.Write(ref switchedOn, packs);
                Assert.True(await WaitForLists(source, Answer.Listed, SwitchWait), "the file server switched on while the node runs was not served within " + SwitchWait.TotalSeconds + " s");

                Volatile.Write(ref switchedOn, null);
                Assert.True(await WaitForLists(source, Answer.Refused, DeadConversationLimit), "the file server switched off while the node runs was still served after " + SwitchWait.TotalSeconds + " s");
            }
            finally
            {
                await Stop(service);
            }
        }

        /// <summary>
        /// The same node object switched off, its settings changed, and switched on again (what RetroServer's switch
        /// does) runs with the new settings, not the ones it was made with.
        /// </summary>
        /// <returns>
        /// The test.
        /// </returns>
        [Fact]
        public async Task SwitchedOnAgain_ReadsItsSettingsAgain()
        {
            using TestFolders folders = new TestFolders();
            CrossedStreams cable = new CrossedStreams();
            ushort number = 0;
            XmsgNodeService service = new XmsgNodeService(
                () =>
                {
                    XmsgNodeServiceOptions options = SerialNode(cable, folders, null, null);
                    options.SystemNumber = number;
                    return options;
                },
                null);
            try
            {
                // First start with no own number: the node refuses to start, and the start says why.
                InvalidOperationException refused = await Assert.ThrowsAsync<InvalidOperationException>(() => service.StartAsync(CancellationToken.None));
                Assert.Contains("own system number is required", refused.Message, StringComparison.Ordinal);
                await service.StopAsync(CancellationToken.None);
                Assert.True(LogHas(service, "own system number is required"), "the first start had no own number");

                // Saved while it was off, then switched on again: it comes up as that number.
                number = NodeSystem;
                await service.StartAsync(CancellationToken.None);
                using IFileSource source = await OpenClient(cable, folders).WaitAsync(TimeSpan.FromSeconds(30));
                Assert.True(LogHas(service, "XMSG node " + NodeSystem + " is up"), "the second start used the number saved in between");
            }
            finally
            {
                await Stop(service);
            }
        }

        /// <summary>
        /// A file server whose packs cannot be made is asked again each second; the reason is logged into the node's
        /// telemetry once, not once a second, and never on the console.
        /// </summary>
        /// <returns>
        /// The test.
        /// </returns>
        [Fact]
        public async Task PacksThatCannotBeMade_AreReportedOnce_NotEverySecond()
        {
            using TestFolders folders = new TestFolders();
            CrossedStreams cable = new CrossedStreams();
            int asked = 0;
            XmsgNodeServiceOptions options = SerialNode(cable, folders, null, () =>
            {
                Interlocked.Increment(ref asked);
                return null;
            });
            options.FilePacksProblem = () => "the volume 'PACKS' is not in mounts.json";
            XmsgNodeService service = new XmsgNodeService(options, null);
            try
            {
                await service.StartAsync(CancellationToken.None);
                System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
                while (Volatile.Read(ref asked) < 4 && clock.Elapsed < TimeSpan.FromSeconds(20))
                {
                    await Task.Delay(50);
                }

                Assert.True(Volatile.Read(ref asked) >= 4, "the node asked for the packs again while it ran");
                Assert.Equal(1, CountLog(service, "the file server is OFF - the volume 'PACKS' is not in mounts.json"));
            }
            finally
            {
                await Stop(service);
            }
        }

        private static int CountLog(XmsgNodeService service, string text)
        {
            List<TelemetryLogRecord> log = new List<TelemetryLogRecord>();
            service.Telemetry.CollectLog(0, log);
            int count = 0;
            for (int i = 0; i < log.Count; i++)
            {
                if (log[i].Message.Contains(text, StringComparison.Ordinal))
                {
                    count++;
                }
            }

            return count;
        }
        private static bool LogHas(XmsgNodeService service, string text)
        {
            List<TelemetryLogRecord> log = new List<TelemetryLogRecord>();
            service.Telemetry.CollectLog(0, log);
            for (int i = 0; i < log.Count; i++)
            {
                if (log[i].Message.Contains(text, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        // The node on the crossed cable's B end, its own number only, no peer number.
        private static XmsgNodeServiceOptions SerialNode(CrossedStreams cable, TestFolders folders, FaUserFolders? store, Func<FaPackSet?>? packs)
        {
            return new XmsgNodeServiceOptions
            {
                SystemNumber = NodeSystem,
                EthernetEnabled = false,
                HdlcSerialEnabled = true,
                SerialPort = "COM9",
                SerialSpeed = 115200,
                SerialPortOpener = (name, speed) => cable.B,
                // Port 0: the system picks a free port (XmsgNodeHdlcTests says why).
                PluginPort = 0,
                StateDirectory = folders.Node,
                FileStore = store,
                FilePacksSource = packs,
            };
        }

        private Task<IFileSource> OpenClient(CrossedStreams cable, TestFolders folders)
        {
            CosmosFileSourceKind kind = new CosmosFileSourceKind
            {
                StateFolder = folders.Client,
                LinkSettings = new Dictionary<string, string>
                {
                    [CosmosLinkSettings.SystemId] = ClientSystem.ToString(),
                    [CosmosLinkSettings.LinkId] = CosmosLinkSettings.LinkHdlc,
                    [CosmosLinkSettings.HdlcModeId] = CosmosLinkSettings.HdlcSerial,
                    [CosmosLinkSettings.SerialPortId] = "COM42",
                    [CosmosLinkSettings.SerialSpeedId] = "115200",
                },
                SerialPortOpener = (name, speed) => cable.A,
            };
            kind.Log = line => Add("[client] " + line);
            return kind.OpenAsync(new Dictionary<string, string>());
        }

        // True when the node's files can be listed now: its file server answers.
        // The ask is given up after the limit. A conversation that was open when the file server was switched off gets no
        // answer at all (measured 2026-12-25) and the client
        // would wait its own 120 s; cancelling puts that conversation down, so the next ask opens a new one, and a new
        // connect letter is what this test checks is refused.
        private async Task<Answer> Lists(IFileSource source, TimeSpan askLimit)
        {
            using CancellationTokenSource limit = new CancellationTokenSource(askLimit);
            try
            {
                IReadOnlyList<FileMetadata> files = await source.ListAsync("/" + NodeMachine, limit.Token);
                Add("[test] listed " + files.Count + " files");
                return files.Count > 0 ? Answer.Listed : Answer.Refused;
            }
            catch (FileSourceException ex)
            {
                Add("[test] listing refused: " + ex.Message);
                return Answer.Refused;
            }
            catch (OperationCanceledException)
            {
                Add("[test] listing got no answer in " + askLimit.TotalSeconds + " s");
                return Answer.None;
            }
        }

        // Asks again until the listing gives the wanted answer or the time is up; each ask is a real round trip.
        private async Task<bool> WaitForLists(IFileSource source, Answer wanted, TimeSpan askLimit)
        {
            DateTime giveUp = DateTime.UtcNow + SwitchWait;
            while (DateTime.UtcNow < giveUp)
            {
                if (await Lists(source, askLimit) == wanted)
                {
                    // Only an answer that came in time counts.
                    return DateTime.UtcNow <= giveUp;
                }

                await Task.Delay(100);
            }

            return false;
        }

        private async Task Stop(XmsgNodeService service)
        {
            await service.StopAsync(CancellationToken.None);
            List<TelemetryLogRecord> nodeLog = new List<TelemetryLogRecord>();
            service.Telemetry.CollectLog(0, nodeLog);
            for (int i = 0; i < nodeLog.Count; i++)
            {
                Add("[node] " + nodeLog[i].Message);
            }

            service.Dispose();
            lock (_lines)
            {
                for (int i = 0; i < _lines.Count; i++)
                {
                    _output.WriteLine(_lines[i]);
                }
            }
        }

        private void Add(string line)
        {
            lock (_lines)
            {
                _lines.Add(line);
            }
        }

        // What one listing got: the files, a refusal from the node (XRUNN, no file server), or no answer in time.
        private enum Answer
        {
            Listed,
            Refused,
            None,
        }

        /// <summary>
        /// The test's folders under the temp folder, deleted at the end.
        /// </summary>
        private sealed class TestFolders : IDisposable
        {
            public TestFolders()
            {
                Root = Path.Combine(Path.GetTempPath(), "xmsg-node-nopeer-test-" + Guid.NewGuid().ToString("N"));
                Served = Path.Combine(Root, "served");
                Node = Path.Combine(Root, "node");
                Client = Path.Combine(Root, "client");
                Directory.CreateDirectory(Path.Combine(Served, "SYSTEM"));
                Directory.CreateDirectory(Node);
                Directory.CreateDirectory(Client);
                File.WriteAllText(Path.Combine(Served, "SYSTEM", "HELLO.SYMB"), "hello from the node");
            }

            public string Root { get; }

            public string Served { get; }

            public string Node { get; }

            public string Client { get; }

            public void Dispose()
            {
                Directory.Delete(Root, true);
            }
        }
    }
}
