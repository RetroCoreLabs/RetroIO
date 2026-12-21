//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using NUnit.Framework;
using Renci.SshNet;
using RetroIO.Storage.Core.FileSources;
using RetroIO.Storage.Providers;
using RetroIO.Storage.Providers.FileSources;

namespace RetroIO.Tests
{
    /// <summary>
    /// Tests for <see cref="SftpHostKeyPolicy"/>; how the SFTP file source uses it is in SftpFileSourceTests.
    /// The policy is pure decision logic, so no SFTP server is needed.
    /// </summary>
    [TestFixture]
    [Category("Unit")]
    public class SftpHostKeyPolicyTests
    {
        private const string KeyA = "ohD8VZEXGWo6Ez8GSEJQ9WpafgLFsOfLOtGGQCQo6Og";
        private const string KeyB = "uNiVztksCsDhcc0u9e8BujQXVUpKZIDTMczCvj3tD2s";

        private string _dir = null!;
        private string _knownHosts = null!;

        [SetUp]
        public void SetUp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "retroio-sftp-hostkey-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            _knownHosts = Path.Combine(_dir, "known-hosts");
        }

        [TearDown]
        public void TearDown()
        {
            try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
        }

        private SftpHostKeyPolicy Policy(SftpHostKeyMode mode, params string[] pins) => new SftpHostKeyPolicy(mode, pins, _knownHosts);

        [Test]
        public void Strict_UnknownHost_IsRefused_AndTheMessageSaysHowToTrustIt()
        {
            SftpHostKeyDecision d = Policy(SftpHostKeyMode.Strict).Evaluate("files.example", 22, KeyA);

            Assert.That(d.Trust, Is.False);
            Assert.That(d.Reason, Does.Contain("SHA256:" + KeyA));
            Assert.That(d.Reason, Does.Contain("hostKey=").And.Contain("accept-new"));
            Assert.That(File.Exists(_knownHosts), Is.False, "a refusal must not record anything");
        }

        [Test]
        public void Strict_UnknownHost_FromTheKindsSettings_NamesTheSettings_NotTheAddressForm()
        {
            SftpHostKeyPolicy policy = new SftpHostKeyPolicy(SftpHostKeyMode.Strict, null, _knownHosts, namedBySettings: true);
            SftpHostKeyDecision d = policy.Evaluate("files.example", 22, KeyA);

            Assert.That(d.Trust, Is.False);
            Assert.That(d.Reason, Does.Contain("put SHA256:" + KeyA + " in the Host key setting (host_key)"));
            Assert.That(d.Reason, Does.Contain("set Host key check (host_key_check) to Trust the first time (accept-new)"));
            Assert.That(d.Reason, Does.Not.Contain("hostKey="), "the address form is not where the user typed it");
        }

        [Test]
        public void TheKind_NamesItsSettings_WhenTheyContradict()
        {
            Dictionary<string, string> options = new Dictionary<string, string>
            {
                { ConnectionSettings.HostId, "files.example" },
                { SftpFileSourceKind.HostKeyCheckId, "off" },
                { SftpFileSourceKind.HostKeyId, "SHA256:" + KeyA },
            };

            FileSourceException? e = Assert.ThrowsAsync<FileSourceException>(() => new SftpFileSourceKind().OpenAsync(options));
            Assert.That(e!.Error, Is.EqualTo(FileSourceError.InvalidValue));
            Assert.That(e.Message, Does.Contain("Host key (host_key)").And.Contain("Host key check Off"), "named as the window names them");
        }

        [Test]
        public void PinnedFingerprint_Matches_IsTrusted_WithOrWithoutPrefixAndPadding()
        {
            Assert.That(Policy(SftpHostKeyMode.Strict, KeyA).Evaluate("h", 22, KeyA).Trust, Is.True);
            Assert.That(Policy(SftpHostKeyMode.Strict, "SHA256:" + KeyA).Evaluate("h", 22, KeyA).Trust, Is.True);
            Assert.That(Policy(SftpHostKeyMode.Strict, KeyA + "=").Evaluate("h", 22, "SHA256:" + KeyA).Trust, Is.True);
        }

        [Test]
        public void PinnedFingerprint_DoesNotMatch_IsRefused_EvenInAcceptNewMode()
        {
            SftpHostKeyDecision d = Policy(SftpHostKeyMode.AcceptNew, KeyA).Evaluate("h", 22, KeyB);

            Assert.That(d.Trust, Is.False);
            Assert.That(File.Exists(_knownHosts), Is.False);
        }

        [Test]
        public void SeveralPins_AnyOneMatchingIsEnough()
        {
            Assert.That(Policy(SftpHostKeyMode.Strict, KeyB, KeyA).Evaluate("h", 22, KeyA).Trust, Is.True);
        }

        [Test]
        public void AcceptNew_RemembersTheHostOnFirstUse_AndThenRequiresTheSameKey()
        {
            SftpHostKeyPolicy policy = Policy(SftpHostKeyMode.AcceptNew);

            Assert.That(policy.Evaluate("Files.Example", 2222, KeyA).Trust, Is.True, "first use");
            Assert.That(File.ReadAllText(_knownHosts), Does.Contain("files.example:2222 SHA256:" + KeyA));

            Assert.That(policy.Evaluate("files.example", 2222, KeyA).Trust, Is.True, "same key again");
            Assert.That(policy.Evaluate("files.example", 2222, KeyB).Trust, Is.False, "different key");
        }

        [Test]
        public void ChangedKey_IsRefused_InEveryMode_AndTheFileIsLeftAlone()
        {
            File.WriteAllText(_knownHosts, "# my servers\nfiles.example:22 SHA256:" + KeyA + "\n");
            string before = File.ReadAllText(_knownHosts);

            SftpHostKeyDecision strict = Policy(SftpHostKeyMode.Strict).Evaluate("files.example", 22, KeyB);
            SftpHostKeyDecision acceptNew = Policy(SftpHostKeyMode.AcceptNew).Evaluate("files.example", 22, KeyB);

            Assert.That(strict.Trust, Is.False);
            Assert.That(strict.Reason, Does.Contain("HAS CHANGED"));
            Assert.That(acceptNew.Trust, Is.False);
            Assert.That(File.ReadAllText(_knownHosts), Is.EqualTo(before));
        }

        [Test]
        public void Strict_ListedHostWithTheListedKey_IsTrusted()
        {
            File.WriteAllText(_knownHosts, "files.example:22 SHA256:" + KeyA + "\n");

            Assert.That(Policy(SftpHostKeyMode.Strict).Evaluate("files.example", 22, KeyA).Trust, Is.True);
            Assert.That(Policy(SftpHostKeyMode.Strict).Evaluate("files.example", 23, KeyA).Trust, Is.False, "the port is part of the entry");
        }

        [Test]
        public void Off_TrustsAnything()
        {
            Assert.That(Policy(SftpHostKeyMode.Off).Evaluate("h", 22, KeyB).Trust, Is.True);
        }

        [Test]
        public void FromQuery_WithNoOptions_IsStrict()
        {
            SftpHostKeyPolicy policy = SftpHostKeyPolicy.FromQuery("");

            Assert.That(policy.Mode, Is.EqualTo(SftpHostKeyMode.Strict));
            Assert.That(policy.KnownHostsPath, Does.EndWith(Path.Combine(".retroio", "sftp-known-hosts")));
        }

        [Test]
        public void FromQuery_ReadsMode_Pins_AndKnownHostsPath()
        {
            string query = "?keyFile=x&hostKeyCheck=accept-new&hostKey=SHA256:" + KeyA + "," + KeyB + "&knownHosts=" + Uri.EscapeDataString(_knownHosts);

            SftpHostKeyPolicy policy = SftpHostKeyPolicy.FromQuery(query);

            Assert.That(policy.Mode, Is.EqualTo(SftpHostKeyMode.AcceptNew));
            Assert.That(policy.KnownHostsPath, Is.EqualTo(_knownHosts));
            Assert.That(policy.Evaluate("h", 22, KeyB).Trust, Is.True, "the second pin");
        }

        [Test]
        public void FromQuery_RejectsAnUnknownMode_AndPinsCombinedWithOff()
        {
            Assert.Throws<ArgumentException>(() => SftpHostKeyPolicy.FromQuery("?hostKeyCheck=maybe"));
            Assert.Throws<ArgumentException>(() => SftpHostKeyPolicy.FromQuery("?hostKeyCheck=off&hostKey=" + KeyA));
        }
    }
}
