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
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Tasks;
using RetroIO.Protocols.Xmsg.Hosting.FileSources;
using RetroIO.Protocols.Xmsg.Servers.Fa;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;
using Xunit;
using Xunit.Abstractions;

namespace RetroIO.Protocols.Xmsg.Hosting.Tests
{
    /// <summary>
    /// A test against the live D100 machine. It runs only when it is asked for by name in
    /// <see cref="NamesVariable"/> and D100's HDLC line answers on TCP; otherwise it is reported as
    /// SKIPPED with the reason, never as passed.
    /// </summary>
    /// <remarks>
    /// D100 is an emulated SINTRAN K machine with COSMOS, system number 100. Its HDLC line 2
    /// listens on TCP <see cref="Port"/> on this computer and knows system 19999 on that line.
    /// <para>
    /// xUnit 2 has no explicit tests (they came with version 3), so the name is given in an
    /// environment variable and everything else is skipped. On 2026-12-02 an ordinary run of the
    /// whole solution wrote and deleted a file on D100, because an answering line was enough.
    /// </para>
    /// <para>
    /// This constructor also runs when tests are only LISTED. A test that is not named must not
    /// touch D100, so the line is probed only after the name has been found.
    /// </para>
    /// </remarks>
    public sealed class LiveD100FactAttribute : FactAttribute
    {
        /// <summary>
        /// The environment variable that gives another TCP port for D100's HDLC line 2, for a
        /// private copy of D100 on its own ports. Empty or absent means 10362, the real D100.
        /// </summary>
        public const string PortVariable = "RETROIO_D100_HDLC_PORT";

        /// <summary>
        /// The TCP port of D100's HDLC line 2: 10362, or the port named by
        /// <see cref="PortVariable"/>.
        /// </summary>
        public static readonly int Port = ReadPort();

        /// <summary>
        /// The environment variable that names the tests to run on D100: test method names,
        /// separated by semicolons. Empty or absent means none.
        /// </summary>
        public const string NamesVariable = "RETROIO_RUN_ON_D100";

        /// <summary>
        /// Initializes a new instance of the <see cref="LiveD100FactAttribute"/> class, probing the
        /// port only when the test is named.
        /// </summary>
        /// <param name="testName">
        /// The test method's name; the compiler fills it in.
        /// </param>
        public LiveD100FactAttribute([CallerMemberName] string testName = "")
        {
            if (!IsNamed(testName, Environment.GetEnvironmentVariable(NamesVariable)))
            {
                Skip = "Talks to the live D100 machine; runs only when " + NamesVariable + " names it (" + testName + ").";
            }
            else if (!Answers())
            {
                Skip = "The live D100 HDLC line does not answer on 127.0.0.1:" + Port + ".";
            }
        }

        /// <summary>
        /// Tells whether a test is among the named ones.
        /// </summary>
        /// <param name="testName">
        /// The test method's name.
        /// </param>
        /// <param name="names">
        /// The value of <see cref="NamesVariable"/>.
        /// </param>
        /// <returns>
        /// <c>true</c> when the whole name is in the list.
        /// </returns>
        internal static bool IsNamed(string testName, string? names)
        {
            string[] each = (names ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return Array.IndexOf(each, testName) >= 0;
        }

        private static int ReadPort()
        {
            string? text = Environment.GetEnvironmentVariable(PortVariable);
            if (string.IsNullOrWhiteSpace(text))
            {
                return 10362;
            }

            // A wrong value fails loudly: a silent fall back to 10362 would run on the real D100.
            return int.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
        }

        private static bool Answers()
        {
            // The probe connection closes at once. NOTE: on D100 a short connection is one more
            // LAPB line that comes and goes; it carries no frame.
            try
            {
                using TcpClient client = new TcpClient();
                return client.ConnectAsync("127.0.0.1", Port).Wait(TimeSpan.FromSeconds(1)) && client.Connected;
            }
            catch (AggregateException)
            {
                return false;
            }
            catch (SocketException)
            {
                return false;
            }
        }
    }

    /// <summary>
    /// The COSMOS file source against the live D100, over HDLC as system 19999.
    /// </summary>
    public sealed class CosmosFileSourceLiveTests
    {
        private readonly ITestOutputHelper _output;

        public CosmosFileSourceLiveTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [LiveD100Fact]
        public async Task Root_ListsD100_AndD100ListsSystemFiles()
        {
            CosmosFileSourceKind kind = NewKind();
            using IFileSource source = await kind.OpenAsync(new Dictionary<string, string>());
            try
            {
                IReadOnlyList<FileMetadata> machines = await source.ListAsync("/");
                Dump("/", machines);
                Assert.Contains(machines, m => m.Name == "D100" && m.IsDirectory);

                IReadOnlyList<FileMetadata> files = await source.ListAsync("/D100");
                Dump("/D100", files);
                Assert.NotEmpty(files);

                // Each file once: the walk cursor is the server's position plus one (measured
                // 2026-11-29; the other rules tried repeated entries or ran into another user).
                HashSet<string> seen = new HashSet<string>();
                for (int i = 0; i < files.Count; i++)
                {
                    Assert.True(seen.Add(files[i].Name), "listed twice: " + files[i].Name);
                }
            }
            finally
            {
                DumpLog(kind, nameof(Root_ListsD100_AndD100ListsSystemFiles), source);
            }
        }

        /// <summary>
        /// A measurement, not a check: opens the link, asks for the machine list once, and then
        /// keeps the link open for 150 seconds so every frame D100 sends after the start-up (its
        /// answer to our restart announcement, its reachability requests, its resends) lands in
        /// the frame log.
        /// </summary>
        /// <remarks>
        /// Written 2026-12-12 for BUGS.md "the name-table walk at start times out": the walk gives
        /// up after 10 s, and a real ND resends every 20 to 40 s, so the normal tests close the
        /// line before D100 has finished answering. The only assertion is that the log was kept.
        /// </remarks>
        [LiveD100Fact]
        public async Task StartUp_KeptOpenFor150Seconds_RecordsEveryFrame()
        {
            CosmosFileSourceKind kind = NewKind();
            using IFileSource source = await kind.OpenAsync(new Dictionary<string, string>());
            DateTime until = DateTime.UtcNow.AddSeconds(150);
            try
            {
                try
                {
                    IReadOnlyList<FileMetadata> machines = await source.ListAsync("/");
                    Dump("/", machines);
                }
                catch (FileSourceException e)
                {
                    kind.Log?.Invoke("[test] machine list failed: " + e.Message);
                }

                TimeSpan left = until - DateTime.UtcNow;
                if (left > TimeSpan.Zero)
                {
                    // Waiting on the machine, not on our own code: D100's resends are 20 to 40 s apart.
                    await Task.Delay(left);
                }

                kind.Log?.Invoke("[test] 150 s over, closing the line");
            }
            finally
            {
                DumpLog(kind, nameof(StartUp_KeptOpenFor150Seconds_RecordsEveryFrame), source);
            }
        }

        [LiveD100Fact]
        public async Task ACancelledListing_SaysGoodbye_AndTheNextListingWorks()
        {
            CosmosFileSourceKind kind = NewKind();
            using IFileSource source = await kind.OpenAsync(new Dictionary<string, string>());
            try
            {
                // Open the link first, so the cancel falls in the walk and not in the connecting.
                await source.ListAsync("/");
                using System.Threading.CancellationTokenSource stop = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(15));
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => source.ListAsync("/D100", stop.Token));

                Assert.NotEmpty(await source.ListAsync("/D100"));
            }
            finally
            {
                DumpLog(kind, nameof(ACancelledListing_SaysGoodbye_AndTheNextListingWorks), source);
            }
        }

        [LiveD100Fact]
        public async Task ACancelledWrite_ClosesItsFile_SoItCanBeDeleted()
        {
            CosmosFileSourceKind kind = NewKind();
            using IFileSource source = await kind.OpenAsync(new Dictionary<string, string>());
            string path = "/D100/RIOCUT:TXT";
            try
            {
                // Never write over a file that is already there.
                FileSourceException free = await Assert.ThrowsAsync<FileSourceException>(() => source.OpenReadAsync(path));
                Assert.Equal(FileSourceError.NotFound, free.Error);

                using System.Threading.CancellationTokenSource stop = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(8));
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => source.WriteAsync(path, new MemoryStream(new byte[400000]), null, stop.Token));

                // A file left open answers FILE ALREADY OPEN here.
                await source.DeleteAsync(path);
            }
            finally
            {
                DumpLog(kind, nameof(ACancelledWrite_ClosesItsFile_SoItCanBeDeleted), source);
            }
        }

        [LiveD100Fact]
        public async Task Write_Read_Delete_RoundTrip()
        {
            CosmosFileSourceKind kind = NewKind();
            using IFileSource source = await kind.OpenAsync(new Dictionary<string, string>());
            byte[] content = new byte[1500];
            for (int i = 0; i < content.Length; i++)
            {
                content[i] = (byte)('A' + (i % 26));
            }

            string path = "/D100/RIOTEST:TXT";
            try
            {
                await source.WriteAsync(path, new MemoryStream(content));
                using (Stream read = await source.OpenReadAsync(path))
                {
                    MemoryStream copy = new MemoryStream();
                    await read.CopyToAsync(copy);
                    Assert.Equal(Convert.ToHexString(content), Convert.ToHexString(copy.ToArray()));
                }

                await source.DeleteAsync(path);
                FileSourceException gone = await Assert.ThrowsAsync<FileSourceException>(() => source.OpenReadAsync(path));
                Assert.Equal(FileSourceError.NotFound, gone.Error);
            }
            finally
            {
                DumpLog(kind, nameof(Write_Read_Delete_RoundTrip), source);
            }
        }

        /// <summary>
        /// An empty file on D100 reads as no bytes.
        /// </summary>
        /// <remarks>
        /// RONNY-R:TXT is empty on D100 (SINTRAN's @COPY-FILE from it answers SOURCE EMPTY). Reported by the
        /// RetroCommander session on 2026-12-05 (its BUGS.md B8): the read failed with "the server sent more
        /// content than the 0 bytes its open reply declared".
        /// </remarks>
        [LiveD100Fact]
        public async Task AnEmptyFile_ReadsAsNoBytes()
        {
            CosmosFileSourceKind kind = NewKind();
            using IFileSource source = await kind.OpenAsync(new Dictionary<string, string>());
            try
            {
                using Stream read = await source.OpenReadAsync("/D100/RONNY-R:TXT");
                MemoryStream copy = new MemoryStream();
                await read.CopyToAsync(copy);
                Assert.Equal(0, copy.Length);
            }
            finally
            {
                DumpLog(kind, nameof(AnEmptyFile_ReadsAsNoBytes), source);
            }
        }

        /// <summary>
        /// A short file on D100 reads as exactly its bytes; the known-good read beside the empty one.
        /// </summary>
        /// <remarks>
        /// RONNY:TXT holds 6 bytes on D100 (RetroCommander session, 2026-12-05). Its frame log is the one the empty
        /// file's log is compared against.
        /// </remarks>
        [LiveD100Fact]
        public async Task AShortFile_ReadsAsItsBytes()
        {
            CosmosFileSourceKind kind = NewKind();
            using IFileSource source = await kind.OpenAsync(new Dictionary<string, string>());
            try
            {
                using Stream read = await source.OpenReadAsync("/D100/RONNY:TXT");
                MemoryStream copy = new MemoryStream();
                await read.CopyToAsync(copy);
                _output.WriteLine("RONNY:TXT is " + copy.Length + " bytes: " + Convert.ToHexString(copy.ToArray()));
                Assert.Equal(6, copy.Length);
            }
            finally
            {
                DumpLog(kind, nameof(AShortFile_ReadsAsItsBytes), source);
            }
        }

        /// <summary>
        /// A file version made by CREATE-FILE and never written reads as no bytes.
        /// </summary>
        /// <remarks>
        /// RCVER:DATA;2 on D100 has 0 pages and 0 bytes (FILE-STATISTICS, 2026-12-06). D100 refuses a request for its
        /// block 0 with SINTRAN error 18, "No such page", so the reader asks for none; SINTRAN's own COPY-FILE calls the
        /// same file "SOURCE EMPTY".
        /// </remarks>
        [LiveD100Fact]
        public async Task AFileWithNoPages_ReadsAsNoBytes()
        {
            CosmosFileSourceKind kind = NewKind();
            using IFileSource source = await kind.OpenAsync(new Dictionary<string, string>());
            try
            {
                using Stream read = await source.OpenReadAsync("/D100/RCVER:DATA;2");
                MemoryStream copy = new MemoryStream();
                await read.CopyToAsync(copy);
                Assert.Equal(0, copy.Length);
            }
            finally
            {
                DumpLog(kind, nameof(AFileWithNoPages_ReadsAsNoBytes), source);
            }
        }

        [LiveD100Fact]
        public async Task WrongPassword_IsLoginRefused()
        {
            CosmosFileSourceKind kind = NewKind();
            using IFileSource source = await kind.OpenAsync(new Dictionary<string, string>());
            try
            {
                // Through the general login interface, as a program that names no kind does it.
                IUserLogin login = Assert.IsAssignableFrom<IUserLogin>(source);
                Assert.Null(login.LoginFolder("/"));
                Assert.Equal("/D100", login.LoginFolder("/D100/A:SYMB"));
                Assert.Equal("SYSTEM", login.LoginUser("/D100"));
                await login.LogInAsync("/D100", "SYSTEM", "NOTTHEPASSWORD");
                FileSourceException refused = await Assert.ThrowsAsync<FileSourceException>(() => source.ListAsync("/D100"));
                Assert.Equal(FileSourceError.LoginRefused, refused.Error);
            }
            finally
            {
                DumpLog(kind, nameof(WrongPassword_IsLoginRefused), source);
            }
        }

        /// <summary>
        /// A measurement: holds as many file-access conversations open at once as D100's file server
        /// confirms, and records exactly what it sends to the first one it does not.
        /// </summary>
        /// <remarks>
        /// Written 2026-12-25 for BUGS.md "FaServer full": our server answers nothing when its seats
        /// are all taken, because what SINTRAN's *FA-SERVER sends then was never captured. Each held
        /// conversation is a delete of a file that does not exist, ended at the end with its goodbye.
        /// Run it on a PRIVATE copy only. The assertions are only that the measurement ended with an
        /// answer or a silence, and that every held seat was given back.
        /// </remarks>
        [LiveD100Fact]
        public async Task FileServer_WhenEverySeatIsHeld_RecordsTheAnswerToOneMore()
        {
            CosmosFileSourceKind kind = NewKind();
            using IFileSource source = await kind.OpenAsync(new Dictionary<string, string>());
            CosmosFileSource cosmos = (CosmosFileSource)source;
            HoldManyFaConversationsJob? job = null;
            try
            {
                ushort node = await cosmos.NodeOfAsync("D100", "/D100", default);
                job = new HoldManyFaConversationsJob(
                    () => new FaReadSource(node, "D100", "RIONOSUCH:TXT") { User = "SYSTEM", LocalUser = "SYSTEM" },
                    most: 64);
                using System.Threading.CancellationTokenSource stop = new System.Threading.CancellationTokenSource(TimeSpan.FromMinutes(15));
                await cosmos.Link.RunAsync(job, stop.Token);

                _output.WriteLine("held at once: " + job.HeldCount);
                _output.WriteLine("outcome: " + job.Outcome);
                _output.WriteLine("returned status: " + (job.ReturnedStatus.HasValue ? job.ReturnedStatus.Value.ToString() : "none"));
                for (int i = 0; i < job.RefusalFrames.Count; i++)
                {
                    _output.WriteLine("answer frame " + i + ": " + job.RefusalFrames[i]);
                }

                for (int i = 0; i < job.UncleanEnds.Count; i++)
                {
                    _output.WriteLine("unclean end: " + job.UncleanEnds[i]);
                }

                Assert.True(job.HeldCount > 0, "the server confirmed no conversation at all: " + job.Outcome);
                Assert.Empty(job.UncleanEnds);
            }
            finally
            {
                DumpLog(kind, nameof(FileServer_WhenEverySeatIsHeld_RecordsTheAnswerToOneMore), source);
            }
        }

        private CosmosFileSourceKind NewKind()
        {
            // One state folder for the whole test run, as a real node keeps one: D100 remembers
            // what it expects from us (after it refuses our restart announcement, INNAK, BUGS.md,
            // only the saved count is right), and the session port words go on from one test to
            // the next instead of starting at 0x0211 again. RETROIO_D100_STATE_FOLDER names a
            // folder kept across runs instead (LiveD100StateFolder).
            CosmosFileSourceKind kind = new CosmosFileSourceKind
            {
                StateFolder = LiveD100StateFolder.ForThisRun,
                LogLapbFrames = true,
                LinkSettings = new Dictionary<string, string>
                {
                    [CosmosLinkSettings.SystemId] = "19999",
                    [CosmosLinkSettings.LinkId] = CosmosLinkSettings.LinkHdlc,
                    [CosmosLinkSettings.HdlcModeId] = CosmosLinkSettings.HdlcTcpClient,
                    [CosmosLinkSettings.HdlcHostId] = "127.0.0.1",
                    [CosmosLinkSettings.HdlcPortId] = LiveD100FactAttribute.Port.ToString(),
                },
            };
            kind.Log = line => { lock (_lines) { _lines.Add(line); } };
            return kind;
        }

        private readonly List<string> _lines = new List<string>();

        /// <summary>
        /// Writes the whole frame log to the test output and keeps it as a file.
        /// </summary>
        /// <remarks>
        /// The file goes to a "live-logs" folder beside the test assembly, one file per test and
        /// run, named by test and local time. It is kept so that a failure, or a crash on D100,
        /// can be decoded frame by frame afterwards: every [tx] and [rx] line is the full
        /// SINTRAN header and body in hex.
        /// The source is closed here, after a held line stall is let go and before the file is
        /// written, so the log ends with our own close: the file server goodbye, the XMSG release
        /// and the LAPB disconnect. Without it the last frames before an XMSG error 27 on D100
        /// (BUGS.md) were not known, because the close ran after the log was written. The test's
        /// own using then finds the source closed already, which does nothing.
        /// </remarks>
        /// <param name="kind">
        /// The source kind whose log is written (kept for the call shape; the lines are collected here).
        /// </param>
        /// <param name="testName">
        /// The test's name, used in the file name.
        /// </param>
        /// <param name="source">
        /// The open file source, closed here so its close is in the log; or null.
        /// </param>
        private void DumpLog(CosmosFileSourceKind kind, string testName, object? source = null)
        {
            string folder = Path.Combine(AppContext.BaseDirectory, "live-logs");
            Directory.CreateDirectory(folder);
            HoldOnStall(Snapshot(), folder, source);
            if (source is IDisposable open)
            {
                lock (_lines)
                {
                    _lines.Add(DateTime.Now.ToString("HH:mm:ss.fff") + " [test] closing the file source; the lines below are our close");
                }

                // RETROIO_D100_CLOSE_VARIANT changes what reaches D100 at this close, for the
                // error 27 measurement (BUGS.md): the DISC held back, or the TCP line kept open.
                LiveD100CloseVariant variant = LiveD100Close.FromEnvironment();
                Action<string> note = line => { lock (_lines) { _lines.Add(DateTime.Now.ToString("HH:mm:ss.fff") + " " + line); } };
                IDisposable? keptLine = LiveD100Close.Prepare(variant, source, note);
                open.Dispose();
                if (keptLine != null)
                {
                    note("[test] close variant " + variant + ": TCP line kept open " + LiveD100Close.KeepLineFor.TotalSeconds + " s after the close");
                    System.Threading.Thread.Sleep(LiveD100Close.KeepLineFor);
                    keptLine.Dispose();
                    note("[test] close variant " + variant + ": TCP line closed now");
                }
            }

            string all = Snapshot();
            lock (_lines)
            {
                for (int i = 0; i < _lines.Count; i++)
                {
                    _output.WriteLine(_lines[i]);
                }
            }

            string file = Path.Combine(folder, testName + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".log");
            File.WriteAllText(file, all);
            _output.WriteLine("frame log kept in " + file);
        }

        private string Snapshot()
        {
            StringBuilder all = new StringBuilder();
            lock (_lines)
            {
                for (int i = 0; i < _lines.Count; i++)
                {
                    all.Append(_lines[i]).Append('\n');
                }
            }

            return all.ToString();
        }

        /// <summary>
        /// Keeps the HDLC connection to D100 open and idle after a line stall, when asked to.
        /// </summary>
        /// <remarks>
        /// RetroCore asked for this on 2026-12-08: after D100 stops answering on the line (our
        /// side logs "N2 (10) exhausted" and sends no SABM), it reads D100's HDLC card and SINTRAN's
        /// driver over the debugger while the line is still in that state. This runs inside the
        /// test before the file source is disposed, so the TCP connection stays open.
        /// Only when the environment variable RETROIO_D100_HOLD_ON_STALL is set. It writes a file
        /// named STALL-HOLD.txt in the live-logs folder and waits until somebody deletes it, at
        /// most 20 minutes.
        /// While it holds, a file named SEND-RR.txt in the same folder makes it send ONE RR with
        /// the P bit (the current N(R), the same frame the line's own polls use) and delete that
        /// file; the bytes sent and every frame seen afterwards go to a file named STALL-RR.log
        /// in the same folder, each line with its time. The LAPB layer is found by walking the
        /// file source's fields, because the source does not hand it out.
        /// </remarks>
        /// <param name="log">
        /// The test's whole frame log.
        /// </param>
        /// <param name="folder">
        /// The live-logs folder.
        /// </param>
        /// <param name="source">
        /// The open file source whose line is held, or null.
        /// </param>
        private void HoldOnStall(string log, string folder, object? source)
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("RETROIO_D100_HOLD_ON_STALL"))
                || !log.Contains("N2 (10) exhausted", StringComparison.Ordinal))
            {
                return;
            }

            string marker = Path.Combine(folder, "STALL-HOLD.txt");
            File.WriteAllText(marker, "D100 line stall held open since " + DateTime.Now.ToString("HH:mm:ss") + ". Delete this file to let the test end.\n");
            _output.WriteLine("line stall: connection held open, waiting for " + marker + " to be deleted");
            string trigger = Path.Combine(folder, "SEND-RR.txt");
            string rrLog = Path.Combine(folder, "STALL-RR.log");
            int linesBefore;
            lock (_lines)
            {
                linesBefore = _lines.Count;
            }

            RetroIO.Protocols.Xmsg.Live.LapbLayer? layer = FindLapbLayer(source);
            File.AppendAllText(rrLog, Stamp() + "hold started; LAPB layer " + (layer == null ? "NOT found, SEND-RR.txt will do nothing" : "found") + "\n");
            if (layer != null)
            {
                layer.OnTransmit += body =>
                {
                    byte[] wire = RetroIO.Protocols.Xmsg.Live.HdlcEncoder.Encode(body);
                    File.AppendAllText(rrLog, Stamp() + "sent body " + Convert.ToHexString(body) + " wire " + Convert.ToHexString(wire) + "\n");
                };
            }

            DateTime until = DateTime.UtcNow.AddMinutes(20);
            while (File.Exists(marker) && DateTime.UtcNow < until)
            {
                if (layer != null && File.Exists(trigger))
                {
                    File.Delete(trigger);
                    File.AppendAllText(rrLog, Stamp() + "SEND-RR.txt seen: sending one RR with P\n");
                    System.Reflection.MethodInfo? emit = typeof(RetroIO.Protocols.Xmsg.Live.LapbLayer).GetMethod("EmitSupervisory", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                    emit!.Invoke(layer, new object[] { RetroIO.Protocols.Xmsg.Hdlc.LapbControl.RrNibble, true, true });
                }

                lock (_lines)
                {
                    for (int i = linesBefore; i < _lines.Count; i++)
                    {
                        File.AppendAllText(rrLog, Stamp() + _lines[i] + "\n");
                    }

                    linesBefore = _lines.Count;
                }

                System.Threading.Thread.Sleep(200);
            }
        }

        private static string Stamp()
        {
            return DateTime.Now.ToString("HH:mm:ss.fff") + " ";
        }

        /// <summary>
        /// Finds the LAPB layer under a file source by walking its fields, breadth first.
        /// </summary>
        /// <param name="root">
        /// The file source, or null.
        /// </param>
        /// <returns>
        /// The first LAPB layer found, or null.
        /// </returns>
        private static RetroIO.Protocols.Xmsg.Live.LapbLayer? FindLapbLayer(object? root)
        {
            return FindObject(root, o => o is RetroIO.Protocols.Xmsg.Live.LapbLayer) as RetroIO.Protocols.Xmsg.Live.LapbLayer;
        }

        /// <summary>
        /// Finds the first object under a file source that <paramref name="match"/> accepts, by
        /// walking its fields breadth first.
        /// </summary>
        /// <param name="root">
        /// The file source, or null.
        /// </param>
        /// <param name="match">
        /// Says whether an object is the one wanted.
        /// </param>
        /// <returns>
        /// The first object found, or null.
        /// </returns>
        internal static object? FindObject(object? root, Func<object, bool> match)
        {
            if (root == null)
            {
                return null;
            }

            Queue<object> todo = new Queue<object>();
            HashSet<object> seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
            todo.Enqueue(root);
            seen.Add(root);
            while (todo.Count > 0 && seen.Count < 20000)
            {
                object current = todo.Dequeue();
                if (match(current))
                {
                    return current;
                }

                if (current is System.Collections.IEnumerable items && current is not string)
                {
                    try
                    {
                        System.Collections.IEnumerator e = items.GetEnumerator();
                        while (e.MoveNext())
                        {
                            if (e.Current != null && !e.Current.GetType().IsValueType && seen.Add(e.Current))
                            {
                                todo.Enqueue(e.Current);
                            }
                        }
                    }
                    catch (InvalidOperationException)
                    {
                        // A collection another thread changed while we walked it; its other
                        // fields are still walked below.
                    }
                }

                for (Type? t = current.GetType(); t != null && t != typeof(object); t = t.BaseType)
                {
                    System.Reflection.FieldInfo[] fields = t.GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly);
                    for (int i = 0; i < fields.Length; i++)
                    {
                        Type ft = fields[i].FieldType;
                        if (ft.IsPrimitive || ft.IsEnum || ft == typeof(string) || ft.IsPointer || ft.IsByRefLike)
                        {
                            continue;
                        }

                        object? value = fields[i].GetValue(current);
                        if (value != null && !value.GetType().IsValueType && seen.Add(value))
                        {
                            todo.Enqueue(value);
                        }
                    }
                }
            }

            return null;
        }

        private void Dump(string what, IReadOnlyList<FileMetadata> list)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append(what).Append(": ").Append(list.Count).Append(" entries");
            for (int i = 0; i < list.Count; i++)
            {
                sb.Append("\n  ").Append(list[i].Name).Append(' ').Append(list[i].Size);
            }

            _output.WriteLine(sb.ToString());
        }
    }
}
