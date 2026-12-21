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
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using RetroIO.Storage.Core.FileSources;
using RetroIO.Storage.Providers.FileSources;

namespace RetroIO.Tests.FileSources
{
    /// <summary>
    /// FTPS trusts one server certificate by its SHA-256 fingerprint (the Certificate setting), and a certificate it
    /// refuses is reported with its fingerprint and the setting to put it in. Run against a small FTPS server inside
    /// the test with a self-signed certificate, which never checks on its own.
    /// </summary>
    [TestFixture]
    public sealed class FtpsCertificatePinTests
    {
        private X509Certificate2 _certificate = null!;
        private string _fingerprint = null!;

        [OneTimeSetUp]
        public void MakeCertificate()
        {
            using RSA key = RSA.Create(2048);
            CertificateRequest request = new CertificateRequest("CN=retroio-ftps-test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using X509Certificate2 made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));

            // Loaded back from PKCS#12 so the private key is usable by the TLS server on Windows.
            _certificate = X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pkcs12), null);

            // As openssl x509 -fingerprint -sha256 prints it, worked out here rather than by the code under test.
            byte[] hash = SHA256.HashData(_certificate.RawData);
            _fingerprint = BitConverter.ToString(hash).Replace('-', ':');
        }

        [OneTimeTearDown]
        public void DropCertificate()
        {
            _certificate.Dispose();
        }

        [Test]
        public async Task TheRightFingerprint_IsTrusted_ThoughTheCertificateIsSelfSigned()
        {
            using TinyFtpsServer server = new TinyFtpsServer(_certificate);

            // Lower case and without colons: the forms people copy compare equal.
            string typed = _fingerprint.Replace(":", string.Empty).ToLowerInvariant();
            using IFileSource source = await new FtpFileSourceKind(ftps: true).OpenAsync(Options(server.Port, typed));
            Assert.That(server.LoggedIn, Is.True, "the login came over the TLS connection");
        }

        [Test]
        public void AnotherFingerprint_IsRefused_AndTheMessageGivesTheServersOwn()
        {
            using TinyFtpsServer server = new TinyFtpsServer(_certificate);
            string other = new string('A', 64);

            FileSourceException? e = Assert.ThrowsAsync<FileSourceException>(() => new FtpFileSourceKind(ftps: true).OpenAsync(Options(server.Port, other)));
            Assert.That(e!.Error, Is.EqualTo(FileSourceError.AccessDenied));
            Assert.That(e.Message, Does.Contain(_fingerprint), "the fingerprint the server presented");
            Assert.That(e.Message, Does.Contain("Certificate setting (certificate)"));
            Assert.That(server.LoggedIn, Is.False, "no password is sent to a server that is not trusted");
        }

        [Test]
        public void NoFingerprint_ASelfSignedCertificateIsRefused_AndTheMessageSaysHowToTrustIt()
        {
            using TinyFtpsServer server = new TinyFtpsServer(_certificate);

            FileSourceException? e = Assert.ThrowsAsync<FileSourceException>(() => new FtpFileSourceKind(ftps: true).OpenAsync(Options(server.Port, string.Empty)));
            Assert.That(e!.Error, Is.EqualTo(FileSourceError.AccessDenied));
            Assert.That(e.Message, Does.Contain("put its fingerprint " + _fingerprint + " in the Certificate setting (certificate)"));
            Assert.That(e.Message, Does.Contain("Accept any certificate (allow_invalid_certificate)"));
            Assert.That(server.LoggedIn, Is.False);
        }

        [Test]
        public void AFingerprint_WithAcceptAnyCertificate_IsRefusedBeforeConnecting()
        {
            Dictionary<string, string> options = Options(1, _fingerprint);
            options[FtpFileSourceKind.AllowInvalidCertificateId] = "true";

            FileSourceException? e = Assert.ThrowsAsync<FileSourceException>(() => new FtpFileSourceKind(ftps: true).OpenAsync(options));
            Assert.That(e!.Error, Is.EqualTo(FileSourceError.InvalidValue));
            Assert.That(e.Message, Does.Contain("Certificate (certificate)").And.Contain("Accept any certificate (allow_invalid_certificate)"));
        }

        [Test]
        public void AFingerprintThatIsNot64HexDigits_IsAnInvalidValue()
        {
            FileSourceException? e = Assert.ThrowsAsync<FileSourceException>(() => new FtpFileSourceKind(ftps: true).OpenAsync(Options(1, "AB:CD")));
            Assert.That(e!.Error, Is.EqualTo(FileSourceError.InvalidValue));
            Assert.That(e.Message, Does.Contain("64 hex digits"));
        }

        private static Dictionary<string, string> Options(int port, string certificate)
        {
            return new Dictionary<string, string>
            {
                { ConnectionSettings.HostId, "127.0.0.1" },
                { ConnectionSettings.PortId, port.ToString(System.Globalization.CultureInfo.InvariantCulture) },
                { ConnectionSettings.UserId, "u" },
                { ConnectionSettings.PasswordId, "p" },
                { ConnectionSettings.ReadOnlyId, "true" },
                { FtpFileSourceKind.CertificateId, certificate },
            };
        }

        // Answers one client: the greeting, AUTH TLS (RFC 4217), the TLS handshake with the given certificate, and
        // then over TLS the login and the setting commands. Anything else is "502 not implemented".
        private sealed class TinyFtpsServer : IDisposable
        {
            private readonly TcpListener _listener;
            private readonly X509Certificate2 _certificate;
            private readonly CancellationTokenSource _stop = new CancellationTokenSource();
            private readonly Task _run;
            private volatile bool _loggedIn;

            public TinyFtpsServer(X509Certificate2 certificate)
            {
                _certificate = certificate;
                _listener = new TcpListener(IPAddress.Loopback, 0);
                _listener.Start();
                _run = Task.Run(RunAsync);
            }

            public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

            public bool LoggedIn => _loggedIn;

            public void Dispose()
            {
                _stop.Cancel();
                _listener.Stop();
                try
                {
                    _run.Wait(5000);
                }
                catch (AggregateException)
                {
                    // The server ends by its connection being closed under it.
                }

                _stop.Dispose();
            }

            private async Task RunAsync()
            {
                using TcpClient control = await _listener.AcceptTcpClientAsync(_stop.Token);
                NetworkStream plain = control.GetStream();
                await WriteLine(plain, "220 Ready");
                string? auth = await ReadLine(plain);
                if (auth == null || !auth.StartsWith("AUTH TLS", StringComparison.OrdinalIgnoreCase))
                {
                    await WriteLine(plain, "502 Not implemented");
                    return;
                }

                await WriteLine(plain, "234 Go ahead");
                using SslStream tls = new SslStream(plain, leaveInnerStreamOpen: false);
                try
                {
                    await tls.AuthenticateAsServerAsync(_certificate, clientCertificateRequired: false, checkCertificateRevocation: false);
                }
                catch (Exception)
                {
                    // The client refused the certificate and closed the handshake; that is what some tests want.
                    return;
                }

                while (true)
                {
                    string? line = await ReadLine(tls);
                    if (line == null)
                    {
                        return;
                    }

                    int space = line.IndexOf(' ');
                    string verb = (space < 0 ? line : line.Substring(0, space)).ToUpperInvariant();
                    switch (verb)
                    {
                        case "USER":
                            await WriteLine(tls, "331 Password please");
                            break;
                        case "PASS":
                            _loggedIn = true;
                            await WriteLine(tls, "230 Logged in");
                            break;
                        case "PBSZ":
                        case "PROT":
                        case "TYPE":
                        case "OPTS":
                            await WriteLine(tls, "200 OK");
                            break;
                        case "PWD":
                            await WriteLine(tls, "257 \"/\"");
                            break;
                        case "SYST":
                            await WriteLine(tls, "215 UNIX Type: L8");
                            break;
                        case "QUIT":
                            await WriteLine(tls, "221 Bye");
                            return;
                        default:
                            await WriteLine(tls, "502 Not implemented");
                            break;
                    }
                }
            }

            // One line, read byte by byte so nothing after it is taken from the stream before the TLS handshake.
            private async Task<string?> ReadLine(Stream stream)
            {
                StringBuilder text = new StringBuilder();
                byte[] one = new byte[1];
                while (true)
                {
                    int n;
                    try
                    {
                        n = await stream.ReadAsync(one, _stop.Token);
                    }
                    catch (Exception)
                    {
                        return null;
                    }

                    if (n == 0)
                    {
                        return null;
                    }

                    if (one[0] == (byte)'\n')
                    {
                        return text.ToString().TrimEnd('\r');
                    }

                    text.Append((char)one[0]);
                }
            }

            private async Task WriteLine(Stream stream, string line)
            {
                byte[] bytes = Encoding.ASCII.GetBytes(line + "\r\n");
                await stream.WriteAsync(bytes, _stop.Token);
                await stream.FlushAsync(_stop.Token);
            }
        }
    }
}
