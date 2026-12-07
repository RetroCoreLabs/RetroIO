//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

using RetroIO.Protocols.Xmsg.Hub;
using RetroIO.Protocols.Xmsg.Ndfs;
using RetroIO.Protocols.Xmsg.Plugins.Server;
using RetroIO.Telemetry;

using Xunit;
using Xunit.Abstractions;

namespace RetroIO.Protocols.Xmsg.Plugins.Tests
{
    /// <summary>
    /// RetroServer's XMSG node on an HDLC line to the live D100 machine, with and without the XMSG restart
    /// announcement (RetroServer plan, Phase 1). Each test starts the node with an EMPTY state folder, as a node that
    /// lost its counters, and waits until D100 has written a file to it: a person on D100's console types
    /// <c>COPY-FILE D19999(SYSTEM)."RCLIVE:TXT",(SYSTEM)RCLIVE:TXT</c> (any small file) while the test waits.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Runs only when the environment variable <c>RETROIO_RUN_ON_D100</c> names the test and D100's HDLC line 2
    /// answers on 127.0.0.1:10362; otherwise SKIPPED with the reason. D100 knows system 19999 on that line as D19999
    /// (LIST-SYSTEMS on D100, 2026-12-06).
    /// </para>
    /// <para>
    /// The node's frame log and its own log are written to the test output and kept beside the served folder, so the
    /// numbers each side used (and any XENSE) can be read afterwards.
    /// </para>
    /// </remarks>
    public sealed class XmsgNodeLiveD100Tests
    {
        private const string NamesVariable = "RETROIO_RUN_ON_D100";
        private const int D100Port = 10362;
        private readonly ITestOutputHelper _output;

        /// <summary>
        /// Initialises the tests with xUnit's output.
        /// </summary>
        /// <param name="output">
        /// Where the logs go.
        /// </param>
        public XmsgNodeLiveD100Tests(ITestOutputHelper output)
        {
            _output = output;
        }

        /// <summary>
        /// The node as it is today: no announcement on HDLC.
        /// </summary>
        /// <returns>
        /// The test.
        /// </returns>
        [SkippableLiveFact]
        public Task D100WritesAFile_WithoutTheAnnouncement()
        {
            return RunAsync(false);
        }

        /// <summary>
        /// The node with the restart announcement when LAPB comes up.
        /// </summary>
        /// <returns>
        /// The test.
        /// </returns>
        [SkippableLiveFact]
        public Task D100WritesAFile_WithTheAnnouncement()
        {
            return RunAsync(true);
        }

        /// <summary>
        /// Two machines on one node at once: D100 on its HDLC line and D102 on an Ethernet hub this test runs on
        /// 127.0.0.1:5010, each writing a file to the node (RetroServer plan, Phase 5). No relay between them.
        /// </summary>
        /// <returns>
        /// The test.
        /// </returns>
        /// <remarks>
        /// D102 knows system 19999 over its Ethernet link (LIST-SYSTEMS on D102, 2026-12-07: link 152164, sub-address
        /// 19999), so it reaches the node through the hub. While the test waits, a person types on D100
        /// <c>COPY-FILE D19999(SYSTEM)."RCLIVE:TXT",(SYSTEM)RCLIVE:TXT</c> and on D102
        /// <c>COPY-FILE D19999(SYSTEM)."RC102:TXT",(SYSTEM)</c> followed by any small file of D102's. Port 5010 must be
        /// free: RetroServer must not run meanwhile.
        /// </remarks>
        [SkippableLiveFact]
        public async Task D100AndD102WriteAFile_AtOnce()
        {
            HubServer hub = new HubServer(System.Net.IPAddress.Loopback, 5010);
            hub.Start();
            try
            {
                await RunAsync(true, "tcp:127.0.0.1:5010", new[] { "RCLIVE.TXT", "RC102.TXT" });
            }
            finally
            {
                hub.Stop();
            }
        }

        private Task RunAsync(bool announce)
        {
            return RunAsync(announce, null, new[] { "RCLIVE.TXT" });
        }

        private async Task RunAsync(bool announce, string? ethernet, string[] files)
        {
            string root = Path.Combine(Path.GetTempPath(), "xmsg-node-live-d100-" + Guid.NewGuid().ToString("N"));
            string user = Path.Combine(root, "served", "SYSTEM");
            Directory.CreateDirectory(user);
            string frames = Path.Combine(root, "frames.log");
            XmsgNodeService service = new XmsgNodeService(
                new XmsgNodeServiceOptions
                {
                    SystemNumber = 19999,
                    PeerSystemNumber = 100,
                    EthernetEnabled = ethernet != null,
                    Ethernet = ethernet ?? "tcp:127.0.0.1:5010",
                    HdlcTcpEnabled = true,
                    HdlcTcpMode = XmsgNodeServiceOptions.HdlcTcpConnect,
                    HdlcHost = "127.0.0.1",
                    HdlcPort = D100Port,
                    HdlcAnnounceRestart = announce,
                    FrameLogEnabled = true,
                    FrameLogPath = frames,
                    PluginPort = FreePort(),
                    StateDirectory = Path.Combine(root, "node"),
                    FileStore = new FaUserFolders(Path.Combine(root, "served")),
                },
                null);
            try
            {
                await service.StartAsync(CancellationToken.None);
                DateTime giveUp = DateTime.UtcNow.AddMinutes(5);
                for (int f = 0; f < files.Length; f++)
                {
                    _output.WriteLine("Waiting up to 5 minutes for " + files[f] + " in " + user);
                    string written = Path.Combine(user, files[f]);
                    while (!File.Exists(written) || new FileInfo(written).Length == 0)
                    {
                        Assert.True(DateTime.UtcNow < giveUp, "no " + files[f] + " written in 5 minutes (announce=" + announce + ")");
                        await Task.Delay(250);
                    }

                    // The copy is over when the file has not grown for 10 seconds; the machine's console says how it ended.
                    long size = -1;
                    DateTime still = DateTime.UtcNow;
                    while (DateTime.UtcNow - still < TimeSpan.FromSeconds(10))
                    {
                        Assert.True(DateTime.UtcNow < giveUp, files[f] + " was still growing after 5 minutes");
                        long now = new FileInfo(written).Length;
                        if (now != size)
                        {
                            size = now;
                            still = DateTime.UtcNow;
                        }

                        await Task.Delay(250);
                    }

                    _output.WriteLine(files[f] + " ended at " + size + " bytes.");
                }
            }
            finally
            {
                await service.StopAsync(CancellationToken.None);
                List<TelemetryLogRecord> log = new List<TelemetryLogRecord>();
                service.Telemetry.CollectLog(0, log);
                for (int i = 0; i < log.Count; i++)
                {
                    _output.WriteLine("[node] " + log[i].Message);
                }

                service.Dispose();
                if (File.Exists(frames))
                {
                    _output.WriteLine("[frames] kept in " + frames);
                }
            }
        }

        private static int FreePort()
        {
            TcpListener listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
            listener.Start();
            int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        /// <summary>
        /// A test that runs only when <c>RETROIO_RUN_ON_D100</c> names it and D100's HDLC line answers.
        /// </summary>
        private sealed class SkippableLiveFactAttribute : FactAttribute
        {
            public SkippableLiveFactAttribute([System.Runtime.CompilerServices.CallerMemberName] string testName = "")
            {
                string names = Environment.GetEnvironmentVariable(NamesVariable) ?? string.Empty;
                if (Array.IndexOf(names.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), testName) < 0)
                {
                    Skip = "Talks to the live D100 machine; runs only when " + NamesVariable + " names it (" + testName + ").";
                    return;
                }

                try
                {
                    using TcpClient probe = new TcpClient();
                    if (!probe.ConnectAsync("127.0.0.1", D100Port).Wait(2000))
                    {
                        Skip = "The live D100 HDLC line does not answer on 127.0.0.1:" + D100Port + ".";
                    }
                }
                catch (AggregateException)
                {
                    Skip = "The live D100 HDLC line does not answer on 127.0.0.1:" + D100Port + ".";
                }
            }
        }
    }
}
