//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

using RetroIO.Protocols.Xmsg.Sync;
using RetroIO.Protocols.Xmsg.Plugins.Server;

using Xunit;
using Xunit.Abstractions;

namespace RetroIO.Tools.XmsgSync.Tests
{
    /// <summary>
    /// xmsg-sync against a real SINTRAN: a node on an HDLC line to a D100, the program pushing a file to D100's own
    /// <c>*FA-SERVER</c> and pulling it back.
    /// </summary>
    /// <remarks>
    /// Runs only when the environment variable <c>RETROIO_RUN_ON_D100</c> names the test and the D100's HDLC line 2
    /// answers on 127.0.0.1 at <c>RETROIO_D100_HDLC_PORT</c> (10362 when not set); otherwise SKIPPED with the reason. Use
    /// a private copy of D100 on its own ports, never the real one (the D100 queue note in the workspace). The node is
    /// system 19999, which D100 knows on that line as D19999. The file is left on the copy.
    /// </remarks>
    public sealed class XmsgSyncLiveD100Tests
    {
        private const string NamesVariable = "RETROIO_RUN_ON_D100";
        private const string PortVariable = "RETROIO_D100_HDLC_PORT";
        private static readonly int D100Port = int.TryParse(Environment.GetEnvironmentVariable(PortVariable), out int port) ? port : 10362;
        private readonly ITestOutputHelper _output;

        /// <summary>
        /// Initializes a new instance of the <see cref="XmsgSyncLiveD100Tests"/> class.
        /// </summary>
        /// <param name="output">
        /// Where the program's and the node's lines go.
        /// </param>
        public XmsgSyncLiveD100Tests(ITestOutputHelper output)
        {
            _output = output;
        }

        /// <summary>
        /// A push creates a file on D100, and a pull brings the same bytes back.
        /// </summary>
        /// <returns>
        /// The test.
        /// </returns>
        [LiveD100Fact]
        public async Task PushThenPull_OnD100()
        {
            string root = Path.Combine(Path.GetTempPath(), "xmsg-sync-live-d100-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            int programPort = FreePort();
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
                    PluginPort = programPort,
                    FrameLogEnabled = true,
                    FrameLogPath = Path.Combine(root, "frames.log"),
                    StateDirectory = Path.Combine(root, "node"),
                },
                null);
            try
            {
                await service.StartAsync(CancellationToken.None);

                // A name D100 surely does not have yet, so the quoted create is accepted.
                string name = "RS" + DateTime.UtcNow.ToString("HHmmss", System.Globalization.CultureInfo.InvariantCulture) + ":TXT";
                string local = Path.Combine(root, "push.txt");
                byte[] content = new byte[3000];
                for (int i = 0; i < content.Length; i++)
                {
                    content[i] = (byte)('A' + (i % 26));
                }

                File.WriteAllBytes(local, content);

                SyncSettings settings = new SyncSettings
                {
                    Server = "http://127.0.0.1:" + programPort,
                    Machine = "D100",
                    SintranUser = "SYSTEM",
                    TimeoutSeconds = 120,
                };

                Assert.Equal(0, await RunAsync(settings, "push", local, "--as", name));

                string back = Path.Combine(root, "pulled.txt");
                Assert.Equal(0, await RunAsync(settings, "pull", name, "--to", back));
                Assert.Equal(content, File.ReadAllBytes(back));
            }
            finally
            {
                await service.StopAsync(CancellationToken.None);
                service.Dispose();
                _output.WriteLine("frame log and node state kept in " + root);
            }
        }

        /// <summary>
        /// A sync of a folder holding two new files carries both to D100, one after the other, and a pull brings each
        /// back unchanged.
        /// </summary>
        /// <remarks>
        /// The SINTRAN user is <c>RETROIO_D100_SYNC_USER</c>, or SYSTEM when it is not set. It must have room for two
        /// more files: on 2026-12-12 the D100 copy's SYSTEM held its 256 and the second create was refused with
        /// SINTRAN error 63 (Attempt to create too many files), so the run was made with a user made for it.
        /// </remarks>
        /// <returns>
        /// The test.
        /// </returns>
        [LiveD100Fact]
        public async Task SyncOfTwoFiles_OnD100()
        {
            string root = Path.Combine(Path.GetTempPath(), "xmsg-sync-live-d100-" + Guid.NewGuid().ToString("N"));
            string folder = Path.Combine(root, "out");
            string state = Path.Combine(root, "state");
            Directory.CreateDirectory(folder);
            int programPort = FreePort();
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
                    PluginPort = programPort,
                    FrameLogEnabled = true,
                    FrameLogPath = Path.Combine(root, "frames.log"),
                    StateDirectory = Path.Combine(root, "node"),
                },
                null);
            try
            {
                await service.StartAsync(CancellationToken.None);

                // Names D100 surely does not have yet, so each quoted create is accepted.
                string stamp = DateTime.UtcNow.ToString("HHmmss", System.Globalization.CultureInfo.InvariantCulture);
                string[] names = new string[] { "SA" + stamp, "SB" + stamp };
                byte[][] contents = new byte[2][];
                for (int f = 0; f < 2; f++)
                {
                    contents[f] = new byte[1500 + (f * 1700)];
                    for (int i = 0; i < contents[f].Length; i++)
                    {
                        contents[f][i] = (byte)('A' + ((i + f) % 26));
                    }

                    File.WriteAllBytes(Path.Combine(folder, names[f] + ".TXT"), contents[f]);
                }

                SyncSettings settings = new SyncSettings
                {
                    Server = "http://127.0.0.1:" + programPort,
                    Machine = "D100",
                    SintranUser = SyncUser(),
                    TimeoutSeconds = 120,
                };

                // The sync runs until it is stopped; it is stopped once the ledger holds both files, or after
                // ten minutes.
                string ledger = Path.Combine(state, FolderSync.LedgerFileName);
                using CancellationTokenSource stop = new CancellationTokenSource();
                StringWriter output = new StringWriter();
                TextWriter safe = TextWriter.Synchronized(output);
                CommandLine command;
                string error;
                Assert.True(CommandLine.TryParse(new string[] { "sync", "--folder", folder, "--state", state }, out command, out error), error);
                SyncSettings syncSettings = new SyncSettings
                {
                    Server = settings.Server,
                    Machine = settings.Machine,
                    SintranUser = settings.SintranUser,
                    TimeoutSeconds = settings.TimeoutSeconds,
                };
                command.ApplyTo(syncSettings);
                Task<int> sync = Task.Run(() => Commands.RunAsync(command, syncSettings, safe, stop.Token));
                System.Diagnostics.Stopwatch waited = System.Diagnostics.Stopwatch.StartNew();
                while (!(File.Exists(ledger) && SyncLedgerFile.Load(ledger).Count == 2)
                    && waited.Elapsed < TimeSpan.FromMinutes(10) && !sync.IsCompleted)
                {
                    await Task.Delay(200);
                }

                stop.Cancel();
                int exit = await sync;
                _output.WriteLine(output.ToString());
                Assert.True(File.Exists(ledger), output.ToString());
                Assert.Equal(2, SyncLedgerFile.Load(ledger).Count);
                Assert.Equal(0, exit);

                for (int f = 0; f < 2; f++)
                {
                    string back = Path.Combine(root, "pulled-" + f + ".txt");
                    Assert.Equal(0, await RunAsync(settings, "pull", names[f] + ":TXT", "--to", back));
                    Assert.Equal(contents[f], File.ReadAllBytes(back));
                }
            }
            finally
            {
                await service.StopAsync(CancellationToken.None);
                service.Dispose();
                _output.WriteLine("frame log and node state kept in " + root);
            }
        }

        private static string SyncUser()
        {
            string? user = Environment.GetEnvironmentVariable("RETROIO_D100_SYNC_USER");
            return string.IsNullOrEmpty(user) ? "SYSTEM" : user;
        }

        private static int FreePort()
        {
            TcpListener probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            return port;
        }

        private async Task<int> RunAsync(SyncSettings settings, params string[] args)
        {
            CommandLine command;
            string error;
            Assert.True(CommandLine.TryParse(args, out command, out error), error);
            StringWriter output = new StringWriter();
            TextWriter safe = TextWriter.Synchronized(output);

            // The node takes a moment to reach D100 after it starts: a program connect that comes too early is tried
            // again, the transfer itself retries XRUNN on its own.
            int exit = 1;
            DateTime giveUp = DateTime.UtcNow.AddMinutes(2);
            while (true)
            {
                exit = await Task.Run(() => Commands.RunAsync(command, settings, safe, CancellationToken.None));
                if (exit == 0 || DateTime.UtcNow > giveUp || output.ToString().IndexOf("could not reach the node", StringComparison.Ordinal) < 0)
                {
                    break;
                }

                await Task.Delay(500);
            }

            _output.WriteLine(output.ToString());
            return exit;
        }

        /// <summary>
        /// A test that runs only when <c>RETROIO_RUN_ON_D100</c> names it and the D100's HDLC line answers.
        /// </summary>
        private sealed class LiveD100FactAttribute : FactAttribute
        {
            public LiveD100FactAttribute([System.Runtime.CompilerServices.CallerMemberName] string testName = "")
            {
                string names = Environment.GetEnvironmentVariable(NamesVariable) ?? string.Empty;
                if (Array.IndexOf(names.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), testName) < 0)
                {
                    Skip = "Talks to a D100; runs only when " + NamesVariable + " names it (" + testName + ").";
                    return;
                }

                try
                {
                    using TcpClient probe = new TcpClient();
                    if (!probe.ConnectAsync("127.0.0.1", D100Port).Wait(2000))
                    {
                        Skip = "The D100 HDLC line does not answer on 127.0.0.1:" + D100Port + ".";
                    }
                }
                catch (AggregateException)
                {
                    Skip = "The D100 HDLC line does not answer on 127.0.0.1:" + D100Port + ".";
                }
            }
        }
    }
}
