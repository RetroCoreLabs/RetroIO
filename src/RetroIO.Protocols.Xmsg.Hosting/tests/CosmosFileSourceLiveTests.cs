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
    /// A test that runs only when the live D100 machine's HDLC line answers on TCP; otherwise it is
    /// reported as SKIPPED with the reason, never as passed.
    /// </summary>
    /// <remarks>
    /// D100 is an emulated SINTRAN K machine with COSMOS, system number 100. Its HDLC line 2
    /// listens on TCP <see cref="Port"/> on this computer and knows system 19999 on that line.
    /// </remarks>
    public sealed class LiveD100FactAttribute : FactAttribute
    {
        /// <summary>
        /// The TCP port of D100's HDLC line 2.
        /// </summary>
        public const int Port = 10362;

        /// <summary>
        /// Initializes a new instance of the <see cref="LiveD100FactAttribute"/> class, probing the port.
        /// </summary>
        public LiveD100FactAttribute()
        {
            if (!Answers())
            {
                Skip = "The live D100 HDLC line does not answer on 127.0.0.1:" + Port + ".";
            }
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
                DumpLog(kind);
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
                DumpLog(kind);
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
                DumpLog(kind);
            }
        }

        private CosmosFileSourceKind NewKind(TempFolder state)
        {
            CosmosFileSourceKind kind = new CosmosFileSourceKind
            {
                StateFolder = state.Path,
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

        private void DumpLog(CosmosFileSourceKind kind)
        {
            lock (_lines)
            {
                for (int i = 0; i < _lines.Count; i++)
                {
                    _output.WriteLine(_lines[i]);
                }
            }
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
