//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;

using RetroIO.Protocols.Xmsg.Hub;
using RetroIO.Protocols.Xmsg.Hub.Server;

using Xunit;

namespace RetroIO.Protocols.Xmsg.Hub.Tests
{
    /// <summary>
    /// The hub's TLS port and the login before joining it (RetroServer plan Phase F): a member on the TLS port hears and
    /// is heard by members on the plain port, a login that is sent is always checked, a member from another computer must
    /// log in, an uplink to a far hub can run TLS with a pinned certificate and a login, and the hosted service refuses to
    /// start a TLS port it cannot run safely.
    /// </summary>
    public sealed class HubTlsTests
    {
        /// <summary>
        /// The only user the test login check takes.
        /// </summary>
        private const string User = "hubuser";

        /// <summary>
        /// That user's password. A test value, made up for these tests only.
        /// </summary>
        private const string Password = "test-only-password";

        /// <summary>
        /// Handshake magic 'R' 'E' 'T' 'H'.
        /// </summary>
        private static readonly byte[] Magic = { 0x52, 0x45, 0x54, 0x48 };

        /// <summary>
        /// The login bytes are "XLG1", the user's length and name, the password's length and password: the same bytes the
        /// XMSG node reads on a TLS HDLC line.
        /// </summary>
        [Fact]
        public void TheLoginBytes_AreXlg1_LengthAndName_LengthAndPassword()
        {
            byte[] bytes = HubLogin.Encode("ab", "xyz");
            byte[] expected = { 0x58, 0x4C, 0x47, 0x31, 2, (byte)'a', (byte)'b', 3, (byte)'x', (byte)'y', (byte)'z' };
            Assert.Equal(expected, bytes);
        }

        /// <summary>
        /// The uplink setting takes host:port, host:port tls and host:port tls:PIN, and refuses anything else.
        /// </summary>
        /// <param name="text">
        /// The setting.
        /// </param>
        /// <param name="ok">
        /// Whether it is taken.
        /// </param>
        /// <param name="tls">
        /// Whether it runs TLS.
        /// </param>
        /// <param name="pinned">
        /// Whether it carries a pin.
        /// </param>
        [Theory]
        [InlineData("hub.example:5010", true, false, false)]
        [InlineData("hub.example:5010 plain", true, false, false)]
        [InlineData("hub.example:5012 tls", true, true, false)]
        [InlineData("hub.example:5012 tls:00112233445566778899AABBCCDDEEFF00112233445566778899aabbccddeeff", true, true, true)]
        [InlineData("hub.example:5012 tls:1234", false, false, false)]
        [InlineData("hub.example:5012 ssh", false, false, false)]
        [InlineData("hub.example", false, false, false)]
        [InlineData("hub.example:0", false, false, false)]
        public void TheUplinkSetting_IsRead(string text, bool ok, bool tls, bool pinned)
        {
            bool taken = HubUplink.TryParse(text, out HubUplink? uplink, out string error);
            Assert.Equal(ok, taken);
            if (!ok)
            {
                Assert.Null(uplink);
                Assert.NotEqual(string.Empty, error);
                return;
            }

            Assert.NotNull(uplink);
            Assert.Equal("hub.example", uplink!.Host);
            Assert.Equal(tls, uplink.Tls);
            Assert.Equal(pinned, uplink.Pin != null);
        }

        /// <summary>
        /// A member on the TLS port, from this computer and without a login, joins the same segment as a member on the
        /// plain port: a frame from each reaches the other.
        /// </summary>
        [Fact]
        public void ATlsMemberFromThisComputer_NeedsNoLogin_AndSharesTheSegmentWithThePlainPort()
        {
            using X509Certificate2 certificate = MakeCertificate("hub");
            HubServer hub = new HubServer(IPAddress.Loopback, 0);
            hub.EnableTls(IPAddress.Loopback, 0, certificate, CheckLogin);
            hub.Start();
            try
            {
                Assert.NotEqual(0, hub.TlsPort);
                using TlsMember secure = TlsMember.Join("127.0.0.1", hub.TlsPort, HubTls.Sha256Thumbprint(certificate), null, null);
                using TlsMember plain = TlsMember.JoinPlain(hub.Port);
                WaitUntil(() => hub.MemberCount == 2, "both members joined");

                plain.Send(new byte[] { 1, 2, 3 });
                Assert.Equal(new byte[] { 1, 2, 3 }, secure.Receive(5000));

                secure.Send(new byte[] { 4, 5 });
                Assert.Equal(new byte[] { 4, 5 }, plain.Receive(5000));
            }
            finally
            {
                hub.Stop();
            }
        }

        /// <summary>
        /// A login that is sent is checked, also from this computer: a wrong password is answered 01 and the member never
        /// joins; the right one is answered 00 and the member joins.
        /// </summary>
        [Fact]
        public void ALoginThatIsSent_IsChecked_AlsoFromThisComputer()
        {
            using X509Certificate2 certificate = MakeCertificate("hub");
            ConcurrentQueue<string> log = new ConcurrentQueue<string>();
            HubServer hub = new HubServer(IPAddress.Loopback, 0);
            hub.Log += log.Enqueue;
            hub.EnableTls(IPAddress.Loopback, 0, certificate, CheckLogin);
            hub.Start();
            try
            {
                string pin = HubTls.Sha256Thumbprint(certificate);
                Assert.Throws<IOException>(() => TlsMember.Join("127.0.0.1", hub.TlsPort, pin, User, "wrong"));
                WaitUntil(() => HasLine(log, "login as 'hubuser' refused"), "the hub logged the refused login");
                Assert.Equal(0, hub.MemberCount);

                using TlsMember member = TlsMember.Join("127.0.0.1", hub.TlsPort, pin, User, Password);
                WaitUntil(() => hub.MemberCount == 1, "the member that logged in joined");
                Assert.True(HasLine(log, "logged in as 'hubuser'"));
            }
            finally
            {
                hub.Stop();
            }
        }

        /// <summary>
        /// C7 (Ronny, 2026-12-12): the hub answers a login with a reason code and words, so the caller can tell a wrong
        /// password from a hub with no login set up and from a login version it does not know. Old callers read one byte
        /// and treat every non-zero byte as refused, so the code and its text come after the same first byte.
        /// </summary>
        /// <param name="setUp">
        /// False for a hub that has no login check at all.
        /// </param>
        /// <param name="version">
        /// The fourth byte of the login mark: '1' is the version the hub knows.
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
        [Theory]
        [InlineData(true, (byte)'1', "wrong", 0x01, "wrong user name or password")]
        [InlineData(false, (byte)'1', Password, 0x02, "no login is set up")]
        [InlineData(true, (byte)'9', Password, 0x05, "login version is not known")]
        public void ALoginIsAnsweredWithAReasonCodeAndItsWords(bool setUp, byte version, string password, byte code, string words)
        {
            using X509Certificate2 certificate = MakeCertificate("hub");
            HubServer hub = new HubServer(IPAddress.Loopback, 0);
            hub.EnableTls(IPAddress.Loopback, 0, certificate, setUp ? CheckLogin : null);
            hub.Start();
            try
            {
                using TcpClient client = new TcpClient();
                client.Connect(IPAddress.Loopback, hub.TlsPort);
                using SslStream tls = new SslStream(client.GetStream(), false, (object sender, X509Certificate? c, X509Chain? chain, SslPolicyErrors errors) => true);
                tls.AuthenticateAsClient("hub");
                client.ReceiveTimeout = 10000;
                byte[] login = HubLogin.Encode(User, password);
                login[3] = version;
                tls.Write(login, 0, login.Length);
                tls.Flush();

                string reason;
                byte answer = HubLogin.ReadAnswer(tls, out reason);
                Assert.Equal(code, answer);
                Assert.Contains(words, reason, StringComparison.Ordinal);
            }
            finally
            {
                hub.Stop();
            }
        }

        /// <summary>
        /// C6: with a check that gives the answer code itself, a good password without the Ethernet hub right is
        /// answered 04, "not allowed", not "wrong password".
        /// </summary>
        [Fact]
        public void AnAnswerCheck_CanSayNotAllowed()
        {
            using X509Certificate2 certificate = MakeCertificate("hub");
            HubServer hub = new HubServer(IPAddress.Loopback, 0);
            hub.LoginAnswerCheck = (string u, string p) => HubLogin.NotAllowed;
            hub.EnableTls(IPAddress.Loopback, 0, certificate, null);
            hub.Start();
            try
            {
                using TcpClient client = new TcpClient();
                client.Connect(IPAddress.Loopback, hub.TlsPort);
                using SslStream tls = new SslStream(client.GetStream(), false, (object sender, X509Certificate? c, X509Chain? chain, SslPolicyErrors errors) => true);
                tls.AuthenticateAsClient("hub");
                client.ReceiveTimeout = 10000;
                byte[] login = HubLogin.Encode(User, Password);
                tls.Write(login, 0, login.Length);
                tls.Flush();

                string reason;
                Assert.Equal(HubLogin.NotAllowed, HubLogin.ReadAnswer(tls, out reason));
                Assert.Contains("not allowed", reason, StringComparison.OrdinalIgnoreCase);
            }
            finally
            {
                hub.Stop();
            }
        }

        /// <summary>
        /// On a TLS port that other computers reach, a member from another address (this computer's own network address,
        /// which is not loopback) with no login is closed before its hello; one that logs in joins.
        /// </summary>
        [Fact]
        public void AMemberFromAnotherAddress_MustLogIn()
        {
            IPAddress own = OwnNetworkAddress();
            using X509Certificate2 certificate = MakeCertificate("hub");
            ConcurrentQueue<string> log = new ConcurrentQueue<string>();
            HubServer hub = new HubServer(IPAddress.Loopback, 0);
            hub.Log += log.Enqueue;
            hub.EnableTls(own, 0, certificate, CheckLogin);
            hub.Start();
            try
            {
                string pin = HubTls.Sha256Thumbprint(certificate);
                Assert.Throws<IOException>(() => TlsMember.Join(own.ToString(), hub.TlsPort, pin, null, null));
                WaitUntil(() => HasLine(log, "did not log in before its hello"), "the hub logged the member with no login");
                Assert.Equal(0, hub.MemberCount);

                using TlsMember member = TlsMember.Join(own.ToString(), hub.TlsPort, pin, User, Password);
                WaitUntil(() => hub.MemberCount == 1, "the member that logged in joined");
            }
            finally
            {
                hub.Stop();
            }
        }

        /// <summary>
        /// A hub joins a far hub's TLS port as its uplink, from another address, with the far certificate pinned and a
        /// login: a frame from a machine on one hub reaches a machine on the other.
        /// </summary>
        [Fact]
        public void AnUplinkOverTls_WithAPinAndALogin_CarriesFrames()
        {
            IPAddress own = OwnNetworkAddress();
            using X509Certificate2 certificate = MakeCertificate("far-hub");
            HubServer far = new HubServer(IPAddress.Loopback, 0);
            far.EnableTls(own, 0, certificate, CheckLogin);
            far.Start();
            HubServer? near = null;
            try
            {
                near = new HubServer(IPAddress.Loopback, 0, own.ToString(), far.TlsPort);
                near.UseTlsOnUplink(HubTls.Sha256Thumbprint(certificate), User, Password);
                near.Start();

                using TlsMember onFar = TlsMember.JoinPlain(far.Port);
                using TlsMember onNear = TlsMember.JoinPlain(near.Port);
                WaitUntil(() => far.MemberCount == 2 && near.MemberCount == 2, "both machines and the uplink joined");

                onNear.Send(new byte[] { 9, 8, 7 });
                Assert.Equal(new byte[] { 9, 8, 7 }, onFar.Receive(5000));
                onFar.Send(new byte[] { 6 });
                Assert.Equal(new byte[] { 6 }, onNear.Receive(5000));
            }
            finally
            {
                near?.Stop();
                far.Stop();
            }
        }

        /// <summary>
        /// An uplink that pins another certificate never joins the far hub, and says why.
        /// </summary>
        /// <summary>
        /// C7 (Ronny, 2026-12-12): with the far hub down, the uplink used to retry every 2 s and log nothing. Now the
        /// first failure is logged once with the address and the reason, and the same reason is not logged again on every
        /// try.
        /// </summary>
        [Fact]
        public void AnUplinkToAHubThatIsDown_IsLoggedOnceWithTheReason()
        {
            TcpListener probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();

            ConcurrentQueue<string> log = new ConcurrentQueue<string>();
            HubServer near = new HubServer(IPAddress.Loopback, 0, "127.0.0.1", port);
            near.Log += log.Enqueue;
            near.Start();
            try
            {
                WaitUntil(() => near.UplinkAttempts >= 3, "the uplink tried three times");
                int lines = 0;
                string[] all = log.ToArray();
                for (int i = 0; i < all.Length; i++)
                {
                    if (all[i].Contains("cannot reach the far hub at 127.0.0.1:" + port, StringComparison.Ordinal))
                    {
                        lines++;
                    }
                }

                Assert.Equal(1, lines);
            }
            finally
            {
                near.Stop();
            }
        }

        [Fact]
        public void AnUplinkPinningAnotherCertificate_NeverJoins()
        {
            using X509Certificate2 certificate = MakeCertificate("far-hub");
            using X509Certificate2 other = MakeCertificate("other");
            HubServer far = new HubServer(IPAddress.Loopback, 0);
            far.EnableTls(IPAddress.Loopback, 0, certificate, CheckLogin);
            far.Start();
            ConcurrentQueue<string> log = new ConcurrentQueue<string>();
            HubServer near = new HubServer(IPAddress.Loopback, 0, "127.0.0.1", far.TlsPort);
            near.Log += log.Enqueue;
            near.UseTlsOnUplink(HubTls.Sha256Thumbprint(other), null, null);
            near.Start();
            try
            {
                WaitUntil(() => HasLine(log, "uplink failed in TLS or the login"), "the near hub logged the refused certificate");
                Assert.Equal(0, far.MemberCount);
                Assert.Equal(0, near.MemberCount);
            }
            finally
            {
                near.Stop();
                far.Stop();
            }
        }

        /// <summary>
        /// The TLS port is off by default, and its default port is 5012; a hub started with the default settings has no
        /// TLS end point.
        /// </summary>
        /// <returns>
        /// The test.
        /// </returns>
        [Fact]
        public async Task TheTlsPort_IsOffByDefault()
        {
            XmsgHubOptions defaults = new XmsgHubOptions();
            Assert.False(defaults.TlsEnabled);
            Assert.Equal(5012, defaults.TlsPort);
            Assert.Equal("127.0.0.1", defaults.TlsBindAddress);

            XmsgHubService service = new XmsgHubService(new XmsgHubOptions { Port = 0, BindAddress = "127.0.0.1" });
            await service.StartAsync(CancellationToken.None);
            try
            {
                using CancellationTokenSource wait = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await service.WaitUntilListeningAsync(wait.Token);
                Assert.Equal(XmsgHubState.Running, service.State);
                Assert.Null(service.TlsEndPoint);
            }
            finally
            {
                await service.StopAsync(CancellationToken.None);
                service.Dispose();
            }
        }

        /// <summary>
        /// The hosted hub runs the TLS port with a certificate from a .pfx file and says where it listens.
        /// </summary>
        /// <returns>
        /// The test.
        /// </returns>
        [Fact]
        public async Task TheHostedHub_RunsTheTlsPort()
        {
            using TestFolder folder = new TestFolder();
            XmsgHubService service = new XmsgHubService(new XmsgHubOptions
            {
                Port = 0,
                BindAddress = "127.0.0.1",
                TlsEnabled = true,
                TlsPort = 0,
                TlsCertificatePath = folder.CertificateFile,
                TlsCertificatePassword = TestFolder.CertificatePassword,
            });
            await service.StartAsync(CancellationToken.None);
            try
            {
                using CancellationTokenSource wait = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await service.WaitUntilListeningAsync(wait.Token);
                Assert.NotNull(service.TlsEndPoint);
                using TlsMember member = TlsMember.Join("127.0.0.1", service.TlsEndPoint!.Port, folder.Pin, null, null);
                WaitUntil(() => service.Hub != null && service.Hub.MemberCount == 1, "the TLS member joined the hosted hub");
            }
            finally
            {
                await service.StopAsync(CancellationToken.None);
                service.Dispose();
            }
        }

        /// <summary>
        /// The hosted hub can be started, stopped and started again with the TLS port on. Each stop closes the TLS
        /// certificate its start loaded (HubServer does not close it) and lets both ports go; the next start loads the
        /// certificate again and listens.
        /// </summary>
        /// <returns>
        /// The test.
        /// </returns>
        [Fact]
        public async Task TheHostedHub_StartStopStart_ClosesTheCertificateAtEachStop()
        {
            using TestFolder folder = new TestFolder();
            XmsgHubOptions options = new XmsgHubOptions
            {
                Port = 0,
                BindAddress = "127.0.0.1",
                TlsEnabled = true,
                TlsPort = 0,
                TlsCertificatePath = folder.CertificateFile,
                TlsCertificatePassword = TestFolder.CertificatePassword,
            };
            using XmsgHubService service = new XmsgHubService(options);
            using CancellationTokenSource wait = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            for (int run = 0; run < 2; run++)
            {
                await service.StartAsync(CancellationToken.None);
                await service.WaitUntilListeningAsync(wait.Token);
                X509Certificate2 certificate = service.Hub!.TlsCertificate!;
                int port = service.LocalEndPoint!.Port;
                int tlsPort = service.TlsEndPoint!.Port;
                Assert.Equal(RetroIO.Telemetry.RetroModuleState.Running, ((RetroIO.Telemetry.IRetroModule)service).State);

                await service.StopAsync(CancellationToken.None);

                Assert.Equal(IntPtr.Zero, certificate.Handle);
                Assert.Equal(XmsgHubState.Stopped, service.State);
                Assert.True(CanBind(port), "the hub's port is let go");
                Assert.True(CanBind(tlsPort), "the TLS port is let go");
            }
        }

        private static bool CanBind(int port)
        {
            TcpListener probe = new TcpListener(IPAddress.Loopback, port);
            try
            {
                probe.Start();
                return true;
            }
            catch (SocketException)
            {
                return false;
            }
            finally
            {
                probe.Stop();
            }
        }

        /// <summary>
        /// The hosted hub does not start a TLS port it cannot run safely: with no certificate, or on an address other
        /// computers reach with no users to check a login against. It reports Failed with the reason.
        /// </summary>
        /// <param name="bindAddress">
        /// The TLS port's address.
        /// </param>
        /// <param name="withCertificate">
        /// Whether a certificate is set.
        /// </param>
        /// <param name="said">
        /// Part of the reason.
        /// </param>
        /// <returns>
        /// The test.
        /// </returns>
        [Theory]
        [InlineData("127.0.0.1", false, "no certificate is set")]
        [InlineData("0.0.0.0", true, "needs RetroServer's users")]
        public async Task ATlsPortThatCannotRunSafely_StopsTheHub(string bindAddress, bool withCertificate, string said)
        {
            using TestFolder folder = new TestFolder();
            XmsgHubService service = new XmsgHubService(new XmsgHubOptions
            {
                Port = 0,
                BindAddress = "127.0.0.1",
                TlsEnabled = true,
                TlsPort = 0,
                TlsBindAddress = bindAddress,
                TlsCertificatePath = withCertificate ? folder.CertificateFile : null,
                TlsCertificatePassword = TestFolder.CertificatePassword,
            });

            // A failed start throws since the common module structure (2026-12-26); RetroServer's switch catches it.
            InvalidOperationException thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => service.StartAsync(CancellationToken.None));
            try
            {
                using CancellationTokenSource wait = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await Assert.ThrowsAnyAsync<Exception>(() => service.WaitUntilListeningAsync(wait.Token));
                Assert.Equal(XmsgHubState.Failed, service.State);
                Assert.Contains(said, service.FailureReason, StringComparison.Ordinal);
                Assert.Contains(said, thrown.Message, StringComparison.Ordinal);
                Assert.Equal(RetroIO.Telemetry.RetroModuleState.Failed, ((RetroIO.Telemetry.IRetroModule)service).State);
            }
            finally
            {
                await service.StopAsync(CancellationToken.None);
                service.Dispose();
            }
        }

        private static bool CheckLogin(string user, string password)
        {
            return user == User && password == Password;
        }

        private static bool HasLine(ConcurrentQueue<string> log, string text)
        {
            string[] lines = log.ToArray();
            for (int i = 0; i < lines.Length; i++)
            {
                if (lines[i].Contains(text, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Waits for a condition to come true, checking every 20 ms, and fails the test after 15 seconds.
        /// </summary>
        private static void WaitUntil(Func<bool> condition, string what)
        {
            DateTime giveUp = DateTime.UtcNow.AddSeconds(15);
            while (!condition())
            {
                Assert.True(DateTime.UtcNow < giveUp, "timed out waiting until: " + what);
                Thread.Sleep(20);
            }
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

            Assert.Fail("This computer has no network address other than loopback, so a member from another address cannot be made.");
            return IPAddress.None;
        }

        /// <summary>
        /// A member of the hub, on the TLS port or the plain port, joining the way a machine does.
        /// </summary>
        private sealed class TlsMember : IDisposable
        {
            private readonly TcpClient _client;
            private readonly Stream _stream;

            private TlsMember(TcpClient client, Stream stream)
            {
                _client = client;
                _stream = stream;
            }

            /// <summary>
            /// Joins on the TLS port: TLS with the hub's certificate pinned, the login when a user is given, then the hello.
            /// </summary>
            /// <exception cref="IOException">
            /// Thrown when the hub refuses the login or closes the connection before its hello.
            /// </exception>
            public static TlsMember Join(string host, int port, string pin, string? user, string? password)
            {
                TcpClient client = new TcpClient();
                try
                {
                    client.Connect(host, port);
                    client.NoDelay = true;
                    client.ReceiveTimeout = 10000;
                    SslStream tls = new SslStream(
                        client.GetStream(),
                        false,
                        delegate (object sender, X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors)
                        {
                            return HubTls.CheckServer(certificate, errors, pin);
                        });
                    tls.AuthenticateAsClient("hub");
                    if (user != null && !HubLogin.Send(tls, user, password ?? string.Empty))
                    {
                        throw new IOException("the hub refused the login");
                    }

                    Hello(tls);
                    return new TlsMember(client, tls);
                }
                catch
                {
                    client.Dispose();
                    throw;
                }
            }

            /// <summary>
            /// Joins on the plain port, exactly as a machine always has.
            /// </summary>
            public static TlsMember JoinPlain(int port)
            {
                TcpClient client = new TcpClient();
                client.Connect("127.0.0.1", port);
                client.NoDelay = true;
                client.ReceiveTimeout = 10000;
                NetworkStream stream = client.GetStream();
                Hello(stream);
                return new TlsMember(client, stream);
            }

            /// <summary>
            /// Sends one frame with the length prefix.
            /// </summary>
            public void Send(byte[] payload)
            {
                byte[] buffer = new byte[2 + payload.Length];
                buffer[0] = (byte)(payload.Length >> 8);
                buffer[1] = (byte)(payload.Length & 0xFF);
                Buffer.BlockCopy(payload, 0, buffer, 2, payload.Length);
                _stream.Write(buffer, 0, buffer.Length);
                _stream.Flush();
            }

            /// <summary>
            /// Reads one frame, or returns null when nothing arrives in time.
            /// </summary>
            public byte[]? Receive(int timeoutMs)
            {
                _client.ReceiveTimeout = timeoutMs;
                byte[] prefix = new byte[2];
                if (!TryRead(_stream, prefix))
                {
                    return null;
                }

                byte[] body = new byte[(prefix[0] << 8) | prefix[1]];
                return TryRead(_stream, body) ? body : null;
            }

            /// <inheritdoc />
            public void Dispose()
            {
                try { _stream.Dispose(); } catch (Exception) { }
                try { _client.Dispose(); } catch (Exception) { }
            }

            /// <summary>
            /// Sends the machine hello and reads the hub's.
            /// </summary>
            /// <exception cref="IOException">
            /// Thrown when the hub closes the connection instead of answering.
            /// </exception>
            private static void Hello(Stream stream)
            {
                byte[] hello = { Magic[0], Magic[1], Magic[2], Magic[3], HubServer.RoleMachine };
                stream.Write(hello, 0, hello.Length);
                stream.Flush();
                byte[] peer = new byte[5];
                if (!TryRead(stream, peer))
                {
                    throw new IOException("the hub closed the connection before its hello");
                }
            }

            private static bool TryRead(Stream stream, byte[] buffer)
            {
                int got = 0;
                while (got < buffer.Length)
                {
                    int n;
                    try
                    {
                        n = stream.Read(buffer, got, buffer.Length - got);
                    }
                    catch (IOException)
                    {
                        return false;
                    }

                    if (n <= 0)
                    {
                        return false;
                    }

                    got += n;
                }

                return true;
            }
        }

        /// <summary>
        /// The test's own temporary folder, with the hub's certificate in it as a .pfx file; deleted with everything in it.
        /// </summary>
        private sealed class TestFolder : IDisposable
        {
            /// <summary>
            /// The .pfx file's password. A test value, made up for these tests only.
            /// </summary>
            public const string CertificatePassword = "test-only";

            public TestFolder()
            {
                Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "xmsg-hub-tls-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(Path);
                CertificateFile = System.IO.Path.Combine(Path, "hub.pfx");
                byte[] pfx = MakePfx("hub", CertificatePassword);
                File.WriteAllBytes(CertificateFile, pfx);
                using X509Certificate2 hub = X509CertificateLoader.LoadPkcs12(pfx, CertificatePassword);
                Pin = HubTls.Sha256Thumbprint(hub);
            }

            public string Path { get; }

            public string CertificateFile { get; }

            public string Pin { get; }

            public void Dispose()
            {
                Directory.Delete(Path, true);
            }
        }
    }
}
