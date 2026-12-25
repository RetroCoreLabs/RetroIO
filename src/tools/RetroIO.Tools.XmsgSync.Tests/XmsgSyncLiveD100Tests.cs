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
        private const int WriteProtectedRefusal = 97;
        private const int NotReadAccessRefusal = 73;
        private const int NotWriteAccessRefusal = 75;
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
                    PluginPort = 0, // the system picks the program port when the node binds it; read back after the start
                    FrameLogEnabled = true,
                    FrameLogPath = Path.Combine(root, "frames.log"),
                    StateDirectory = Path.Combine(root, "node"),
                },
                null);
            try
            {
                await service.StartAsync(CancellationToken.None);
                int programPort = await service.ProgramPortOpened.WaitAsync(TimeSpan.FromSeconds(30));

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
        /// A push of a 0-byte file makes an empty file on D100 and closes it, and a push with <c>--replace</c> of a
        /// 0-byte file over a file holding 3000 bytes leaves it empty; a pull of each brings back nothing and is not
        /// refused.
        /// </summary>
        /// <remarks>
        /// BUGS.md, "xmsg-sync push of an empty file leaves the file open" (2026-12-13): before the fix the push threw
        /// before its close and D100 kept the file open, so the pull was refused with SINTRAN error 78.
        /// </remarks>
        /// <returns>
        /// The test.
        /// </returns>
        [LiveD100Fact]
        public async Task PushOfAnEmptyFile_OnD100()
        {
            string root = Path.Combine(Path.GetTempPath(), "xmsg-sync-live-d100-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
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
                    PluginPort = 0, // the system picks the program port when the node binds it; read back after the start
                    FrameLogEnabled = true,
                    FrameLogPath = Path.Combine(root, "frames.log"),
                    StateDirectory = Path.Combine(root, "node"),
                },
                null);
            try
            {
                await service.StartAsync(CancellationToken.None);
                int programPort = await service.ProgramPortOpened.WaitAsync(TimeSpan.FromSeconds(30));
                string stamp = DateTime.UtcNow.ToString("HHmmss", System.Globalization.CultureInfo.InvariantCulture);
                SyncSettings settings = new SyncSettings
                {
                    Server = "http://127.0.0.1:" + programPort,
                    Machine = "D100",
                    SintranUser = SyncUser(),
                    TimeoutSeconds = 120,
                };

                string empty = Path.Combine(root, "empty.txt");
                File.WriteAllBytes(empty, Array.Empty<byte>());

                // A new empty file.
                string created = "RE" + stamp + ":TXT";
                Assert.Equal(0, await RunAsync(settings, "push", empty, "--as", created));
                string back = Path.Combine(root, "pulled-created.txt");
                Assert.Equal(0, await RunAsync(settings, "pull", created, "--to", back));
                Assert.Equal(0L, new FileInfo(back).Length);

                // A file holding 3000 bytes, replaced by an empty one.
                string replaced = "RF" + stamp + ":TXT";
                string full = Path.Combine(root, "full.txt");
                byte[] content = new byte[3000];
                for (int i = 0; i < content.Length; i++)
                {
                    content[i] = (byte)('A' + (i % 26));
                }

                File.WriteAllBytes(full, content);
                Assert.Equal(0, await RunAsync(settings, "push", full, "--as", replaced));
                Assert.Equal(0, await RunAsync(settings, "push", empty, "--as", replaced, "--replace"));
                string backReplaced = Path.Combine(root, "pulled-replaced.txt");
                Assert.Equal(0, await RunAsync(settings, "pull", replaced, "--to", backReplaced));
                Assert.Equal(0L, new FileInfo(backReplaced).Length);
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
                    PluginPort = 0, // the system picks the program port when the node binds it; read back after the start
                    FrameLogEnabled = true,
                    FrameLogPath = Path.Combine(root, "frames.log"),
                    StateDirectory = Path.Combine(root, "node"),
                },
                null);
            try
            {
                await service.StartAsync(CancellationToken.None);
                int programPort = await service.ProgramPortOpened.WaitAsync(TimeSpan.FromSeconds(30));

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

        /// <summary>
        /// A sync of a new file to a SINTRAN user who already holds as many files as allowed is refused with SINTRAN
        /// error 63, tried 3 more times after 5, 10 and 20 s, and then the "[sync] WARNING:" line comes out on the
        /// program's console.
        /// </summary>
        /// <remarks>
        /// The user is <c>RETROIO_D100_FULL_USER</c>, or SYSTEM when it is not set. It must already hold its 256
        /// files. SYSTEM did on the copy of 2026-12-12 but NOT on the copy of 2026-12-14, which accepted the create.
        /// The run of 2026-12-14 that passed used a user made on the copy for it, logged in as that user (SYSTEM is
        /// refused with NOT DIRECTORY ACCESS when it creates in another user's directory): CREATE-USER FULLU, 40 pages
        /// moved from SYSTEM with TAKE-USER-SPACE and GIVE-USER-SPACE, then CREATE-FILE F0:DATA,0 up to F255; the
        /// 257th create at the terminal answered ATTEMPT TO CREATE TOO MANY FILES. Measured result: each of the 4
        /// tries refused with 63, the retry lines at 5, 10 and 20 s, the warning after 45.9 s. The test stops the
        /// sync as soon as the warning is out, or after five minutes, and checks at least 35 s passed (5 + 10 + 20).
        /// </remarks>
        /// <returns>
        /// The test.
        /// </returns>
        [LiveD100Fact]
        public async Task SyncToAFullUser_RetriesThenWarns_OnD100()
        {
            string? fullUser = Environment.GetEnvironmentVariable("RETROIO_D100_FULL_USER");
            string user = string.IsNullOrEmpty(fullUser) ? "SYSTEM" : fullUser;
            string root = Path.Combine(Path.GetTempPath(), "xmsg-sync-live-d100-" + Guid.NewGuid().ToString("N"));
            string folder = Path.Combine(root, "out");
            string state = Path.Combine(root, "state");
            Directory.CreateDirectory(folder);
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
                    PluginPort = 0, // the system picks the program port when the node binds it; read back after the start
                    FrameLogEnabled = true,
                    FrameLogPath = Path.Combine(root, "frames.log"),
                    StateDirectory = Path.Combine(root, "node"),
                },
                null);
            try
            {
                await service.StartAsync(CancellationToken.None);
                int programPort = await service.ProgramPortOpened.WaitAsync(TimeSpan.FromSeconds(30));

                // A name the user surely does not have yet, so the only reason to refuse it is the file count.
                string stamp = DateTime.UtcNow.ToString("HHmmss", System.Globalization.CultureInfo.InvariantCulture);
                File.WriteAllText(Path.Combine(folder, "SF" + stamp + ".TXT"), "NO ROOM FOR ME\r");

                CommandLine command;
                string error;
                Assert.True(CommandLine.TryParse(new string[] { "sync", "--folder", folder, "--state", state }, out command, out error), error);
                SyncSettings settings = new SyncSettings
                {
                    Server = "http://127.0.0.1:" + programPort,
                    Machine = "D100",
                    SintranUser = user,
                    TimeoutSeconds = 120,
                };
                command.ApplyTo(settings);

                using CancellationTokenSource stop = new CancellationTokenSource();
                StringWriter output = new StringWriter();
                TextWriter safe = TextWriter.Synchronized(output);
                System.Diagnostics.Stopwatch waited = System.Diagnostics.Stopwatch.StartNew();
                Task<int> sync = Task.Run(() => Commands.RunAsync(command, settings, safe, stop.Token));
                while (waited.Elapsed < TimeSpan.FromMinutes(5) && !sync.IsCompleted)
                {
                    // The synchronized writer locks on itself for every write, so the text is read under that lock.
                    string soFar;
                    lock (safe)
                    {
                        soFar = output.ToString();
                    }

                    if (soFar.IndexOf("[sync] WARNING:", StringComparison.Ordinal) >= 0)
                    {
                        break;
                    }

                    await Task.Delay(200);
                }

                TimeSpan took = waited.Elapsed;
                stop.Cancel();
                await sync;
                string said = output.ToString();
                _output.WriteLine(said);
                _output.WriteLine("warning after " + took.TotalSeconds.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + " s");
                Assert.Contains("SINTRAN error 63", said, StringComparison.Ordinal);
                Assert.Contains("retry 1 of 3 in 5 s", said, StringComparison.Ordinal);
                Assert.Contains("retry 2 of 3 in 10 s", said, StringComparison.Ordinal);
                Assert.Contains("retry 3 of 3 in 20 s", said, StringComparison.Ordinal);
                Assert.Contains("[sync] WARNING: ", said, StringComparison.Ordinal);
                Assert.True(took >= TimeSpan.FromSeconds(35), "the warning came after " + took + ", before the 5 + 10 + 20 s of waiting");
            }
            finally
            {
                await service.StopAsync(CancellationToken.None);
                service.Dispose();
                _output.WriteLine("frame log and node state kept in " + root);
            }
        }

        /// <summary>
        /// A create on a write-protected pack, through D100's <c>*FA-SERVER</c>, is refused with SINTRAN error
        /// <see cref="WriteProtectedRefusal"/>.
        /// </summary>
        /// <remarks>
        /// The pack is <c>RETROIO_D100_RO_PACK</c>: a second disc on the copy, entered while writable (SINTRAN writes
        /// the master block when a directory is entered; on a write-protected unit ENTER-DIRECTORY answers MASTER
        /// BLOCK TRANSFER ERROR) and then mounted again read-only in RetroCore. At the terminal the same create
        /// answers TRANSFER ERROR. The write protection is RetroCore's SMD model, not a real drive.
        /// </remarks>
        /// <returns>
        /// The test.
        /// </returns>
        [LiveD100Fact]
        public async Task CreateOnWriteProtectedPack_OnD100()
        {
            string pack = Environment.GetEnvironmentVariable("RETROIO_D100_RO_PACK") ?? "RO-PACK";
            string name = "(" + pack + ":SYSTEM)RW" + DateTime.UtcNow.ToString("HHmmss", System.Globalization.CultureInfo.InvariantCulture) + ":TXT";
            string output = await RunAgainstNodeAsync("SYSTEM", "push", null, "--as", name);
            Assert.Contains("SINTRAN error " + WriteProtectedRefusal + " ", output);
        }

        /// <summary>
        /// SYSTEM reading, through D100's <c>*FA-SERVER</c>, a file of another user whose public access is NONE.
        /// </summary>
        /// <remarks>
        /// The file is <c>RETROIO_D100_OTHER_FILE</c>, made by its owner with SET-FILE-ACCESS name,N,N,RWACD. At the
        /// terminal SYSTEM is refused with NOT READ ACCESS (2026-12-12).
        /// </remarks>
        /// <returns>
        /// The test.
        /// </returns>
        [LiveD100Fact]
        public async Task SystemReadsOtherUsersClosedFile_OnD100()
        {
            string file = Environment.GetEnvironmentVariable("RETROIO_D100_OTHER_FILE") ?? "(A4USR)F1:SYMB";
            string output = await RunAgainstNodeAsync("SYSTEM", "pull", file, "--to", null);
            Assert.Contains("SINTRAN error " + NotReadAccessRefusal + " ", output);
        }

        /// <summary>
        /// SYSTEM writing over, through D100's <c>*FA-SERVER</c>, a file of another user whose public access is NONE.
        /// </summary>
        /// <returns>
        /// The test.
        /// </returns>
        [LiveD100Fact]
        public async Task SystemWritesOtherUsersClosedFile_OnD100()
        {
            string file = Environment.GetEnvironmentVariable("RETROIO_D100_OTHER_FILE") ?? "(A4USR)F1:SYMB";
            string output = await RunAgainstNodeAsync("SYSTEM", "push", null, "--as", file, "--replace");
            Assert.Contains("SINTRAN error " + NotWriteAccessRefusal + " ", output);
        }

        /// <summary>
        /// A user who is not SYSTEM writing over, through D100's <c>*FA-SERVER</c>, a file of another user whose
        /// public access is NONE.
        /// </summary>
        /// <remarks>
        /// The caller is <c>RETROIO_D100_NORMAL_USER</c> (RONNY when not set, no password on the copy), not a friend
        /// of the owner; the file is <c>RETROIO_D100_CLOSED_FILE</c>, made by its owner with SET-FILE-ACCESS
        /// name,N,N,RWACD. At the terminal the same user's OPEN-FILE name,W answers NOT WRITE ACCESS (2026-12-13).
        /// </remarks>
        /// <returns>
        /// The test.
        /// </returns>
        [LiveD100Fact]
        public async Task NormalUserWritesOtherUsersClosedFile_OnD100()
        {
            string user = Environment.GetEnvironmentVariable("RETROIO_D100_NORMAL_USER") ?? "RONNY";
            string file = Environment.GetEnvironmentVariable("RETROIO_D100_CLOSED_FILE") ?? "(FAOWN)FN:SYMB";
            string output = await RunAgainstNodeAsync(user, "push", null, "--as", file, "--replace");
            Assert.Contains("SINTRAN error " + NotWriteAccessRefusal + " ", output);
        }

        /// <summary>
        /// A user who is not SYSTEM writing over, through D100's <c>*FA-SERVER</c>, a file of another user whose
        /// public access is WRITE only.
        /// </summary>
        /// <remarks>
        /// The file is <c>RETROIO_D100_WRITE_ONLY_FILE</c>, made by its owner with SET-FILE-ACCESS name,W,N,RWACD. At
        /// the terminal the same user's OPEN-FILE name,W is accepted and OPEN-FILE name,WX answers NOT READ AND WRITE
        /// ACCESS (2026-12-13).
        /// </remarks>
        /// <returns>
        /// The test.
        /// </returns>
        [LiveD100Fact]
        public async Task NormalUserWritesWriteOnlyFile_OnD100()
        {
            string user = Environment.GetEnvironmentVariable("RETROIO_D100_NORMAL_USER") ?? "RONNY";
            string file = Environment.GetEnvironmentVariable("RETROIO_D100_WRITE_ONLY_FILE") ?? "(FAOWN)FW:SYMB";
            string output = await RunAgainstNodeAsync(user, "push", null, "--as", file, "--replace");
            Assert.Contains("SINTRAN error " + NotWriteAccessRefusal + " ", output);
        }

        /// <summary>
        /// A batch job pushed to D100 and handed to its batch queue with one <c>batch</c> run (APPEND-REMOTE-BATCH to
        /// <c>*XFTRA</c>) gets an answer.
        /// </summary>
        /// <remarks>
        /// The user is <c>RETROIO_D100_BATCH_USER</c>, or RONNY (no password on the copy). The job is
        /// <c>@ENTER user,password,,</c> (password from <c>RETROIO_D100_BATCH_PASSWORD</c>, empty when not set),
        /// <c>@TIME</c> and two ESCs (the Batch Guide's job file). D100's <c>*XFTRA</c> hands the job to batch process
        /// 2, which must be IDLE (type BATCH on the copy until LIST-BATCH-PROCESS shows it), and the output file must
        /// exist. MEASURED 2026-12-13 on a copy: with both, the job ran and wrote 404 bytes into the output file;
        /// without the output file D100's console printed BCH02 BATCH OUTPUT ERROR, file error 56.
        /// </remarks>
        /// <returns>
        /// The test.
        /// </returns>
        [LiveD100Fact]
        public async Task BatchRun_OnD100()
        {
            string user = Environment.GetEnvironmentVariable("RETROIO_D100_BATCH_USER") ?? "RONNY";
            string root = Path.Combine(Path.GetTempPath(), "xmsg-sync-live-d100-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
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
                    PluginPort = 0, // the system picks the program port when the node binds it; read back after the start
                    FrameLogEnabled = true,
                    FrameLogPath = Path.Combine(root, "frames.log"),
                    StateDirectory = Path.Combine(root, "node"),
                },
                null);
            try
            {
                await service.StartAsync(CancellationToken.None);
                int programPort = await service.ProgramPortOpened.WaitAsync(TimeSpan.FromSeconds(30));
                string stamp = DateTime.UtcNow.ToString("HHmmss", System.Globalization.CultureInfo.InvariantCulture);
                string job = "BJ" + stamp + ":BATC";
                string local = Path.Combine(root, "job.batc");
                // @ENTER user,password,, as the Batch Guide's sample job; the password comes from the environment
                // only (empty for a user without one), never from a file.
                string password = Environment.GetEnvironmentVariable("RETROIO_D100_BATCH_PASSWORD") ?? string.Empty;
                File.WriteAllText(local, "@ENTER " + user + "," + password + ",,\r@TIME\r\u001b\u001b");
                SyncSettings settings = new SyncSettings
                {
                    Server = "http://127.0.0.1:" + programPort,
                    Machine = "D100",
                    SintranUser = user,
                    TimeoutSeconds = 120,
                };

                Assert.Equal(0, await RunAsync(settings, "push", local, "--as", job));

                // The output file must already exist: MEASURED 2026-12-13, without it D100's console printed
                // "ERROR 07 IN BCH02; BATCH OUTPUT ERROR", file error 56 NO SUCH FILE NAME, and the job wrote nothing.
                // Made by a push of an empty file.
                string output = "BO" + stamp + ":SYMB";
                string seed = Path.Combine(root, "output-seed.symb");
                File.WriteAllBytes(seed, Array.Empty<byte>());
                Assert.Equal(0, await RunAsync(settings, "push", seed, "--as", output));
                _output.WriteLine("job " + job + ", output " + output);
                Assert.Equal(0, await RunAsync(settings, "batch", job, "--out", output));

                // The job ran when its output file is there: @TIME writes a line into it. Asked again until it
                // reads and holds something, at most ten times, a second apart (a local APPEND-BATCH of the same job
                // wrote 403 bytes at once).
                string back = Path.Combine(root, "batch-output.txt");
                int pulled = 1;
                for (int attempt = 0; attempt < 10; attempt++)
                {
                    pulled = await RunAsync(settings, "pull", output, "--to", back);
                    if (pulled == 0 && new FileInfo(back).Length > 0)
                    {
                        break;
                    }

                    await Task.Delay(1000);
                }

                Assert.Equal(0, pulled);
                Assert.True(new FileInfo(back).Length > 0, "the batch output file is still empty");
            }
            finally
            {
                await service.StopAsync(CancellationToken.None);
                service.Dispose();
                _output.WriteLine("frame log and node state kept in " + root);
            }
        }

        /// <summary>
        /// Starts a node on the D100 line, runs one command and stops the node.
        /// </summary>
        /// <param name="sintranUser">
        /// The SINTRAN user the program logs in as.
        /// </param>
        /// <param name="verb">
        /// <c>push</c> or <c>pull</c>.
        /// </param>
        /// <param name="first">
        /// The first argument; null for a push means a small local file made here.
        /// </param>
        /// <param name="option">
        /// The option after it.
        /// </param>
        /// <param name="value">
        /// The option's value; null for a pull means a local file name made here.
        /// </param>
        /// <param name="extra">
        /// More arguments.
        /// </param>
        /// <returns>
        /// Everything the program wrote.
        /// </returns>
        private async Task<string> RunAgainstNodeAsync(string sintranUser, string verb, string? first, string option, string? value, params string[] extra)
        {
            string root = Path.Combine(Path.GetTempPath(), "xmsg-sync-live-d100-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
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
                    PluginPort = 0, // the system picks the program port when the node binds it; read back after the start
                    FrameLogEnabled = true,
                    FrameLogPath = Path.Combine(root, "frames.log"),
                    StateDirectory = Path.Combine(root, "node"),
                },
                null);
            try
            {
                await service.StartAsync(CancellationToken.None);
                int programPort = await service.ProgramPortOpened.WaitAsync(TimeSpan.FromSeconds(30));
                if (first == null)
                {
                    first = Path.Combine(root, "push.txt");
                    File.WriteAllText(first, "WRITTEN BY THE LIVE TEST\r");
                }

                if (value == null)
                {
                    value = Path.Combine(root, "pulled.txt");
                }

                string[] args = new string[4 + extra.Length];
                args[0] = verb;
                args[1] = first;
                args[2] = option;
                args[3] = value;
                Array.Copy(extra, 0, args, 4, extra.Length);
                SyncSettings settings = new SyncSettings
                {
                    Server = "http://127.0.0.1:" + programPort,
                    Machine = "D100",
                    SintranUser = sintranUser,
                    TimeoutSeconds = 120,
                };
                StringWriter output = new StringWriter();
                int exit = await RunCapturedAsync(settings, output, args);
                Assert.NotEqual(0, exit);
                return output.ToString();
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
            StringWriter output = new StringWriter();
            return await RunCapturedAsync(settings, output, args);
        }

        /// <summary>
        /// Runs one xmsg-sync command against the node, the same as <see cref="RunAsync"/>, and keeps what it wrote.
        /// </summary>
        /// <param name="settings">
        /// The program's settings.
        /// </param>
        /// <param name="output">
        /// Receives every line the program wrote.
        /// </param>
        /// <param name="args">
        /// The command line.
        /// </param>
        /// <returns>
        /// The program's exit code.
        /// </returns>
        private async Task<int> RunCapturedAsync(SyncSettings settings, StringWriter output, params string[] args)
        {
            CommandLine command;
            string error;
            Assert.True(CommandLine.TryParse(args, out command, out error), error);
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
