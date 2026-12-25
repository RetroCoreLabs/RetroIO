//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.Globalization;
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
    /// A test against a PRIVATE copy of D100 over its Ethernet card. It runs only when it is named
    /// in <see cref="LiveD100FactAttribute.NamesVariable"/>, <see cref="PortVariable"/> gives the
    /// copy's Ethernet port, and that port answers on TCP; otherwise it is reported as SKIPPED with
    /// the reason, never as passed.
    /// </summary>
    /// <remarks>
    /// The copy's RetroCore.ini has <c>device add ETH 0 --net=listen:PORT</c>, so its Ethernet card
    /// waits for one TCP peer on that port and speaks the RETH framing there. There is no default
    /// port on purpose: the real D100 is on the shared hub (5010) and must not be reached from here.
    /// <para>
    /// This constructor also runs when tests are only LISTED, so the port is probed only after the
    /// name and the port have both been found.
    /// </para>
    /// </remarks>
    public sealed class LiveD100EthernetFactAttribute : FactAttribute
    {
        /// <summary>
        /// The environment variable that gives the TCP port of the D100 copy's Ethernet card.
        /// Empty or absent means the test is skipped.
        /// </summary>
        public const string PortVariable = "RETROIO_D100_ETH_PORT";

        /// <summary>
        /// Initializes a new instance of the <see cref="LiveD100EthernetFactAttribute"/> class,
        /// probing the port only when the test is named and a port is given.
        /// </summary>
        /// <param name="testName">
        /// The test method's name; the compiler fills it in.
        /// </param>
        public LiveD100EthernetFactAttribute([CallerMemberName] string testName = "")
        {
            int port = ReadPort();
            if (!LiveD100FactAttribute.IsNamed(testName, Environment.GetEnvironmentVariable(LiveD100FactAttribute.NamesVariable)))
            {
                Skip = "Talks to a D100 copy over Ethernet; runs only when " + LiveD100FactAttribute.NamesVariable + " names it (" + testName + ").";
            }
            else if (port == 0)
            {
                Skip = "No Ethernet port for the D100 copy: set " + PortVariable + ".";
            }
            else if (!Answers(port))
            {
                Skip = "The D100 copy's Ethernet card does not answer on 127.0.0.1:" + port + ".";
            }
        }

        /// <summary>
        /// Reads the port from <see cref="PortVariable"/>.
        /// </summary>
        /// <returns>
        /// The port, or 0 when the variable is empty or absent.
        /// </returns>
        internal static int ReadPort()
        {
            string? text = Environment.GetEnvironmentVariable(PortVariable);
            if (string.IsNullOrWhiteSpace(text))
            {
                return 0;
            }

            // A wrong value fails loudly rather than skipping quietly.
            return int.Parse(text, CultureInfo.InvariantCulture);
        }

        private static bool Answers(int port)
        {
            // NOTE: the copy's card takes ONE peer. This probe connection closes at once, before
            // the test's own link opens; it sends nothing.
            try
            {
                using TcpClient client = new TcpClient();
                return client.ConnectAsync("127.0.0.1", port).Wait(TimeSpan.FromSeconds(1)) && client.Connected;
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
    /// The COSMOS file source against a private D100 copy over Ethernet, as system 19999 with
    /// D100 (system 100) as the nearest machine.
    /// </summary>
    /// <remarks>
    /// On the copy LIST-SYSTEMS shows 19999 on the Ethernet link, so that is our system number.
    /// The test asks D100 for something it must answer: the machine list and then the file list
    /// of D100's file server, the same check as the HDLC test
    /// <see cref="CosmosFileSourceLiveTests.Root_ListsD100_AndD100ListsSystemFiles"/>.
    /// </remarks>
    public sealed class CosmosEthernetLiveTests
    {
        private readonly ITestOutputHelper _output;

        private readonly List<string> _lines = new List<string>();

        /// <summary>
        /// Initializes a new instance of the <see cref="CosmosEthernetLiveTests"/> class.
        /// </summary>
        /// <param name="output">
        /// The test output.
        /// </param>
        public CosmosEthernetLiveTests(ITestOutputHelper output)
        {
            _output = output;
        }

        /// <summary>
        /// Over Ethernet, the machine list names D100 and D100's file server lists its files.
        /// </summary>
        /// <returns>
        /// The test's task.
        /// </returns>
        [LiveD100EthernetFact]
        public async Task OverEthernet_RootListsD100_AndD100ListsSystemFiles()
        {
            CosmosFileSourceKind kind = new CosmosFileSourceKind
            {
                StateFolder = LiveD100StateFolder.ForThisRun,
                LogLapbFrames = true,
                LinkSettings = new Dictionary<string, string>
                {
                    [CosmosLinkSettings.SystemId] = "19999",
                    [CosmosLinkSettings.LinkId] = CosmosLinkSettings.LinkEthernet,
                    [CosmosLinkSettings.EthernetModeId] = CosmosLinkSettings.EthernetTcpConnect,
                    [CosmosLinkSettings.EthernetHostId] = "127.0.0.1",
                    [CosmosLinkSettings.EthernetPortId] = LiveD100EthernetFactAttribute.ReadPort().ToString(CultureInfo.InvariantCulture),
                    [CosmosLinkSettings.PeerSystemId] = "100",
                },
            };
            kind.Log = line => { lock (_lines) { _lines.Add(DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) + " " + line); } };
            IFileSource source = await kind.OpenAsync(new Dictionary<string, string>());
            try
            {
                IReadOnlyList<FileMetadata> machines = await source.ListAsync("/");
                Dump("/", machines);
                bool hasD100 = false;
                for (int i = 0; i < machines.Count; i++)
                {
                    hasD100 |= machines[i].Name == "D100" && machines[i].IsDirectory;
                }

                Assert.True(hasD100, "the machine list over Ethernet has no D100");

                IReadOnlyList<FileMetadata> files = await source.ListAsync("/D100");
                Dump("/D100", files);
                Assert.NotEmpty(files);
            }
            finally
            {
                // Closed before the log is written, so the log ends with our own close.
                source.Dispose();
                KeepLog(nameof(OverEthernet_RootListsD100_AndD100ListsSystemFiles));
            }
        }

        /// <summary>
        /// Writes the whole frame log to the test output and to a file in a "live-logs" folder
        /// beside the test assembly, so a failure can be decoded frame by frame afterwards.
        /// </summary>
        /// <param name="testName">
        /// The test's name, used in the file name.
        /// </param>
        private void KeepLog(string testName)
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
            string file = Path.Combine(folder, testName + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".log");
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
