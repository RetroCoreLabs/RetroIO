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
        /// The TCP port of D100's HDLC line 2.
        /// </summary>
        public const int Port = 10362;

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
            using TempFolder state = new TempFolder();
            CosmosFileSourceKind kind = NewKind(state);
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
                DumpLog(kind, nameof(Root_ListsD100_AndD100ListsSystemFiles));
            }
        }

        [LiveD100Fact]
        public async Task ACancelledListing_SaysGoodbye_AndTheNextListingWorks()
        {
            using TempFolder state = new TempFolder();
            CosmosFileSourceKind kind = NewKind(state);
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
                DumpLog(kind, nameof(ACancelledListing_SaysGoodbye_AndTheNextListingWorks));
            }
        }

        [LiveD100Fact]
        public async Task ACancelledWrite_ClosesItsFile_SoItCanBeDeleted()
        {
            using TempFolder state = new TempFolder();
            CosmosFileSourceKind kind = NewKind(state);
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
                DumpLog(kind, nameof(ACancelledWrite_ClosesItsFile_SoItCanBeDeleted));
            }
        }

        [LiveD100Fact]
        public async Task Write_Read_Delete_RoundTrip()
        {
            using TempFolder state = new TempFolder();
            CosmosFileSourceKind kind = NewKind(state);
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
                DumpLog(kind, nameof(Write_Read_Delete_RoundTrip));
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
            using TempFolder state = new TempFolder();
            CosmosFileSourceKind kind = NewKind(state);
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
                DumpLog(kind, nameof(AnEmptyFile_ReadsAsNoBytes));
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
            using TempFolder state = new TempFolder();
            CosmosFileSourceKind kind = NewKind(state);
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
                DumpLog(kind, nameof(AShortFile_ReadsAsItsBytes));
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
            using TempFolder state = new TempFolder();
            CosmosFileSourceKind kind = NewKind(state);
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
                DumpLog(kind, nameof(AFileWithNoPages_ReadsAsNoBytes));
            }
        }

        [LiveD100Fact]
        public async Task WrongPassword_IsLoginRefused()
        {
            using TempFolder state = new TempFolder();
            CosmosFileSourceKind kind = NewKind(state);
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
                DumpLog(kind, nameof(WrongPassword_IsLoginRefused));
            }
        }

        private CosmosFileSourceKind NewKind(TempFolder state)
        {
            CosmosFileSourceKind kind = new CosmosFileSourceKind
            {
                StateFolder = state.Path,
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
        /// </remarks>
        /// <param name="kind">
        /// The source kind whose log is written (kept for the call shape; the lines are collected here).
        /// </param>
        /// <param name="testName">
        /// The test's name, used in the file name.
        /// </param>
        private void DumpLog(CosmosFileSourceKind kind, string testName)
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
            string file = Path.Combine(folder, testName + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".log");
            File.WriteAllText(file, all.ToString());
            _output.WriteLine("frame log kept in " + file);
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
