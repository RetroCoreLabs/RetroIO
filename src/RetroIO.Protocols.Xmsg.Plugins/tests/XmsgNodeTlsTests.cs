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
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;

using Grpc.Net.Client;

using RetroIO.Protocols.Xmsg.Live;
using RetroIO.Protocols.Xmsg.Live.Seam;
using RetroIO.Protocols.Xmsg.Node.Seam;
using RetroIO.Protocols.Xmsg.Plugins.Client;
using RetroIO.Protocols.Xmsg.Plugins.Server;
using RetroIO.Telemetry;

using Xunit;
using Xunit.Abstractions;

namespace RetroIO.Protocols.Xmsg.Plugins.Tests
{
    /// <summary>
    /// TLS and the login on the node's HDLC lines and its program port. The
    /// certificates are self-signed, made in the test, and
    /// kept in the test's own temporary folder, which is deleted at the end.
    /// </summary>
    /// <remarks>
    /// Two tests listen on this computer's own network address (not 127.0.0.1), because "from another computer" is
    /// decided by the caller's address; they connect to it from this computer. A computer with no network address
    /// fails them with that reason.
    /// </remarks>
    public sealed class XmsgNodeTlsTests
    {
        private const ushort NodeSystem = 102;
        private const ushort InMachine = 19999;
        private const ushort OutMachine = 19997;
        private const string User = "ronny";
        private const string Password = "secret";

        private readonly ITestOutputHelper _output;

        /// <summary>
        /// Initializes a new instance of the <see cref="XmsgNodeTlsTests"/> class.
        /// </summary>
        /// <param name="output">
        /// Where the logs go.
        /// </param>
        public XmsgNodeTlsTests(ITestOutputHelper output)
        {
            _output = output;
        }

        /// <summary>
        /// A machine dials in over TLS, the node dials a second machine over TLS (pinned self-signed certificate), and a
        /// datagram from the first is relayed to the second: both TLS lines carry traffic.
        /// </summary>
        /// <returns>
        /// The test.
        /// </returns>
        [Fact]
        public async Task ATlsDialInLineAndATlsDialOutLine_CarryADatagram()
        {
            using TestFolder root = new TestFolder();
            using X509Certificate2 farCertificate = MakeCertificate("far");
            using CancellationTokenSource stop = new CancellationTokenSource(TimeSpan.FromSeconds(60));

            // Every port here is picked by the system when it is bound (port 0); a port taken as free beforehand
            // could be taken by another test process before the bind.
            TcpListener outListener = ListenOnAnyPort();
            int outPort = PortOf(outListener);
            Task<XmsgStreamLine> farLine = AcceptTlsAsync(outListener, farCertificate, stop.Token);
            XmsgNodeService service = NewService(root, 0,
                "in " + InMachine + " tls, out " + OutMachine + " 127.0.0.1:" + outPort + " tls:" + XmsgTls.Sha256Thumbprint(farCertificate));
            try
            {
                await service.StartAsync(CancellationToken.None);
                int listenPort = await ListenerPortAsync(service);
                TaskCompletionSource<byte[]> arrived = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
                Task farStation = RunStationAsync(await farLine, OutMachine, null, arrived, stop.Token);

                // The node sends nothing on for a machine whose line is not up, and the datagram below is sent once.
                await WaitForLogAsync(service, "LAPB is up to " + OutMachine);

                XmsgStreamLine nearLine = await DialNodeAsync("127.0.0.1", listenPort, root.NodePin, stop.Token);
                byte[] sent = Datagram(OutMachine, InMachine);
                Task nearStation = RunStationAsync(nearLine, InMachine, sent, null, stop.Token);

                byte[] got = await arrived.Task.WaitAsync(TimeSpan.FromSeconds(30));
                Assert.Equal(sent.Length, got.Length);
                Assert.True(SintranDatagramRelay.HasValidChecksum(got));
                Assert.Equal(sent[SintranDatagramRelay.HeaderSize], got[SintranDatagramRelay.HeaderSize]);

                stop.Cancel();
                await Task.WhenAll(farStation, nearStation);
            }
            finally
            {
                await StopAsync(service);
            }
        }

        /// <summary>
        /// A dial-out line whose login the far node refuses used to be logged once as "could not
        /// be dialled" and then never again. A refused login is a setting to fix, so it is told plainly on every try.
        /// </summary>
        /// <returns>
        /// The test.
        /// </returns>
        [Fact]
        public async Task ADialOutLoginThatIsRefused_IsToldOnEveryTry()
        {
            using TestFolder root = new TestFolder();
            using X509Certificate2 farCertificate = MakeCertificate("far");
            using CancellationTokenSource stop = new CancellationTokenSource(TimeSpan.FromSeconds(60));

            // The far node: takes TLS, reads the login, answers 01 (refused) and hangs up, again and again. Its port is
            // picked by the system when it is bound.
            TcpListener far = ListenOnAnyPort();
            int outPort = PortOf(far);
            Task refuser = Task.Run(async () =>
            {
                while (!stop.IsCancellationRequested)
                {
                    TcpClient client;
                    try
                    {
                        client = await far.AcceptTcpClientAsync(stop.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }

                    using (client)
                    using (SslStream tls = new SslStream(client.GetStream(), false))
                    {
                        try
                        {
                            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = farCertificate }, stop.Token);
                            // The login: the 4-byte mark, then the name and the password, each after its length byte.
                            byte[] buffer = new byte[256];
                            await tls.ReadExactlyAsync(buffer.AsMemory(0, 5), stop.Token);
                            int nameLength = buffer[4];
                            await tls.ReadExactlyAsync(buffer.AsMemory(0, nameLength + 1), stop.Token);
                            int passwordLength = buffer[nameLength];
                            await tls.ReadExactlyAsync(buffer.AsMemory(0, passwordLength), stop.Token);
                            await tls.WriteAsync(new byte[] { 0x01 }, stop.Token);
                            await tls.FlushAsync(stop.Token);
                        }
                        catch (Exception ex) when (ex is IOException || ex is OperationCanceledException || ex is System.Security.Authentication.AuthenticationException)
                        {
                            // The node hung up first, or the test is over.
                        }
                    }
                }
            });

            XmsgNodeServiceOptions options = NewOptions(root, 0,
                "out " + OutMachine + " 127.0.0.1:" + outPort + " tls:" + XmsgTls.Sha256Thumbprint(farCertificate), "127.0.0.1");
            options.HdlcLoginUser = User;
            options.HdlcLoginPassword = "wrong";
            XmsgNodeService service = new XmsgNodeService(options, null, null);
            try
            {
                await service.StartAsync(CancellationToken.None);
                DateTime giveUp = DateTime.UtcNow.AddSeconds(30);
                while (CountLog(service, "refused the login as '" + User + "'") < 2)
                {
                    Assert.True(DateTime.UtcNow < giveUp, "the refused login was not told on each try");
                    await Task.Delay(50);
                }
            }
            finally
            {
                await StopAsync(service);
                stop.Cancel();
                far.Stop();
                await refuser;
            }
        }

        /// <summary>
        /// The node answers a line login with a reason code and its words: 01 for a wrong name or
        /// password, 05 for a login version it does not know. An old reader sees only a non-zero first byte.
        /// </summary>
        /// <param name="version">
        /// The fourth byte of the login mark.
        /// </param>
        /// <param name="password">
        /// The password sent.
        /// </param>
        /// <param name="code">
        /// The answer expected.
        /// </param>
        /// <param name="words">
        /// Part of the text expected after it.
        /// </param>
        /// <returns>
        /// The test.
        /// </returns>
        [Theory]
        [InlineData((byte)'1', "wrong", 0x01, "wrong user name or password")]
        [InlineData((byte)'9', Password, 0x05, "login version is not known")]
        public async Task ALineLoginIsAnsweredWithAReasonCodeAndItsWords(byte version, string password, byte code, string words)
        {
            using TestFolder root = new TestFolder();
            using CancellationTokenSource stop = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            XmsgNodeService service = NewService(root, 0, "in " + InMachine + " tls");
            try
            {
                await service.StartAsync(CancellationToken.None);
                int listenPort = await ListenerPortAsync(service);
                using XmsgStreamLine line = await DialNodeAsync("127.0.0.1", listenPort, root.NodePin, stop.Token);
                byte[] login = XmsgHdlcLogin.Encode(User, password);
                login[3] = version;
                await line.Stream.WriteAsync(login, stop.Token);
                await line.Stream.FlushAsync(stop.Token);

                Tuple<byte, string> answer = await XmsgHdlcLogin.ReadAnswerAsync(line.Stream, stop.Token);
                Assert.Equal(code, answer.Item1);
                Assert.Contains(words, answer.Item2, StringComparison.Ordinal);
            }
            finally
            {
                await StopAsync(service);
            }
        }

        private static int CountLog(XmsgNodeService service, string text)
        {
            List<TelemetryLogRecord> said = new List<TelemetryLogRecord>();
            service.Telemetry.CollectLog(0, said);
            int count = 0;
            for (int i = 0; i < said.Count; i++)
            {
                if (said[i].Message.Contains(text, StringComparison.Ordinal))
                {
                    count++;
                }
            }

            return count;
        }

        /// <summary>
        /// The node refuses a far end whose certificate is not the pinned one, and one that no authority it trusts has
        /// signed; the line is never opened and the log says why.
        /// </summary>
        /// <param name="pinned">
        /// True to pin another certificate's thumbprint; false to give no pin, so the operating system's check runs.
        /// </param>
        /// <returns>
        /// The test.
        /// </returns>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task AWrongCertificate_IsRefused(bool pinned)
        {
            using TestFolder root = new TestFolder();
            using X509Certificate2 farCertificate = MakeCertificate("far");
            using X509Certificate2 otherCertificate = MakeCertificate("other");
            using CancellationTokenSource stop = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            TcpListener outListener = ListenOnAnyPort();
            int outPort = PortOf(outListener);
            Task<XmsgStreamLine> farLine = AcceptTlsAsync(outListener, farCertificate, stop.Token);
            string security = pinned ? "tls:" + XmsgTls.Sha256Thumbprint(otherCertificate) : "tls";
            XmsgNodeService service = NewService(root, 0, "out " + OutMachine + " 127.0.0.1:" + outPort + " " + security);
            try
            {
                await service.StartAsync(CancellationToken.None);
                await WaitForLogAsync(service, "the far end's certificate is refused");

                // The far end gets nothing over the line: with TLS 1.3 its own handshake may finish before the node
                // checks the certificate, so it either fails there or then reads the end of the connection.
                XmsgStreamLine? far = null;
                try
                {
                    far = await farLine.WaitAsync(TimeSpan.FromSeconds(30));
                }
                catch (Exception ex) when (ex is System.Security.Authentication.AuthenticationException || ex is IOException)
                {
                }

                if (far != null)
                {
                    using (far)
                    {
                        byte[] one = new byte[1];
                        int got = 0;
                        try
                        {
                            got = await far.ReadAsync(one, 0, 1, stop.Token).WaitAsync(TimeSpan.FromSeconds(30));
                        }
                        catch (Exception ex) when (ex is System.Security.Authentication.AuthenticationException || ex is IOException)
                        {
                        }

                        Assert.Equal(0, got);
                    }
                }

                Assert.False(HasLog(service, "LAPB is up"));
            }
            finally
            {
                stop.Cancel();
                await StopAsync(service);
            }
        }

        /// <summary>
        /// A login that is sent is checked, also from 127.0.0.1: a wrong password is answered 01 and the line closed; the
        /// right one is answered 00 and the line comes up.
        /// </summary>
        /// <returns>
        /// The test.
        /// </returns>
        [Fact]
        public async Task ALogin_IsChecked()
        {
            using TestFolder root = new TestFolder();
            using CancellationTokenSource stop = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            XmsgNodeService service = NewService(root, 0, "in " + InMachine + " tls");
            try
            {
                await service.StartAsync(CancellationToken.None);
                int listenPort = await ListenerPortAsync(service);

                using (XmsgStreamLine wrong = await DialNodeAsync("127.0.0.1", listenPort, root.NodePin, stop.Token))
                {
                    Assert.False(await XmsgHdlcLogin.SendAsync(wrong.Stream, User, "wrong", stop.Token));
                }

                await WaitForLogAsync(service, "login as '" + User + "' refused: wrong user name or password; the line is closed");

                XmsgStreamLine right = await DialNodeAsync("127.0.0.1", listenPort, root.NodePin, stop.Token);
                Assert.True(await XmsgHdlcLogin.SendAsync(right.Stream, User, Password, stop.Token));
                Task station = RunStationAsync(right, InMachine, null, null, stop.Token);
                await WaitForLogAsync(service, "LAPB is up to " + InMachine);
                stop.Cancel();
                await station;
            }
            finally
            {
                await StopAsync(service);
            }
        }

        /// <summary>
        /// On a listener that takes other computers, a line from another address with no login is closed before LAPB;
        /// one that logs in comes up.
        /// </summary>
        /// <returns>
        /// The test.
        /// </returns>
        [Fact]
        public async Task ALineFromAnotherAddress_MustLogIn()
        {
            IPAddress own = OwnNetworkAddress();
            using TestFolder root = new TestFolder();
            using CancellationTokenSource stop = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            XmsgNodeService service = NewService(root, 0, "in " + InMachine + " tls", own.ToString());
            try
            {
                await service.StartAsync(CancellationToken.None);
                int listenPort = await ListenerPortAsync(service);

                // No login: the station's first byte is the HDLC flag (7E), and the node closes the line.
                XmsgStreamLine bare = await DialNodeAsync(own.ToString(), listenPort, root.NodePin, stop.Token);
                Task bareStation = RunStationAsync(bare, InMachine, null, null, stop.Token);
                await WaitForLogAsync(service, "did not log in before its first HDLC byte; the line is closed");
                await bareStation.WaitAsync(TimeSpan.FromSeconds(30));
                Assert.False(HasLog(service, "LAPB is up"));

                XmsgStreamLine right = await DialNodeAsync(own.ToString(), listenPort, root.NodePin, stop.Token);
                Assert.True(await XmsgHdlcLogin.SendAsync(right.Stream, User, Password, stop.Token));
                Task station = RunStationAsync(right, InMachine, null, null, stop.Token);
                await WaitForLogAsync(service, "LAPB is up to " + InMachine);
                stop.Cancel();
                await station;
            }
            finally
            {
                await StopAsync(service);
            }
        }

        /// <summary>
        /// A plain listener, or a plain program port, on an address other computers reach stops the node at start.
        /// </summary>
        /// <param name="links">
        /// The list of HDLC lines.
        /// </param>
        /// <param name="hdlcBind">
        /// The HDLC listener's address.
        /// </param>
        /// <param name="programBind">
        /// The program port's address.
        /// </param>
        /// <param name="said">
        /// Part of the reason in the log.
        /// </param>
        /// <returns>
        /// The test.
        /// </returns>
        [Theory]
        [InlineData("in 19999", "0.0.0.0", "127.0.0.1", "only with TLS: give every dial-in line 'tls'")]
        [InlineData("in 19999 plain", "10.0.0.5", "127.0.0.1", "only with TLS: give every dial-in line 'tls'")]
        [InlineData("in 19999 tls, in 19998", "127.0.0.1", "127.0.0.1", "must all be 'plain' or all 'tls'")]
        [InlineData("in 19999", "127.0.0.1", "0.0.0.0", "the program port may listen on 0.0.0.0 (reachable from other computers) only with TLS")]
        public async Task PlainOnAnotherAddress_StopsTheNode(string links, string hdlcBind, string programBind, string said)
        {
            using TestFolder root = new TestFolder();
            XmsgNodeServiceOptions options = NewOptions(root, 0, links, hdlcBind);
            options.PluginBindAddress = programBind;
            XmsgNodeService service = new XmsgNodeService(options, null, null);
            try
            {
                InvalidOperationException refused = await Assert.ThrowsAsync<InvalidOperationException>(() => service.StartAsync(CancellationToken.None));
                Assert.Contains(said, refused.Message, StringComparison.Ordinal);
                Assert.True(HasLog(service, "The node is not started."));
            }
            finally
            {
                await StopAsync(service);
            }
        }

        /// <summary>
        /// A program connects to the TLS program port from this computer's network address (so from "another computer")
        /// with the node's certificate pinned: with the right login it is answered; without a login, and with a wrong
        /// one, the Hello is refused.
        /// </summary>
        /// <returns>
        /// The test.
        /// </returns>
        [Fact]
        public async Task AProgramOverTlsFromAnotherAddress_MustLogIn()
        {
            IPAddress own = OwnNetworkAddress();
            using TestFolder root = new TestFolder();
            XmsgNodeServiceOptions options = NewOptions(root, 0, "in " + InMachine + " tls", "127.0.0.1");
            options.PluginBindAddress = own.ToString();
            options.PluginPort = 0;
            options.PluginTlsEnabled = true;
            XmsgNodeService service = new XmsgNodeService(options, null, null);
            try
            {
                await service.StartAsync(CancellationToken.None);
                await WaitForLogAsync(service, "Programs connect to https://");
                int programPort = await service.ProgramPortOpened.WaitAsync(TimeSpan.FromSeconds(30));
                string address = "https://" + own + ":" + programPort;

                using (GrpcChannel channel = PluginConnection.CreateChannel(address, root.NodePin))
                {
                    await using PluginConnection program = await PluginConnection.ConnectAsync(channel, "tls-probe", "1", null, User, Password);
                    Assert.Equal(NodeSystem, program.SystemNumber);
                }

                using (GrpcChannel channel = PluginConnection.CreateChannel(address, root.NodePin))
                {
                    InvalidOperationException missing = await Assert.ThrowsAsync<InvalidOperationException>(
                        () => PluginConnection.ConnectAsync(channel, "tls-probe", "1"));
                    Assert.Contains("must log in", missing.Message);
                }

                using (GrpcChannel channel = PluginConnection.CreateChannel(address, root.NodePin))
                {
                    InvalidOperationException wrong = await Assert.ThrowsAsync<InvalidOperationException>(
                        () => PluginConnection.ConnectAsync(channel, "tls-probe", "1", null, User, "wrong"));
                    Assert.Contains("Wrong user name or password", wrong.Message);
                }
            }
            finally
            {
                await StopAsync(service);
            }
        }

        /// <summary>
        /// xmsg-echo can reach a node on another computer: the address, pin and user come from
        /// its options, the password from the environment. A wrong password is told in words, with no stack trace.
        /// </summary>
        /// <returns>
        /// The test.
        /// </returns>
        [Fact]
        public async Task XmsgEcho_FromAnotherAddress_LogsInWithItsOptions_AndAWrongPasswordIsSaidPlainly()
        {
            IPAddress own = OwnNetworkAddress();
            using TestFolder root = new TestFolder();
            XmsgNodeServiceOptions options = NewOptions(root, 0, "in " + InMachine + " tls", "127.0.0.1");
            options.PluginBindAddress = own.ToString();
            options.PluginPort = 0;
            options.PluginTlsEnabled = true;
            XmsgNodeService service = new XmsgNodeService(options, null, null);
            try
            {
                await service.StartAsync(CancellationToken.None);
                await WaitForLogAsync(service, "Programs connect to https://");
                int programPort = await service.ProgramPortOpened.WaitAsync(TimeSpan.FromSeconds(30));
                string address = "https://" + own + ":" + programPort;
                string noFile = Path.Combine(root.Path, "no-such-settings.json");
                string[] args = new[] { "ping", "--count", "1", "--config", noFile, "--node", address, "--pin", root.NodePin, "--login", User };

                StringWriter wrongOut = new StringWriter();
                StringWriter wrongErr = new StringWriter();
                int wrong = await RetroIO.Tools.XmsgEcho.Program.RunAsync(args, wrongOut, wrongErr, "wrong");
                Assert.Equal(1, wrong);
                Assert.Contains("Wrong user name or password", wrongErr.ToString());
                Assert.DoesNotContain("   at ", wrongErr.ToString());

                StringWriter rightOut = new StringWriter();
                StringWriter rightErr = new StringWriter();
                await RetroIO.Tools.XmsgEcho.Program.RunAsync(args, rightOut, rightErr, Password);
                Assert.DoesNotContain("refused", rightErr.ToString());
                Assert.Contains("XPING", rightOut.ToString());
            }
            finally
            {
                await StopAsync(service);
            }
        }

        /// <summary>
        /// The TLS program port refuses a program that pins another certificate.
        /// </summary>
        /// <returns>
        /// The test.
        /// </returns>
        [Fact]
        public async Task AProgramPinningAnotherCertificate_IsRefused()
        {
            using TestFolder root = new TestFolder();
            using X509Certificate2 other = MakeCertificate("other");
            XmsgNodeServiceOptions options = NewOptions(root, 0, "in " + InMachine + " tls", "127.0.0.1");
            options.PluginPort = 0;
            options.PluginTlsEnabled = true;
            XmsgNodeService service = new XmsgNodeService(options, null, null);
            try
            {
                await service.StartAsync(CancellationToken.None);
                await WaitForLogAsync(service, "Programs connect to https://");
                int programPort = await service.ProgramPortOpened.WaitAsync(TimeSpan.FromSeconds(30));
                using GrpcChannel channel = PluginConnection.CreateChannel("https://127.0.0.1:" + programPort, XmsgTls.Sha256Thumbprint(other));
                await Assert.ThrowsAsync<Grpc.Core.RpcException>(() => PluginConnection.ConnectAsync(channel, "tls-probe", "1"));
            }
            finally
            {
                await StopAsync(service);
            }
        }

        /// <summary>
        /// The node started, stopped and started again with TLS on the program port: each stop closes the certificate
        /// its start loaded, and each start gives its own program port signal, so a caller of the second run does not
        /// get the first run's port.
        /// </summary>
        /// <returns>
        /// The test.
        /// </returns>
        [Fact]
        public async Task StartStopStart_ClosesTheCertificate_AndGivesEachRunItsOwnPortSignal()
        {
            using TestFolder root = new TestFolder();
            XmsgNodeServiceOptions options = NewOptions(root, 0, "in " + InMachine + " tls", "127.0.0.1");
            options.PluginTlsEnabled = true;
            using XmsgNodeService service = new XmsgNodeService(options, null, null);
            Task<int> firstSignal = service.ProgramPortOpened;
            for (int run = 0; run < 2; run++)
            {
                await service.StartAsync(CancellationToken.None);
                Task<int> signal = service.ProgramPortOpened;
                Assert.True(signal.IsCompletedSuccessfully, "the program port is open when the start returns");
                if (run == 1)
                {
                    Assert.NotSame(firstSignal, signal);
                }

                X509Certificate2 certificate = service.TlsCertificate!;
                Assert.NotNull(certificate);
                await service.StopAsync(CancellationToken.None);

                Assert.Equal(IntPtr.Zero, certificate.Handle);
                Assert.Null(service.TlsCertificate);
                Assert.Equal(RetroIO.Telemetry.RetroModuleState.Stopped, service.State);
                using TcpListener probe = new TcpListener(IPAddress.Loopback, await signal);
                probe.Start();
                probe.Stop();
            }
        }

        /// <summary>
        /// A start whose program port is held by another program throws with the reason and leaves the node Failed; once
        /// the port is free the same node starts.
        /// </summary>
        /// <returns>
        /// The test.
        /// </returns>
        [Fact]
        public async Task AFailedStart_Throws_AndTheNextStartWorks()
        {
            using TestFolder root = new TestFolder();
            TcpListener held = ListenOnAnyPort();
            int port = PortOf(held);
            XmsgNodeServiceOptions options = NewOptions(root, 0, "in " + InMachine, "127.0.0.1");
            options.PluginPort = port;
            using XmsgNodeService service = new XmsgNodeService(options, null, null);
            try
            {
                InvalidOperationException refused = await Assert.ThrowsAsync<InvalidOperationException>(() => service.StartAsync(CancellationToken.None));
                Assert.Contains("port for programs", refused.Message, StringComparison.Ordinal);
                Assert.Equal(RetroIO.Telemetry.RetroModuleState.Failed, service.State);

                held.Stop();
                await service.StartAsync(CancellationToken.None);
                Assert.Equal(port, await service.ProgramPortOpened.WaitAsync(TimeSpan.FromSeconds(10)));
                Assert.Equal(RetroIO.Telemetry.RetroModuleState.Running, service.State);
            }
            finally
            {
                held.Stop();
                await service.StopAsync(CancellationToken.None);
            }
        }
        private static XmsgNodeService NewService(TestFolder root, int listenPort, string links, string hdlcBind = "127.0.0.1")
        {
            return new XmsgNodeService(NewOptions(root, listenPort, links, hdlcBind), null, null);
        }

        private static XmsgNodeServiceOptions NewOptions(TestFolder root, int listenPort, string links, string hdlcBind)
        {
            return new XmsgNodeServiceOptions
                {
                    SystemNumber = NodeSystem,
                    PeerSystemNumber = InMachine,
                    EthernetEnabled = false,
                    HdlcLinks = links,
                    HdlcPort = listenPort,
                    HdlcBindAddress = hdlcBind,
                    HdlcIdleSeconds = 30,
                    PluginPort = 0,
                    StateDirectory = Path.Combine(root.Path, "node"),
                    TlsCertificatePath = root.NodeCertificateFile,
                    TlsCertificatePassword = TestFolder.CertificatePassword,
                    ConsoleLogin = CheckLogin,
                };
        }

        private static bool CheckLogin(string user, string password)
        {
            return user == User && password == Password;
        }

        /// <summary>
        /// Makes a self-signed certificate with its private key, in memory.
        /// </summary>
        private static X509Certificate2 MakeCertificate(string name)
        {
            // Through PKCS#12 so the key is one the TLS layer can use for a server (an in-memory key is not, on Windows).
            return X509CertificateLoader.LoadPkcs12(MakePfx(name, null), null);
        }

        /// <summary>
        /// Makes a self-signed certificate with its private key, as the bytes of a .pfx file.
        /// </summary>
        private static byte[] MakePfx(string name, string? password)
        {
            using RSA key = RSA.Create(2048);
            CertificateRequest request = new CertificateRequest("CN=" + name, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using X509Certificate2 made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
            return made.Export(X509ContentType.Pkcs12, password);
        }

        /// <summary>
        /// Gives the port the node's HDLC listener got. The node is given port 0 and the system picks a free port when
        /// the listener binds it; a port taken as free beforehand could be taken by another test process before the bind.
        /// </summary>
        private static Task<int> ListenerPortAsync(XmsgNodeService service)
        {
            return service.HdlcListenerPortOpened.WaitAsync(TimeSpan.FromSeconds(30));
        }

        /// <summary>
        /// Starts a listener on 127.0.0.1 on a port the system picks; the port is known and held from here on.
        /// </summary>
        private static TcpListener ListenOnAnyPort()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            return listener;
        }

        private static int PortOf(TcpListener listener)
        {
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }

        private static async Task<XmsgStreamLine> AcceptTlsAsync(TcpListener listener, X509Certificate2 certificate, CancellationToken token)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(token);
            }
            finally
            {
                listener.Stop();
            }

            SslStream tls = new SslStream(client.GetStream(), false);
            try
            {
                await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = certificate }, token);
            }
            catch
            {
                tls.Dispose();
                client.Dispose();
                throw;
            }

            return new XmsgStreamLine(tls, client);
        }

        private static async Task<XmsgStreamLine> DialNodeAsync(string host, int port, string pin, CancellationToken token)
        {
            DateTime giveUp = DateTime.UtcNow.AddSeconds(10);
            while (true)
            {
                try
                {
                    return await XmsgTls.DialAsync(host, port, pin, token);
                }
                catch (SocketException) when (DateTime.UtcNow < giveUp)
                {
                    await Task.Delay(50, token);
                }
            }
        }

        /// <summary>
        /// A bare LAPB station of a machine on a line: brings LAPB up, sends one datagram once up when given one, and
        /// hands the first datagram addressed to it to <paramref name="arrived"/>.
        /// </summary>
        private static async Task RunStationAsync(IByteDuplex line, ushort system, byte[]? send, TaskCompletionSource<byte[]>? arrived, CancellationToken token)
        {
            try
            {
                LapbLayer lapb = new LapbLayer(system);
                using LapbLayerAdapter adapter = new LapbLayerAdapter("station " + system, line, lapb);
                bool sent = send == null;
                adapter.LoopTick += delegate
                {
                    if (!sent && lapb.IsUp)
                    {
                        sent = adapter.SendData(send);
                    }
                };
                adapter.PayloadReceived += delegate (ILink link, byte[] payload, int length)
                {
                    if (arrived != null && length >= SintranDatagramRelay.HeaderSize
                        && SintranDatagramRelay.GetDestinationNode(payload.AsSpan(0, length)) == system)
                    {
                        arrived.TrySetResult(payload.AsSpan(0, length).ToArray());
                    }
                };
                adapter.Initiate();
                try
                {
                    await adapter.RunAsync(token, TimeSpan.FromMilliseconds(20));
                }
                catch (OperationCanceledException)
                {
                }
                catch (IOException)
                {
                    // The node closed the line.
                }
            }
            finally
            {
                (line as IDisposable)?.Dispose();
            }
        }

        private static byte[] Datagram(ushort destination, ushort source)
        {
            byte[] datagram = new byte[SintranDatagramRelay.HeaderSize + 4];
            datagram[0] = SintranDatagramRelay.VersionProtocolValue;
            datagram[1] = SintranDatagramRelay.InitialHopCount;
            datagram[4] = (byte)(destination >> 8);
            datagram[5] = (byte)destination;
            datagram[6] = (byte)(source >> 8);
            datagram[7] = (byte)source;
            datagram[9] = 0x10;
            datagram[SintranDatagramRelay.HeaderSize] = 0xDE;
            datagram[SintranDatagramRelay.HeaderSize + 3] = 0xEF;
            SintranDatagramRelay.WriteChecksum(datagram);
            return datagram;
        }

        /// <summary>
        /// Finds this computer's own IPv4 address on a network that is up, other than loopback and the 169.254 range.
        /// </summary>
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

        private static async Task WaitForLogAsync(XmsgNodeService service, string text)
        {
            DateTime giveUp = DateTime.UtcNow.AddSeconds(30);
            while (!HasLog(service, text))
            {
                Assert.True(DateTime.UtcNow < giveUp, "the node never logged: " + text);
                await Task.Delay(20);
            }
        }

        private static bool HasLog(XmsgNodeService service, string text)
        {
            List<TelemetryLogRecord> said = new List<TelemetryLogRecord>();
            service.Telemetry.CollectLog(0, said);
            for (int i = 0; i < said.Count; i++)
            {
                if (said[i].Message.Contains(text, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        private async Task StopAsync(XmsgNodeService service)
        {
            await service.StopAsync(CancellationToken.None);
            List<TelemetryLogRecord> nodeLog = new List<TelemetryLogRecord>();
            service.Telemetry.CollectLog(0, nodeLog);
            for (int i = 0; i < nodeLog.Count; i++)
            {
                _output.WriteLine("[node] " + nodeLog[i].Message);
            }

            service.Dispose();
        }

        private static int FreePort()
        {
            TcpListener probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            return port;
        }

        /// <summary>
        /// The test's own temporary folder, with the node's certificate in it; deleted with everything in it.
        /// </summary>
        private sealed class TestFolder : IDisposable
        {
            public const string CertificatePassword = "test-only";

            public TestFolder()
            {
                Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "xmsg-node-tls-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(Path);
                NodeCertificateFile = System.IO.Path.Combine(Path, "node.pfx");
                byte[] pfx = MakePfx("node", CertificatePassword);
                File.WriteAllBytes(NodeCertificateFile, pfx);
                using X509Certificate2 node = X509CertificateLoader.LoadPkcs12(pfx, CertificatePassword);
                NodePin = XmsgTls.Sha256Thumbprint(node);
            }

            public string Path { get; }

            public string NodeCertificateFile { get; }

            public string NodePin { get; }

            public void Dispose()
            {
                Directory.Delete(Path, true);
            }
        }
    }
}
