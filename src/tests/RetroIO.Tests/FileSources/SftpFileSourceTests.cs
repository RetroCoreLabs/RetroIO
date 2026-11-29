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
    /// The SFTP kind's settings, and the source against a real server.
    /// </summary>
    /// <remarks>
    /// The server tests run only when these name one (the same as SftpHostKeyServerTests):
    ///  - RETROIO_TEST_SFTP_HOST, RETROIO_TEST_SFTP_PORT, RETROIO_TEST_SFTP_USER.
    ///  - RETROIO_TEST_SFTP_KEYFILE: a private key the server accepts for that user, or
    ///  - RETROIO_TEST_SFTP_PASSWORD: that user's password, when no key file is given;
    ///  - RETROIO_TEST_SFTP_FOLDER, optional: a folder the user may write in (for example its home).
    ///  - RETROIO_TEST_SFTP_FINGERPRINT: the server's host key, SHA256:...
    /// </remarks>
    [TestFixture]
    public class SftpFileSourceTests
    {
        [Test]
        public void TheKind_DescribesItsSettings_WithTheSecretsMarked()
        {
            SftpFileSourceKind kind = new SftpFileSourceKind();
            string ids = string.Empty;
            string secret = string.Empty;
            for (int i = 0; i < kind.ConnectionOptions.Count; i++)
            {
                ids += kind.ConnectionOptions[i].Id + " ";
                if (kind.ConnectionOptions[i].Secret)
                {
                    secret += kind.ConnectionOptions[i].Id + " ";
                }
            }

            Assert.That(ids, Is.EqualTo("host port user password key_file key_passphrase host_key_check host_key path read_only "));
            Assert.That(secret, Is.EqualTo("password key_passphrase "));
            Assert.That(kind.Group, Is.EqualTo(FileSourceGroup.Server));
        }

        [Test]
        public void TheKind_RefusesABadCheckMode_AndAPinWithCheckingOff_BeforeConnecting()
        {
            SftpFileSourceKind kind = new SftpFileSourceKind();
            FileSourceException? error = Assert.ThrowsAsync<FileSourceException>(() => kind.OpenAsync(new Dictionary<string, string> { { "host", "127.0.0.1" }, { "host_key_check", "maybe" } }));
            Assert.That(error!.Error, Is.EqualTo(FileSourceError.InvalidValue));
            error = Assert.ThrowsAsync<FileSourceException>(() => kind.OpenAsync(new Dictionary<string, string> { { "host", "127.0.0.1" }, { "host_key_check", "off" }, { "host_key", "SHA256:abc" } }));
            Assert.That(error!.Error, Is.EqualTo(FileSourceError.InvalidValue), "a pinned key with checking off contradicts itself");
        }

        [Test]
        public async Task AgainstARealServer_WriteListReadRenameDelete()
        {
            Dictionary<string, string> options = ServerOptions(null);
            using IFileSource source = await new SftpFileSourceKind().OpenAsync(options);
            string folder = (Environment.GetEnvironmentVariable("RETROIO_TEST_SFTP_FOLDER") ?? string.Empty).TrimEnd('/') + "/retroio-filesource-" + Environment.ProcessId;
            await source.CreateFolderAsync(folder);
            try
            {
                byte[] data = new byte[3000];
                for (int i = 0; i < data.Length; i++)
                {
                    data[i] = (byte)(i * 13);
                }

                await source.WriteAsync(folder + "/a.bin", new MemoryStream(data));
                await source.WriteAsync(folder + "/a.bin", new MemoryStream(new byte[] { 1, 2, 3 }));
                IReadOnlyList<FileMetadata> list = await source.ListAsync(folder);
                Assert.That(list.Count, Is.EqualTo(1));
                Assert.That(list[0].Size, Is.EqualTo(3), "a second write replaces the file, not only its start");

                await source.RenameAsync(folder + "/a.bin", folder + "/b.bin");
                using (Stream s = await source.OpenReadAsync(folder + "/b.bin"))
                using (MemoryStream back = new MemoryStream())
                {
                    await s.CopyToAsync(back);
                    Assert.That(back.ToArray(), Is.EqualTo(new byte[] { 1, 2, 3 }));
                }

                FileSourceException? error = Assert.ThrowsAsync<FileSourceException>(() => source.OpenReadAsync(folder + "/a.bin"));
                Assert.That(error!.Error, Is.EqualTo(FileSourceError.NotFound));
                Assert.That(await source.GetEntryAsync(folder + "/a.bin"), Is.Null);
                await source.DeleteAsync(folder + "/b.bin");
            }
            finally
            {
                await source.DeleteFolderAsync(folder);
            }
        }

        [Test]
        public void AgainstARealServer_AWrongPinnedKey_IsRefusedWithTheReason()
        {
            Dictionary<string, string> options = ServerOptions("SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA");
            FileSourceException? error = Assert.ThrowsAsync<FileSourceException>(() => new SftpFileSourceKind().OpenAsync(options));
            Assert.That(error!.Error, Is.EqualTo(FileSourceError.AccessDenied));
            Assert.That(error.Message, Does.Contain("host key"));
        }

        private static Dictionary<string, string> ServerOptions(string? pinOverride)
        {
            string? host = Environment.GetEnvironmentVariable("RETROIO_TEST_SFTP_HOST");
            string? port = Environment.GetEnvironmentVariable("RETROIO_TEST_SFTP_PORT");
            string? user = Environment.GetEnvironmentVariable("RETROIO_TEST_SFTP_USER");
            string? key = Environment.GetEnvironmentVariable("RETROIO_TEST_SFTP_KEYFILE");
            string? password = Environment.GetEnvironmentVariable("RETROIO_TEST_SFTP_PASSWORD");
            string? fingerprint = Environment.GetEnvironmentVariable("RETROIO_TEST_SFTP_FINGERPRINT");
            if (string.IsNullOrEmpty(host) || string.IsNullOrEmpty(port) || string.IsNullOrEmpty(user) || (string.IsNullOrEmpty(key) && string.IsNullOrEmpty(password)) || string.IsNullOrEmpty(fingerprint))
            {
                Assert.Ignore("Set RETROIO_TEST_SFTP_HOST, _PORT, _USER, _FINGERPRINT and _KEYFILE or _PASSWORD to run these tests against a real server.");
            }

            Dictionary<string, string> options = new Dictionary<string, string>
            {
                { "host", host! },
                { "port", port! },
                { "user", user! },
                { "host_key", pinOverride ?? fingerprint! },
            };

            // A key when one is given, else the password: the server decides which it accepts.
            if (!string.IsNullOrEmpty(key))
            {
                options["key_file"] = key!;
            }
            else
            {
                options[ConnectionSettings.PasswordId] = password!;
            }

            return options;
        }
    }
}
