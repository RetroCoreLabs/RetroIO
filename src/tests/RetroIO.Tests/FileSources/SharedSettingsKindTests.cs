//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Collections.Generic;
using NUnit.Framework;
using RetroIO.Storage.Core.FileSources;
using RetroIO.Storage.Providers.FileSources;

namespace RetroIO.Tests.FileSources
{
    /// <summary>
    /// The kinds a program gets from <see cref="FileSourceKinds.AddTo"/>, and the shared setting
    /// found through <see cref="ISharedSettingsKind"/> alone, with no kind named.
    /// </summary>
    [TestFixture]
    [Category("Unit")]
    public sealed class SharedSettingsKindTests
    {
        [Test]
        public void TheRegistry_OffersCosmos_WithASharedSetting()
        {
            FileSourceKindRegistry registry = FileSourceKinds.AddTo(new FileSourceKindRegistry());
            IFileSourceKind? kind = registry.Find("cosmos");
            Assert.That(kind, Is.Not.Null);
            ISharedSettingsKind? shared = kind as ISharedSettingsKind;
            Assert.That(shared, Is.Not.Null);
            Assert.That(shared!.SharedSettingsName, Is.Not.Empty);
            Assert.That(shared.SharedSettingsOptions.Count, Is.GreaterThan(0));
        }

        [Test]
        public void TheStateFolder_IsSetThroughTheGeneralInterface()
        {
            IFileSourceKind kind = FileSourceKinds.AddTo(new FileSourceKindRegistry()).Find("cosmos")!;
            IStatefulKind? stateful = kind as IStatefulKind;
            Assert.That(stateful, Is.Not.Null);
            stateful!.StateFolder = "state-here";
            Assert.That(stateful.StateFolder, Is.EqualTo("state-here"));
        }

        [Test]
        public void ABadSystemNumber_IsRefused_WithAReason_AndNotApplied()
        {
            ISharedSettingsKind shared = (ISharedSettingsKind)FileSourceKinds.AddTo(new FileSourceKindRegistry()).Find("cosmos")!;
            Dictionary<string, string> bad = new Dictionary<string, string> { { "system", "70000" } };
            Assert.That(shared.CheckSharedSettings(bad), Is.Not.Null.And.Not.Empty);
            FileSourceException? error = Assert.Throws<FileSourceException>(() => shared.ApplySharedSettings(bad));
            Assert.That(error!.Error, Is.EqualTo(FileSourceError.InvalidValue));
        }

        [Test]
        public void GoodValues_PassTheCheck()
        {
            ISharedSettingsKind shared = (ISharedSettingsKind)FileSourceKinds.AddTo(new FileSourceKindRegistry()).Find("cosmos")!;
            Dictionary<string, string> good = new Dictionary<string, string>
            {
                { "system", "19999" },
                { "link", "hdlc" },
                { "hdlc_mode", "tcp_client" },
                { "hdlc_host", "127.0.0.1" },
                { "hdlc_port", "10364" },
            };
            Assert.That(shared.CheckSharedSettings(good), Is.Null);
            shared.ApplySharedSettings(good);
        }
    }
}
