//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using NUnit.Framework;
using System.Collections.Generic;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;
using RetroIO.Storage.Providers.FileSources;

namespace RetroIO.Tests
{
    /// <summary>
    /// FTPS checks the server certificate unless told not to for this one connection, and then says
    /// so in the source's name.
    /// </summary>
    /// <remarks>
    /// A past bug: every FTPS connection accepted any certificate. Building the source does not
    /// connect, so no server is needed.
    /// </remarks>
    [TestFixture]
    public class FtpCertificateTests
    {
        // The constructor does not connect, so no server is needed.
        [Test]
        public void Ftps_ChecksTheCertificateByDefault_AndSaysNothing()
        {
            using FtpFileSource source = new FtpFileSource("example.com", 21, "user", "pass", "/", useFtps: true, allowInvalidCertificate: false, readOnly: true);
            Assert.That(source.Describe().Kind, Is.EqualTo("ftps"));
            Assert.That(source.Describe().Name, Is.EqualTo("example.com:21"));
        }

        [Test]
        public void Ftps_WithTheCertificateNotChecked_SaysSoInItsName()
        {
            using FtpFileSource source = new FtpFileSource("example.com", 21, "user", "pass", "/", useFtps: true, allowInvalidCertificate: true, readOnly: true);
            Assert.That(source.Describe().Name, Is.EqualTo("example.com:21 (certificate not checked)"), "the choice must be visible, not silent");
        }

        [Test]
        public void PlainFtp_HasNoCertificate_SoTheSettingChangesNothing()
        {
            using FtpFileSource source = new FtpFileSource("example.com", 21, "user", "pass", "/", useFtps: false, allowInvalidCertificate: true, readOnly: true);
            Assert.That(source.Describe().Kind, Is.EqualTo("ftp"));
            Assert.That(source.Describe().Name, Is.EqualTo("example.com:21"));
        }

        [Test]
        public void ThePlainFtpKind_OffersNoCertificateSetting()
        {
            IReadOnlyList<OptionDescription> options = new FtpFileSourceKind(ftps: false).ConnectionOptions;
            for (int i = 0; i < options.Count; i++)
            {
                Assert.That(options[i].Id, Is.Not.EqualTo(FtpFileSourceKind.AllowInvalidCertificateId));
            }
        }
    }
}
