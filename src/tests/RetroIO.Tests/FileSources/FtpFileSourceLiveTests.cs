//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using NUnit.Framework;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;
using RetroIO.Storage.Providers.FileSources;

namespace RetroIO.Tests.FileSources
{
    /// <summary>
    /// The FTP source against a real FTP server.
    /// </summary>
    /// <remarks>
    /// Skipped unless these are set on the computer running the tests (never in the repository):
    ///  - RETROIO_TEST_FTP_HOST, RETROIO_TEST_FTP_PORT, RETROIO_TEST_FTP_USER, RETROIO_TEST_FTP_PASSWORD;
    ///  - RETROIO_TEST_FTP_FOLDER, optional: a folder the user may write in (for example its home).
    /// The test makes one folder of its own, named with the process id, and removes it again.
    /// </remarks>
    [TestFixture]
    [Category("Integration")]
    public sealed class FtpFileSourceLiveTests
    {
        // Plain FTP and FTPS (explicit TLS); the FTPS run accepts the test server's own certificate.
        [TestCase(false)]
        [TestCase(true)]
        public async Task AgainstARealServer_WriteListReadRenameDelete(bool ftps)
        {
            using IFileSource source = await new FtpFileSourceKind(ftps).OpenAsync(ServerOptions(null, ftps, ftps));
            string folder = Base() + "/retroio-ftp-" + Environment.ProcessId;
            await source.CreateFolderAsync(folder);
            try
            {
                byte[] data = new byte[70000];
                for (int i = 0; i < data.Length; i++)
                {
                    data[i] = (byte)(i * 13);
                }

                // Every byte value, more than one buffer long: a text-mode transfer would change it.
                await source.WriteAsync(folder + "/a.bin", new MemoryStream(data));
                IReadOnlyList<FileMetadata> list = await source.ListAsync(folder);
                Assert.That(list.Count, Is.EqualTo(1));
                Assert.That(list[0].Name, Is.EqualTo("a.bin"));
                Assert.That(list[0].Size, Is.EqualTo(data.Length));

                // An entry from a listing opens by its own path, with nothing added by the caller.
                Assert.That(list[0].Path, Is.EqualTo(folder.StartsWith('/') ? folder + "/a.bin" : "/" + folder + "/a.bin"));
                using (Stream s = await source.OpenReadAsync(list[0].Path))
                using (MemoryStream back = new MemoryStream())
                {
                    await s.CopyToAsync(back);
                    Assert.That(back.ToArray(), Is.EqualTo(data));
                }

                // The shared connection stays usable while a file is open for reading.
                using (Stream open = await source.OpenReadAsync(list[0].Path))
                {
                    Assert.That((await source.ListAsync(folder)).Count, Is.EqualTo(1));
                }

                await source.WriteAsync(folder + "/a.bin", new MemoryStream(new byte[] { 1, 2, 3 }));
                list = await source.ListAsync(folder);
                Assert.That(list[0].Size, Is.EqualTo(3), "a second write replaces the file, not only its start");

                await source.WriteAsync(folder + "/big.bin", new MemoryStream(data));
                using (Stream s = await source.OpenReadAsync(folder + "/big.bin"))
                using (MemoryStream back = new MemoryStream())
                {
                    await s.CopyToAsync(back);
                    Assert.That(back.ToArray(), Is.EqualTo(data));
                }

                await source.RenameAsync(folder + "/a.bin", folder + "/b.bin");
                FileSourceException? error = Assert.ThrowsAsync<FileSourceException>(() => source.OpenReadAsync(folder + "/a.bin"));
                // 550 means "not found" or "no access" (RFC 959), so the source does not pick one;
                // it keeps the code. That the file is gone is shown by looking it up below.
                Assert.That(error!.Error, Is.EqualTo(FileSourceError.Other));
                Assert.That(error.SourceCode, Is.EqualTo(550));
                Assert.That(await source.GetEntryAsync(folder + "/a.bin"), Is.Null);
                Assert.That(await source.GetEntryAsync(folder + "/b.bin"), Is.Not.Null);

                await source.DeleteAsync(folder + "/b.bin");
                await source.DeleteAsync(folder + "/big.bin");
                Assert.That((await source.ListAsync(folder)).Count, Is.EqualTo(0));
            }
            catch
            {
                // The test's own failure is the one to see: the folder is still full, so removing
                // it would fail too and hide it. Leave it for a person to look at.
                TestContext.Out.WriteLine("Left on the server for inspection: " + folder);
                throw;
            }

            await source.DeleteFolderAsync(folder);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AgainstARealServer_AWrongPassword_IsRefused(bool ftps)
        {
            // Read before the call that expects the error, so a skip is a skip and not a wrong error.
            Dictionary<string, string> options = ServerOptions("not-the-password-" + Environment.ProcessId, ftps, ftps);
            FileSourceException? error = Assert.ThrowsAsync<FileSourceException>(() => new FtpFileSourceKind(ftps).OpenAsync(options));
            Assert.That(error!.Error, Is.EqualTo(FileSourceError.LoginRefused));
        }

        // A certificate the computer does not trust (the test server's is self-signed) is refused
        // unless the connection allows it. Skipped when RETROIO_TEST_FTPS_TRUSTED says the
        // server's certificate is trusted here.
        [Test]
        public void AgainstARealServer_AnUntrustedCertificate_IsRefusedUnlessAllowed()
        {
            Dictionary<string, string> options = ServerOptions(null, true, false);
            if (Environment.GetEnvironmentVariable("RETROIO_TEST_FTPS_TRUSTED") == "true")
            {
                Assert.Ignore("The server's certificate is trusted on this computer.");
            }

            Assert.ThrowsAsync<FileSourceException>(() => new FtpFileSourceKind(true).OpenAsync(options));
        }

        // The server's own certificate trusted by its fingerprint alone: RETROIO_TEST_FTPS_FINGERPRINT holds it, as
        // openssl x509 -fingerprint -sha256 prints it. The refusal without it must give the same fingerprint.
        [Test]
        public async Task AgainstARealServer_ItsCertificate_IsTrustedByItsFingerprint()
        {
            Dictionary<string, string> options = ServerOptions(null, true, false);
            string? fingerprint = Environment.GetEnvironmentVariable("RETROIO_TEST_FTPS_FINGERPRINT");
            if (string.IsNullOrEmpty(fingerprint))
            {
                Assert.Ignore("Set RETROIO_TEST_FTPS_FINGERPRINT to the server certificate's SHA-256 fingerprint.");
            }

            if (Environment.GetEnvironmentVariable("RETROIO_TEST_FTPS_TRUSTED") != "true")
            {
                FileSourceException? refused = Assert.ThrowsAsync<FileSourceException>(() => new FtpFileSourceKind(true).OpenAsync(options));
                Assert.That(refused!.Error, Is.EqualTo(FileSourceError.AccessDenied));
                Assert.That(refused.Message.Replace(":", string.Empty), Does.Contain(fingerprint!.Replace(":", string.Empty).ToUpperInvariant()), "the refusal gives the fingerprint");
            }

            options[FtpFileSourceKind.CertificateId] = fingerprint!;
            using IFileSource source = await new FtpFileSourceKind(true).OpenAsync(options);
            Assert.That(await source.ListAsync(Base().Length == 0 ? "/" : Base()), Is.Not.Null);
        }

        // The folder the test may write in, without a trailing slash; empty for the top.
        private static string Base() => (Environment.GetEnvironmentVariable("RETROIO_TEST_FTP_FOLDER") ?? string.Empty).TrimEnd('/');

        private static Dictionary<string, string> ServerOptions(string? passwordOverride, bool ftps, bool allowAnyCertificate)
        {
            string? host = Environment.GetEnvironmentVariable("RETROIO_TEST_FTP_HOST");
            string? port = Environment.GetEnvironmentVariable("RETROIO_TEST_FTP_PORT");
            string? user = Environment.GetEnvironmentVariable("RETROIO_TEST_FTP_USER");
            string? password = Environment.GetEnvironmentVariable("RETROIO_TEST_FTP_PASSWORD");
            if (string.IsNullOrEmpty(host) || string.IsNullOrEmpty(port) || string.IsNullOrEmpty(user) || string.IsNullOrEmpty(password))
            {
                Assert.Ignore("Set RETROIO_TEST_FTP_HOST, _PORT, _USER and _PASSWORD to run these tests against a real server.");
            }

            Dictionary<string, string> options = new Dictionary<string, string>
            {
                { ConnectionSettings.HostId, host! },
                { ConnectionSettings.PortId, port! },
                { ConnectionSettings.UserId, user! },
                { ConnectionSettings.PasswordId, passwordOverride ?? password! },
            };

            // Only FTPS has the certificate setting.
            if (ftps)
            {
                options[FtpFileSourceKind.AllowInvalidCertificateId] = allowAnyCertificate ? "true" : "false";
            }

            return options;
        }
    }
}
