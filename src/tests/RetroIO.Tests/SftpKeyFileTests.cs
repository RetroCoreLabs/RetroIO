//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.IO;
using System.Security.Cryptography;
using NUnit.Framework;
using RetroIO.Storage.Core.FileSources;
using RetroIO.Storage.Providers;
using RetroIO.Storage.Providers.FileSources;

namespace RetroIO.Tests
{
    /// <summary>
    /// An SFTP key file that cannot be used is refused, with its reason, before any connection.
    /// </summary>
    /// <remarks>
    /// Logging in with a real key is tested against a real server in SftpFileSourceTests.
    /// </remarks>
    [TestFixture]
    public class SftpKeyFileTests
    {
        private string _tempDir = string.Empty;

        [SetUp]
        public void SetUp()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "sftp_keyauth_" + Path.GetRandomFileName());
            Directory.CreateDirectory(_tempDir);

        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }

        // A key that cannot be read is refused before anything is sent, so no server is needed.
        [Test]
        public void AKeyFileThatIsNotThere_IsRefusedBeforeConnecting()
        {
            string missing = Path.Combine(_tempDir, "does_not_exist");
            FileSourceException e = Assert.ThrowsAsync<FileSourceException>(() => Open(missing))!;
            Assert.That(e.Error, Is.EqualTo(FileSourceError.InvalidValue));
            Assert.That(e.Message, Does.Contain(missing));
        }

        [Test]
        public void AFileThatIsNotAKey_IsRefusedBeforeConnecting()
        {
            string notKey = Path.Combine(_tempDir, "not_a_key");
            File.WriteAllText(notKey, "hello");
            FileSourceException e = Assert.ThrowsAsync<FileSourceException>(() => Open(notKey))!;
            Assert.That(e.Error, Is.EqualTo(FileSourceError.InvalidValue));
        }

        private static System.Threading.Tasks.Task<SftpFileSource> Open(string keyFile)
        {
            // Port 9 on an address that is never routed (TEST-NET-1): if the key were accepted the
            // connection would fail with a different error, so the test cannot pass by accident.
            return SftpFileSource.OpenAsync("192.0.2.1", 9, "user", string.Empty, keyFile, string.Empty, new SftpHostKeyPolicy(SftpHostKeyMode.Strict, null, null), "/", readOnly: true);
        }
    }
}
