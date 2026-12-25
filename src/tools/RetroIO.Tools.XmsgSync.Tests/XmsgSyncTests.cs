//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using RetroIO.Protocols.Xmsg.Hub;
using RetroIO.Protocols.Xmsg.Ndfs;
using RetroIO.Protocols.Xmsg.Plugins.Server;
using RetroIO.Protocols.Xmsg.Sync;
using RetroIO.Telemetry;

using Xunit;

namespace RetroIO.Tools.XmsgSync.Tests
{
    /// <summary>
    /// xmsg-sync run end to end: the program on node A's program port, node B's own <c>*FA-SERVER</c> serving a folder
    /// as the "machine" D19997, both nodes on one hub.
    /// </summary>
    /// <remarks>
    /// Both ends are RetroIO's, so these prove the program and RetroIO's file server agree on the conversation. They do
    /// not prove a real SINTRAN agrees; that is the live check on a D100 copy.
    /// </remarks>
    public sealed class XmsgSyncTests
    {
        private const string Machine = "D19997";
        private const string LoginUser = "ronny";
        private const string LoginPassword = "test-only-password";

        /// <summary>
        /// A push creates the file in the user's folder on the machine, with the same bytes.
        /// </summary>
        /// <returns>
        /// The test.
        /// </returns>
        [Fact]
        public async Task Push_CreatesTheFileOnTheMachine()
        {
            await using TwoNodes nodes = await TwoNodes.StartAsync(false);
            string local = Path.Combine(nodes.Root, "WATCH1.TXT");
            byte[] content = MakeContent(3000);
            File.WriteAllBytes(local, content);

            Run run = await nodes.RunAsync("push", local);

            Assert.True(run.Exit == 0, run.Output);
            Assert.Equal(content, File.ReadAllBytes(Path.Combine(nodes.Served, "SYSTEM", "WATCH1.TXT")));
        }

        /// <summary>
        /// A push of a 0-byte file makes an empty file on the machine and closes it, so a pull of it works straight
        /// after.
        /// </summary>
        /// <returns>
        /// The test.
        /// </returns>
        /// <remarks>
        /// BUGS.md, "xmsg-sync push of an empty file leaves the file open" (2026-12-13): the push made the file, then
        /// threw while building the end-of-file request (there is no last byte to name), before any close was sent.
        /// On D100 the file then stayed open: a later pull was refused with SINTRAN error 78.
        /// </remarks>
        [Fact]
        public async Task PushOfAnEmptyFile_MakesAnEmptyFileAndClosesIt()
        {
            await using TwoNodes nodes = await TwoNodes.StartAsync(false);
            string local = Path.Combine(nodes.Root, "EMPTY1.TXT");
            File.WriteAllBytes(local, Array.Empty<byte>());

            Run pushed = await nodes.RunAsync("push", local);
            Assert.True(pushed.Exit == 0, pushed.Output);
            string onMachine = Path.Combine(nodes.Served, "SYSTEM", "EMPTY1.TXT");
            Assert.True(File.Exists(onMachine), pushed.Output);
            Assert.Equal(0L, new FileInfo(onMachine).Length);

            string back = Path.Combine(nodes.Root, "pulled-empty.txt");
            Run pulled = await nodes.RunAsync("pull", "EMPTY1:TXT", "--to", back);
            Assert.True(pulled.Exit == 0, pulled.Output);
            Assert.Equal(0L, new FileInfo(back).Length);
        }

        /// <summary>
        /// A push without <c>--replace</c> sends the name quoted, which asks SINTRAN to CREATE the file; on an existing
        /// file SINTRAN refuses that with error 62 and changes nothing.
        /// </summary>
        /// <returns>
        /// The test.
        /// </returns>
        /// <remarks>
        /// RED ON PURPOSE (BUGS.md, "FaServer quoted open of an existing file", 2026-12-09): the program sends the
        /// quoted name, but RetroIO's own file server, which stands in for the machine here, ignores the quotes and
        /// opens the existing file. The test is right and the server is wrong.
        /// </remarks>
        [Fact]
        public async Task PushOfAnExistingName_IsRefusedWith62()
        {
            await using TwoNodes nodes = await TwoNodes.StartAsync(false);
            string onMachine = Path.Combine(nodes.Served, "SYSTEM", "WATCH2.TXT");
            File.WriteAllText(onMachine, "old");
            string local = Path.Combine(nodes.Root, "WATCH2.TXT");
            File.WriteAllText(local, "new content");

            Run refused = await nodes.RunAsync("push", local);
            Assert.True(refused.Exit == 1, refused.Output);
            Assert.Contains("--replace", refused.Output);
            Assert.Equal("old", File.ReadAllText(onMachine));
        }

        /// <summary>
        /// A push with <c>--replace</c> replaces a file that is there.
        /// </summary>
        /// <returns>
        /// The test.
        /// </returns>
        [Fact]
        public async Task PushWithReplace_ReplacesTheFile()
        {
            await using TwoNodes nodes = await TwoNodes.StartAsync(false);
            string onMachine = Path.Combine(nodes.Served, "SYSTEM", "WATCH3.TXT");
            File.WriteAllText(onMachine, "old");
            string local = Path.Combine(nodes.Root, "WATCH3.TXT");
            File.WriteAllText(local, "new content");

            Run replaced = await nodes.RunAsync("push", local, "--replace");
            Assert.True(replaced.Exit == 0, replaced.Output);
            Assert.Equal("new content", File.ReadAllText(onMachine));
        }

        /// <summary>
        /// A pull brings the machine's file here with the same bytes, across more than one block.
        /// </summary>
        /// <returns>
        /// The test.
        /// </returns>
        [Fact]
        public async Task Pull_BringsTheFileHere()
        {
            await using TwoNodes nodes = await TwoNodes.StartAsync(false);
            byte[] content = MakeContent(5000);
            File.WriteAllBytes(Path.Combine(nodes.Served, "SYSTEM", "REPORT.SYMB"), content);
            string local = Path.Combine(nodes.Root, "report.symb");

            Run run = await nodes.RunAsync("pull", "REPORT:SYMB", "--to", local);

            Assert.True(run.Exit == 0, run.Output);
            Assert.Equal(content, File.ReadAllBytes(local));
        }

        /// <summary>
        /// A pull of a file the machine does not have fails with the machine's own refusal, and writes nothing.
        /// </summary>
        /// <returns>
        /// The test.
        /// </returns>
        [Fact]
        public async Task PullOfAMissingFile_FailsWithTheMachinesError()
        {
            await using TwoNodes nodes = await TwoNodes.StartAsync(false);
            string local = Path.Combine(nodes.Root, "none.symb");

            Run run = await nodes.RunAsync("pull", "NOSUCH:SYMB", "--to", local);

            Assert.True(run.Exit == 1, run.Output);
            Assert.Contains("SINTRAN error", run.Output);
            Assert.False(File.Exists(local));
        }

        /// <summary>
        /// A machine the node does not know fails within the timeout, without hanging.
        /// </summary>
        /// <returns>
        /// The test.
        /// </returns>
        [Fact]
        public async Task PushToAnUnknownMachine_FailsWithinTheTimeout()
        {
            await using TwoNodes nodes = await TwoNodes.StartAsync(false);
            string local = Path.Combine(nodes.Root, "LOST.TXT");
            File.WriteAllText(local, "x");

            Stopwatch took = Stopwatch.StartNew();
            Run run = await nodes.RunAsync("push", local, "--machine", "D4242", "--timeout", "3");

            Assert.True(run.Exit == 1, run.Output);
            Assert.True(took.Elapsed < TimeSpan.FromSeconds(30), "took " + took.Elapsed);
        }

        /// <summary>
        /// The sync carries a new file to the machine and writes it into the ledger file.
        /// </summary>
        /// <returns>
        /// The test.
        /// </returns>
        [Fact]
        public async Task Sync_CarriesANewFileAndRemembersIt()
        {
            await using TwoNodes nodes = await TwoNodes.StartAsync(false);
            string folder = Path.Combine(nodes.Root, "out");
            string state = Path.Combine(nodes.Root, "state");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "CHATSV.PLNC"), "PROGRAM CHATSV");
            string arrived = Path.Combine(nodes.Served, "SYSTEM", "CHATSV.PLNC");
            string ledger = Path.Combine(state, FolderSync.LedgerFileName);

            using CancellationTokenSource stop = new CancellationTokenSource();
            Task<Run> sync = nodes.RunAsync(stop.Token, "sync", "--folder", folder, "--state", state);
            Stopwatch waited = Stopwatch.StartNew();
            while (!(File.Exists(arrived) && File.Exists(ledger) && SyncLedgerFile.Load(ledger).Count == 1)
                && waited.Elapsed < TimeSpan.FromSeconds(60) && !sync.IsCompleted)
            {
                await Task.Delay(50);
            }

            stop.Cancel();
            Run run = await sync;
            Assert.True(File.Exists(arrived), run.Output);
            Assert.Equal("PROGRAM CHATSV", File.ReadAllText(arrived));
            Assert.Equal(1, SyncLedgerFile.Load(ledger).Count);
            Assert.Equal(0, run.Exit);
        }

        /// <summary>
        /// From another address the program reaches the node over TLS with a pinned certificate and a RetroServer
        /// login, and carries a file; without the login the node refuses it.
        /// </summary>
        /// <returns>
        /// The test.
        /// </returns>
        [Fact]
        public async Task OverTlsFromAnotherAddress_LogsInAndPushes()
        {
            await using TwoNodes nodes = await TwoNodes.StartAsync(true);
            string local = Path.Combine(nodes.Root, "REMOTE.TXT");
            File.WriteAllText(local, "from the laptop");

            Run run = await nodes.RunAsync("push", local);
            Assert.True(run.Exit == 0, run.Output);
            Assert.Equal("from the laptop", File.ReadAllText(Path.Combine(nodes.Served, "SYSTEM", "REMOTE.TXT")));
            Assert.DoesNotContain(LoginPassword, run.Output);

            nodes.Settings.Password = null;
            Run refused = await nodes.RunAsync("push", local, "--replace");
            Assert.True(refused.Exit == 1, refused.Output);
            Assert.Contains("refused", refused.Output);
        }

        /// <summary>
        /// A password on the command line is refused, because a command line shows in the process list.
        /// </summary>
        [Fact]
        public void PasswordOnTheCommandLine_IsRefused()
        {
            CommandLine parsed;
            string error;
            Assert.False(CommandLine.TryParse(new string[] { "push", "A.TXT", "--password", "secret" }, out parsed, out error));
            Assert.Contains(SyncSettings.PasswordVariable, error);
        }

        /// <summary>
        /// The line that says where the program connects names no secret.
        /// </summary>
        [Fact]
        public void Describe_NamesNoSecret()
        {
            SyncSettings settings = new SyncSettings
            {
                Server = "https://server:5011",
                Pin = "AB",
                User = LoginUser,
                Password = LoginPassword,
                Token = "token-secret",
                SintranPasswords = new Dictionary<string, string> { { "SYSTEM", "sintran-secret" } },
            };

            string said = settings.Describe();
            Assert.DoesNotContain(LoginPassword, said);
            Assert.DoesNotContain("token-secret", said);
            Assert.DoesNotContain("sintran-secret", said);
            Assert.Contains(LoginUser, said);
        }

        /// <summary>
        /// The batch letter's parameters, put back in a header by the node's letter builder, give exactly the
        /// APPEND-REMOTE-BATCH letter RetroIO built against the capture.
        /// </summary>
        [Fact]
        public void BatchParameters_RebuildTheCapturedLetter()
        {
            byte[] parameters = BatchLetter.ParametersOf(0x1B, "D100", "SYSTEM", "JOB:BATC", "ARBOUT:SYMB");
            byte[] whole = RetroIO.Protocols.Xmsg.Api.XftraRequests.AppendRemoteBatch(0x1B, "D100", "SYSTEM", "JOB:BATC", "ARBOUT:SYMB", null).ToArray();
            byte[] rebuilt = RetroIO.Protocols.Xmsg.Api.XroutLetter.Build(0x1B, "*XFTRA", "D100", parameters, ReadOnlySpan<byte>.Empty);
            Assert.Equal(whole, rebuilt);
            Assert.True(parameters.Length > 0);
        }

        private static byte[] MakeContent(int length)
        {
            byte[] content = new byte[length];
            for (int i = 0; i < length; i++)
            {
                content[i] = (byte)('A' + (i % 26));
            }

            return content;
        }

        private sealed class Run
        {
            public Run(int exit, string output)
            {
                Exit = exit;
                Output = output;
            }

            public int Exit { get; }

            public string Output { get; }
        }

        /// <summary>
        /// Two nodes on one hub: A for the program, B with a file server on a temporary folder.
        /// </summary>
        private sealed class TwoNodes : IAsyncDisposable
        {
            private readonly HubServer _hub;
            private readonly XmsgNodeService _a;
            private readonly XmsgNodeService _b;

            private TwoNodes(HubServer hub, XmsgNodeService a, XmsgNodeService b, string root, SyncSettings settings)
            {
                _hub = hub;
                _a = a;
                _b = b;
                Root = root;
                Settings = settings;
            }

            public string Root { get; }

            public string Served
            {
                get { return Path.Combine(Root, "served"); }
            }

            public SyncSettings Settings { get; }

            public static async Task<TwoNodes> StartAsync(bool tls)
            {
                string root = Path.Combine(Path.GetTempPath(), "xmsg-sync-test-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(Path.Combine(root, "served", "SYSTEM"));
                HubServer hub = new HubServer(IPAddress.Loopback, 0);
                hub.Start();
                XmsgNodeServiceOptions optionsA = new XmsgNodeServiceOptions
                {
                    SystemNumber = 19998,
                    PeerSystemNumber = 19997,
                    Ethernet = "tcp:127.0.0.1:" + hub.Port,

                    // Port 0: the system picks node A's program port when the node binds it; the node says which once it
                    // is up, and the program's address is filled in then. A port taken as free beforehand could be taken by
                    // another test process before the bind.
                    PluginPort = 0,
                    StateDirectory = Path.Combine(root, "nodeA"),
                };

                SyncSettings settings = new SyncSettings
                {
                    Machine = Machine,
                    SintranUser = "SYSTEM",
                    TimeoutSeconds = 30,
                    StateFolder = Path.Combine(root, "state"),
                };

                string? waitFor = null;
                if (tls)
                {
                    string pfxPath = Path.Combine(root, "node.pfx");
                    byte[] pfx = MakePfx("node", "test-only");
                    File.WriteAllBytes(pfxPath, pfx);
                    using X509Certificate2 node = X509CertificateLoader.LoadPkcs12(pfx, "test-only");
                    IPAddress own = OwnNetworkAddress();
                    optionsA.TlsCertificatePath = pfxPath;
                    optionsA.TlsCertificatePassword = "test-only";
                    optionsA.PluginTlsEnabled = true;
                    optionsA.PluginBindAddress = own.ToString();
                    optionsA.ConsoleLogin = CheckLogin;
                    settings.Pin = XmsgTls.Sha256Thumbprint(node);
                    settings.User = LoginUser;
                    settings.Password = LoginPassword;
                    waitFor = "Programs connect to https://";
                }

                XmsgNodeService a = new XmsgNodeService(optionsA, null);
                XmsgNodeService b = new XmsgNodeService(
                    new XmsgNodeServiceOptions
                    {
                        SystemNumber = 19997,
                        PeerSystemNumber = 19998,
                        Ethernet = "tcp:127.0.0.1:" + hub.Port,
                        PluginPort = 0,
                        StateDirectory = Path.Combine(root, "nodeB"),
                        FileStore = new FaUserFolders(Path.Combine(root, "served")),
                    },
                    null);
                await a.StartAsync(CancellationToken.None);
                await b.StartAsync(CancellationToken.None);
                int portA = await a.ProgramPortOpened.WaitAsync(TimeSpan.FromSeconds(30));
                settings.Server = (tls ? "https://" : "http://") + optionsA.PluginBindAddress + ":" + portA;
                TwoNodes nodes = new TwoNodes(hub, a, b, root, settings);
                await WaitForPortAsync(optionsA.PluginBindAddress, portA);

                // Each node logs "the link is up" once it has heard from the other. A program that sends before both
                // have is told the machine is not there (XERNA). Until 2026-12-25 this wait was missing and the tests
                // passed only because the first port probe usually failed and slept 50 ms, which gave the link time;
                // with the real port known at once the probe answered at once and the pushes went out too early.
                await WaitForLogAsync(a, "heard from 19997; the link is up");
                await WaitForLogAsync(b, "heard from 19998; the link is up");
                if (waitFor != null)
                {
                    await WaitForLogAsync(a, waitFor);
                }

                return nodes;
            }

            public Task<Run> RunAsync(params string[] args)
            {
                return RunAsync(CancellationToken.None, args);
            }

            public async Task<Run> RunAsync(CancellationToken cancel, params string[] args)
            {
                CommandLine command;
                string error;
                Assert.True(CommandLine.TryParse(args, out command, out error), error);
                SyncSettings settings = new SyncSettings
                {
                    Server = Settings.Server,
                    Pin = Settings.Pin,
                    User = Settings.User,
                    Password = Settings.Password,
                    Machine = Settings.Machine,
                    SintranUser = Settings.SintranUser,
                    TimeoutSeconds = Settings.TimeoutSeconds,
                    StateFolder = Settings.StateFolder,
                    QuietSeconds = 1,
                    ScanSeconds = 1,
                };
                command.ApplyTo(settings);
                StringWriter output = new StringWriter();
                TextWriter safe = TextWriter.Synchronized(output);

                // The program's work is blocking; it runs on the pool, as it runs on its own thread in the real program.
                int exit = await Task.Run(() => Commands.RunAsync(command, settings, safe, cancel));
                if (exit != 0)
                {
                    // Both nodes' own lines, so a failure says what the nodes saw, not only what the program saw.
                    AppendLog(output, "[node A] ", _a);
                    AppendLog(output, "[node B] ", _b);
                }

                return new Run(exit, output.ToString());
            }

            public async ValueTask DisposeAsync()
            {
                await _a.StopAsync(CancellationToken.None);
                _a.Dispose();
                await _b.StopAsync(CancellationToken.None);
                _b.Dispose();
                _hub.Stop();
                try
                {
                    Directory.Delete(Root, true);
                }
                catch (IOException)
                {
                    // A file still held by a stopping node; the temp folder is cleared by the next run's owner.
                }
            }

            private static void AppendLog(StringWriter output, string tag, XmsgNodeService node)
            {
                List<TelemetryLogRecord> said = new List<TelemetryLogRecord>();
                node.Telemetry.CollectLog(0, said);
                for (int i = 0; i < said.Count; i++)
                {
                    output.WriteLine(tag + said[i].Message);
                }
            }

            private static async Task WaitForLogAsync(XmsgNodeService node, string text)
            {
                Stopwatch waited = Stopwatch.StartNew();
                while (true)
                {
                    List<TelemetryLogRecord> said = new List<TelemetryLogRecord>();
                    node.Telemetry.CollectLog(0, said);
                    for (int i = 0; i < said.Count; i++)
                    {
                        if (said[i].Message.Contains(text, StringComparison.Ordinal))
                        {
                            return;
                        }
                    }

                    Assert.True(waited.Elapsed < TimeSpan.FromSeconds(30), "the node never logged: " + text);
                    await Task.Delay(20);
                }
            }

            private static async Task WaitForPortAsync(string address, int port)
            {
                // The program port opens a moment after StartAsync returns; the program itself does not retry a connect.
                Stopwatch waited = Stopwatch.StartNew();
                while (true)
                {
                    using TcpClient probe = new TcpClient();
                    try
                    {
                        await probe.ConnectAsync(IPAddress.Parse(address), port);
                        return;
                    }
                    catch (SocketException) when (waited.Elapsed < TimeSpan.FromSeconds(30))
                    {
                        await Task.Delay(50);
                    }
                }
            }

            private static bool CheckLogin(string user, string password)
            {
                return user == LoginUser && password == LoginPassword;
            }

            private static byte[] MakePfx(string name, string password)
            {
                using RSA key = RSA.Create(2048);
                CertificateRequest request = new CertificateRequest("CN=" + name, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                using X509Certificate2 made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
                return made.Export(X509ContentType.Pkcs12, password);
            }

            private static IPAddress OwnNetworkAddress()
            {
                NetworkInterface[] cards = NetworkInterface.GetAllNetworkInterfaces();
                for (int i = 0; i < cards.Length; i++)
                {
                    if (cards[i].OperationalStatus != OperationalStatus.Up || cards[i].NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    {
                        continue;
                    }

                    UnicastIPAddressInformationCollection addresses = cards[i].GetIPProperties().UnicastAddresses;
                    for (int j = 0; j < addresses.Count; j++)
                    {
                        IPAddress address = addresses[j].Address;
                        byte[] bytes = address.GetAddressBytes();
                        if (address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(address) && !(bytes[0] == 169 && bytes[1] == 254))
                        {
                            return address;
                        }
                    }
                }

                Assert.Fail("This computer has no network address other than loopback, so a caller from another address cannot be made.");
                return IPAddress.None;
            }

            private static int FreePort()
            {
                TcpListener probe = new TcpListener(IPAddress.Loopback, 0);
                probe.Start();
                int port = ((IPEndPoint)probe.LocalEndpoint).Port;
                probe.Stop();
                return port;
            }
        }
    }
}
