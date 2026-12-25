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

using RetroIO.Protocols.Xmsg;
using RetroIO.Protocols.Xmsg.Api;
using RetroIO.Protocols.Xmsg.Hub;
using RetroIO.Protocols.Xmsg.Ndfs;
using RetroIO.Protocols.Xmsg.Plugins.Client;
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
    /// answers on 127.0.0.1:10362 (or the port in <c>RETROIO_D100_HDLC_PORT</c>, for a private copy of D100);
    /// otherwise SKIPPED with the reason. D100 knows system 19999 on that line as D19999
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
        private const string PortVariable = "RETROIO_D100_HDLC_PORT";
        private static readonly int D100Port = int.TryParse(Environment.GetEnvironmentVariable(PortVariable), out int port) ? port : 10362;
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

        /// <summary>
        /// A program on the node's port sends a letter to <c>*FA-SERVER</c> on D100 by name, and D100's file server
        /// answers it.
        /// </summary>
        /// <returns>
        /// The test.
        /// </returns>
        /// <remarks>
        /// The letter's own data is the file client's opening request, as D100 sent it to D102 (NDInsight
        /// <c>SINTRAN/XMSG/DOC/captures/XMSG-DEGRADE-2026-08-24/segment.pcap</c>, frame 146): <c>07E2 0000 0002 6400
        /// A200 FF00</c>. The file server confirms with <c>07D2</c> and the request word <c>0002</c> echoed (the
        /// xmsg-decode notes, measured on D100). Nobody types anything on D100.
        /// </remarks>
        [SkippableLiveFact]
        public async Task ProgramLetterToFaServerOnD100_IsAnswered()
        {
            string root = Path.Combine(Path.GetTempPath(), "xmsg-node-live-d100-" + Guid.NewGuid().ToString("N"));
            XmsgNodeService service = new XmsgNodeService(
                new XmsgNodeServiceOptions
                {
                    SystemNumber = 19999,
                    PeerSystemNumber = 100,
                    EthernetEnabled = false,
                    HdlcTcpEnabled = true,
                    HdlcTcpMode = XmsgNodeServiceOptions.HdlcTcpConnect,
                    HdlcHost = "127.0.0.1",
                    HdlcPort = D100Port,
                    PluginPort = 0,
                    FrameLogEnabled = true,
                    FrameLogPath = Path.Combine(root, "frames.log"),
                    StateDirectory = Path.Combine(root, "node"),
                },
                null);
            try
            {
                await service.StartAsync(CancellationToken.None);

                // Port 0: the system picks the program port when the node binds it, and the node says which.
                int programPort = await service.ProgramPortOpened.WaitAsync(TimeSpan.FromSeconds(30));
                using Grpc.Net.Client.GrpcChannel channel = Grpc.Net.Client.GrpcChannel.ForAddress("http://127.0.0.1:" + programPort);
                await using PluginConnection plugin = await PluginConnection.ConnectAsync(channel, "fa-letter", "1");

                XmsgPortNumber port;
                Assert.False(plugin.Kernel.OpenPort(out port).IsError);
                XmsgMagicNumber me;
                Assert.False(plugin.Kernel.ConvertPortToMagic(port, out me).IsError);

                byte[] request = { 0x07, 0xE2, 0x00, 0x00, 0x00, 0x02, 0x64, 0x00, 0xA2, 0x00, 0xFF, 0x00 };
                byte[] answer = Array.Empty<byte>();
                DateTime giveUp = DateTime.UtcNow.AddMinutes(2);
                DateTime nextTry = DateTime.MinValue;
                while (answer.Length == 0)
                {
                    Assert.True(DateTime.UtcNow < giveUp, "no answer from *FA-SERVER on D100 in 2 minutes");

                    // The link may still be coming up: XRUNN until D100 is known, so send again every 10 seconds.
                    if (DateTime.UtcNow >= nextTry)
                    {
                        XroutError sent = plugin.Names.SendLetter("*FA-SERVER", "D100", 0x1B, me, request);
                        _output.WriteLine("SendLetter: " + sent);
                        nextTry = DateTime.UtcNow.AddSeconds(10);
                    }

                    XmsgReceiveResult arrived = plugin.Kernel.Receive(port, XmsgWaitOptions.None);
                    if (!arrived.Received)
                    {
                        await Task.Delay(100);
                        continue;
                    }

                    byte[] got = new byte[arrived.Length ?? 300];
                    int read;
                    plugin.Kernel.Read(arrived.Message, got, 0, out read);
                    plugin.Kernel.ReleaseBuffer(arrived.Message);
                    _output.WriteLine("arrived, type " + arrived.MessageType + ": " + Convert.ToHexString(got, 0, read));
                    answer = got;
                }

                Assert.True(answer.Length >= 4, "the answer is shorter than the confirmation");
                Assert.Equal(0x07D2, (answer[0] << 8) | answer[1]);
                Assert.Equal(0x0002, (answer[2] << 8) | answer[3]);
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
                string frames = Path.Combine(root, "frames.log");
                if (File.Exists(frames))
                {
                    _output.WriteLine("[frames] kept in " + frames);
                }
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
                    PluginPort = 0,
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
