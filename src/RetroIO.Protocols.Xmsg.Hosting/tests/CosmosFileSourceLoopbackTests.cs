//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using RetroIO.Protocols.Xmsg.Hosting.FileSources;
using RetroIO.Protocols.Xmsg.ListRouting;
using RetroIO.Protocols.Xmsg.Live;
using RetroIO.Protocols.Xmsg.Ndfs;
using RetroIO.Protocols.Xmsg.Live.Seam;
using RetroIO.Protocols.Xmsg.Node.Seam;
using RetroIO.Protocols.Xmsg.Servers.Fa;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;
using Xunit;
using Xunit.Abstractions;

namespace RetroIO.Protocols.Xmsg.Hosting.Tests
{
    /// <summary>
    /// The COSMOS file source against RetroIO's own file server (<c>*FA-SERVER</c>), both in this
    /// test process, joined by one HDLC line over local TCP. No ND machine is needed.
    /// </summary>
    /// <remarks>
    /// <para><b>How the two nodes are joined</b></para>
    /// <para>
    /// The client is the file source, set to dial an HDLC line (the <c>tcp_client</c> mode) on a
    /// local port the test listens on, as system 19999. The server is a RetroIO XMSG node, system 102,
    /// built by <see cref="XmsgNodeBuilder"/> with a file server over a temporary folder, that takes
    /// that call over the same TCP bridge and LAPB code a real HDLC line uses.
    /// </para>
    /// <para>
    /// Until 2026-12-25 the client waited (<c>tcp_server</c>) on a port taken as free beforehand and
    /// closed again, and the served node dialled it. Under a full parallel test run another process
    /// could take that port before the client bound it. The file source learns its listening port only
    /// from its settings, so the test now holds the listening socket itself, on a port the system picked.
    /// </para>
    /// <para><b>What this shows and what it does not</b></para>
    /// <para>
    /// Both sides are RetroIO code, so a pass shows the two agree with each other. It does not show
    /// that either agrees with SINTRAN; that is what <see cref="CosmosFileSourceLiveTests"/> is for.
    /// The operations are the same as there, except the wrong-password check: our file server reads
    /// the password word but does not check it (see <c>FaServer</c>, the reserve handler), so there
    /// is nothing to test on that side yet.
    /// </para>
    /// </remarks>
    public sealed class CosmosFileSourceLoopbackTests
    {
        // Our client's system number, the same one the live test uses.
        private const ushort ClientSystem = 19999;

        // The served node's system number. Its name in the name table is "D102".
        private const ushort ServerSystem = 102;

        private const string ServerMachine = "D102";

        private readonly ITestOutputHelper _output;
        private readonly List<string> _lines = new List<string>();

        public CosmosFileSourceLoopbackTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public async Task Root_ListsTheServerNode_AndTheNodeListsItsFiles()
        {
            using TempFolder served = new TempFolder();
            Directory.CreateDirectory(Path.Combine(served.Path, "SYSTEM"));
            File.WriteAllText(Path.Combine(served.Path, "SYSTEM", "HELLO.SYMB"), "hello from the server");
            File.WriteAllText(Path.Combine(served.Path, "SYSTEM", "OTHER.DATA"), "second file");

            await using Loopback loop = await Loopback.StartAsync(served.Path, Add);
            try
            {
                IReadOnlyList<FileMetadata> machines = await loop.Source.ListAsync("/");
                Dump("/", machines);

                // The served node's own system row, from its name table. Our own row is left out by
                // the file source, so the server's is the only one.
                Assert.Single(machines);
                Assert.Equal(ServerMachine, machines[0].Name);
                Assert.True(machines[0].IsDirectory);

                IReadOnlyList<FileMetadata> files = await loop.Source.ListAsync("/" + ServerMachine);
                Dump("/" + ServerMachine, files);
                Assert.Equal(2, files.Count);
                bool hello = false;
                bool other = false;
                for (int i = 0; i < files.Count; i++)
                {
                    if (files[i].Name == "HELLO:SYMB")
                    {
                        hello = true;
                        Assert.Equal(21, files[i].Size);
                    }

                    if (files[i].Name == "OTHER:DATA")
                    {
                        other = true;
                        Assert.Equal(11, files[i].Size);
                    }
                }

                Assert.True(hello, "HELLO:SYMB is not in the listing");
                Assert.True(other, "OTHER:DATA is not in the listing");
            }
            finally
            {
                DumpLog();
            }
        }

        [Fact]
        public async Task Write_Read_Delete_RoundTrip()
        {
            using TempFolder served = new TempFolder();
            Directory.CreateDirectory(Path.Combine(served.Path, "SYSTEM"));

            byte[] content = new byte[1500];
            for (int i = 0; i < content.Length; i++)
            {
                content[i] = (byte)('A' + (i % 26));
            }

            string path = "/" + ServerMachine + "/RIOTEST:TXT";
            await using Loopback loop = await Loopback.StartAsync(served.Path, Add);
            try
            {
                await loop.Source.WriteAsync(path, new MemoryStream(content));

                // The file is on the server's disk, byte for byte, as NAME.TYPE in the user's folder.
                string onDisk = Path.Combine(served.Path, "SYSTEM", "RIOTEST.TXT");
                Assert.True(File.Exists(onDisk), "the written file is not in the served folder");
                Assert.Equal(Convert.ToHexString(content), Convert.ToHexString(File.ReadAllBytes(onDisk)));

                using (Stream read = await loop.Source.OpenReadAsync(path))
                {
                    MemoryStream copy = new MemoryStream();
                    await read.CopyToAsync(copy);
                    Assert.Equal(Convert.ToHexString(content), Convert.ToHexString(copy.ToArray()));
                }

                await loop.Source.DeleteAsync(path);
                Assert.False(File.Exists(onDisk), "the deleted file is still in the served folder");
                FileSourceException gone = await Assert.ThrowsAsync<FileSourceException>(() => loop.Source.OpenReadAsync(path));
                Assert.Equal(FileSourceError.NotFound, gone.Error);
            }
            finally
            {
                DumpLog();
            }
        }

        private void Add(string line)
        {
            lock (_lines)
            {
                _lines.Add(line);
            }
        }

        private void DumpLog()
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

        /// <summary>
        /// The two nodes and the line between them, started together and stopped together.
        /// </summary>
        private sealed class Loopback : IAsyncDisposable
        {
            private readonly List<IDisposable> _parts = new List<IDisposable>();
            private CancellationTokenSource? _stop;
            private Task? _serverPump;

            private Loopback()
            {
            }

            public IFileSource Source { get; private set; } = null!;

            /// <summary>
            /// Listens on a port the system picks, has the client dial it, and joins the served node to that call.
            /// </summary>
            /// <param name="servedRoot">
            /// The folder the file server serves, one folder per SINTRAN user.
            /// </param>
            /// <param name="log">
            /// Where both nodes write their lines.
            /// </param>
            /// <returns>
            /// The running pair, with the file source open.
            /// </returns>
            public static async Task<Loopback> StartAsync(string servedRoot, XmsgLogHandler log)
            {
                Loopback loop = new Loopback();
                try
                {
                    await loop.StartCoreAsync(servedRoot, log);
                    return loop;
                }
                catch
                {
                    await loop.DisposeAsync();
                    throw;
                }
            }

            private async Task StartCoreAsync(string servedRoot, XmsgLogHandler log)
            {
                TempFolder clientState = new TempFolder();
                _parts.Add(clientState);
                TempFolder serverState = new TempFolder();
                _parts.Add(serverState);
                // The served node's end of the line: a port the system picks when it is bound, held from here on.
                _stop = new CancellationTokenSource();
                TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
                listener.Start();
                int port = ((IPEndPoint)listener.LocalEndpoint).Port;
                Task<TcpClient> called = listener.AcceptTcpClientAsync(_stop.Token).AsTask();

                // The client: the file source, dialling the HDLC line on that port.
                CosmosFileSourceKind kind = new CosmosFileSourceKind
                {
                    StateFolder = clientState.Path,
                    LinkSettings = new Dictionary<string, string>
                    {
                        [CosmosLinkSettings.SystemId] = ClientSystem.ToString(),
                        [CosmosLinkSettings.LinkId] = CosmosLinkSettings.LinkHdlc,
                        [CosmosLinkSettings.HdlcModeId] = CosmosLinkSettings.HdlcTcpClient,
                        [CosmosLinkSettings.HdlcHostId] = "127.0.0.1",
                        [CosmosLinkSettings.HdlcPortId] = port.ToString(),
                    },
                };
                kind.Log = line => log("[client] " + line);
                Task<IFileSource> opening = kind.OpenAsync(new Dictionary<string, string>());

                // The client dials in; the served node takes the call.
                TcpBridgeTransport transport;
                try
                {
                    transport = new TcpBridgeTransport(await AcceptAsync(called, opening));
                }
                finally
                {
                    listener.Stop();
                }

                _parts.Add(transport);

                // The served node, built the way a RetroIO runner builds one: its own system row,
                // and the client as a neighbour on this line.
                List<RoutingTableEntry> routes = new TopologyConfig
                {
                    Self = ServerSystem,
                    Nodes =
                    {
                        new TopologyNode { Id = ServerSystem, Reach = "local" },
                        new TopologyNode { Id = ClientSystem, Reach = "neighbour", Link = 1 },
                    },
                }.BuildRoutingEntries(ServerSystem);
                XmsgLogHandler serverLog = line => log("[server] " + line);
                FaServer files = XmsgNodeBuilder.CreateFileServer(new FaUserFolders(servedRoot), 0, serverState.Path, serverLog);
                LapbLayer lapb = new LapbLayer(ServerSystem);
                LapbLayerAdapter adapter = new LapbLayerAdapter("hdlc:loopback", transport, lapb) { Log = serverLog };
                _parts.Add(adapter);
                XmsgHostedNode node = XmsgNodeBuilder.Build(
                    adapter, ServerSystem, routes,
                    new XmsgNodeOptions { StateDirectory = serverState.Path, FileServer = files, Log = serverLog });

                // Every turn of the line's loop pumps the node, on the line's own thread.
                adapter.LoopTick += () => node.Host.Pump();
                adapter.Initiate();
                _serverPump = adapter.RunAsync(_stop.Token, TimeSpan.FromMilliseconds(20));

                Source = await opening.WaitAsync(TimeSpan.FromSeconds(30));
                _parts.Insert(0, Source);
            }

            /// <summary>
            /// Waits for the client's call, or shows why the client failed first.
            /// </summary>
            private static async Task<TcpClient> AcceptAsync(Task<TcpClient> called, Task<IFileSource> opening)
            {
                Task first = await Task.WhenAny(called, opening).WaitAsync(TimeSpan.FromSeconds(30));
                if (first == opening && opening.IsFaulted)
                {
                    // The client failed before it dialled; show why.
                    await opening;
                }

                return await called.WaitAsync(TimeSpan.FromSeconds(30));
            }

            private async Task<TcpBridgeTransport> DialAsync(int port, Task<IFileSource> opening)
            {
                DateTime until = DateTime.UtcNow.AddSeconds(10);
                while (true)
                {
                    if (opening.IsFaulted)
                    {
                        // The client failed before it listened; show why.
                        await opening;
                    }

                    try
                    {
                        return await TcpBridgeTransport.ConnectAsync("127.0.0.1", port, _stop!.Token);
                    }
                    catch (SocketException) when (DateTime.UtcNow < until)
                    {
                        await Task.Delay(50);
                    }
                }
            }

            // A port nobody listens on now: the system picks one, and it is closed again at once.
            private static int FreePort()
            {
                TcpListener probe = new TcpListener(IPAddress.Loopback, 0);
                probe.Start();
                int port = ((IPEndPoint)probe.LocalEndpoint).Port;
                probe.Stop();
                return port;
            }

            public async ValueTask DisposeAsync()
            {
                // The client first, so it says goodbye on a line that is still up.
                for (int i = 0; i < _parts.Count; i++)
                {
                    if (_parts[i] is IFileSource)
                    {
                        _parts[i].Dispose();
                    }
                }

                _stop?.Cancel();
                if (_serverPump != null)
                {
                    try
                    {
                        await _serverPump.WaitAsync(TimeSpan.FromSeconds(5));
                    }
                    catch (OperationCanceledException)
                    {
                        // The pump ends by cancellation.
                    }
                    catch (IOException)
                    {
                        // The client closed the line first.
                    }
                }

                for (int i = _parts.Count - 1; i >= 0; i--)
                {
                    if (!(_parts[i] is IFileSource))
                    {
                        _parts[i].Dispose();
                    }
                }

                _stop?.Dispose();
            }
        }
    }
}
