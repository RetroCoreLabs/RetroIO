//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;

using NUnit.Framework;

using RetroIO.Protocols.Xmsg.Ndfs;
using RetroIO.Server.Hosting;
using RetroIO.Server.Hosting.Configuration;

namespace RetroIO.Tests.Server.Hosting;

/// <summary>
/// The file server's packs are built from the node settings: the old single setting is PACK-ONE, more
/// packs come from Packs, and two packs with one name stop the start.
/// </summary>
[TestFixture]
public class XmsgPackSettingsTests
{
    private static string Floppy => TestData.FromVariable(TestData.TestImagesVariable, "ndfs/FLOPPY-360KB.img");

    private string _folder = string.Empty;

    [SetUp]
    public void SetUp()
    {
        _folder = Path.Combine(Path.GetTempPath(), "xmsg-packs-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(_folder, "one", "SYSTEM"));
        Directory.CreateDirectory(Path.Combine(_folder, "two", "SYSTEM"));
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, true);
        }
    }

    [Test]
    public void TheOldSingleSetting_IsOnePackNamedPackOne_AsBefore()
    {
        XmsgNodeServerConfiguration config = new XmsgNodeServerConfiguration
        {
            FileServerEnabled = true,
            FileServerProvider = "native",
            FileServerUri = Path.Combine(_folder, "one"),
        };

        FaPackSet? packs = XmsgFileServerStore.BuildPacks(config, Path.Combine(_folder, "cache"), null, null, out IDisposable? open);
        using (open)
        {
            Assert.That(packs, Is.Not.Null);
            IReadOnlyList<FaPack> list = packs!.List();
            Assert.That(list.Count, Is.EqualTo(1));
            Assert.That(list[0].Name, Is.EqualTo("PACK-ONE"));
            Assert.That(list[0].ReadOnly, Is.False);
            Assert.That(list[0].Security, Is.False);
            Assert.That(packs.DefaultName, Is.EqualTo("PACK-ONE"));
        }
    }

    [Test]
    public void AFolderPack_TakesItsNameFromTheOverride_AndAFolderWithoutOneIsRefused()
    {
        XmsgNodeServerConfiguration config = new XmsgNodeServerConfiguration
        {
            FileServerEnabled = true,
            FileServerProvider = "native",
            FileServerUri = Path.Combine(_folder, "one"),
        };
        config.Packs.Add(new XmsgPackSetting { Folder = Path.Combine(_folder, "two"), NameOverride = "pack-two", Security = true });

        FaPackSet? packs = XmsgFileServerStore.BuildPacks(config, Path.Combine(_folder, "cache"), null, null, out IDisposable? open);
        using (open)
        {
            FaPack? two = packs!.Find("PACK-TWO");
            Assert.That(two, Is.Not.Null);
            Assert.That(two!.Security, Is.True);
            Assert.That(packs.DefaultName, Is.EqualTo("PACK-ONE"));
        }

        config.Packs[0].NameOverride = null;
        Assert.Throws<InvalidOperationException>(
            () => XmsgFileServerStore.BuildPacks(config, Path.Combine(_folder, "cache"), null, null, out _));
    }

    [Test]
    public void TwoPacksWithOneName_StopTheStart_AndTheMessageSaysToSetANameOverride()
    {
        XmsgNodeServerConfiguration config = new XmsgNodeServerConfiguration { FileServerEnabled = true };
        config.Packs.Add(new XmsgPackSetting { Folder = Path.Combine(_folder, "one"), NameOverride = "SAME" });
        config.Packs.Add(new XmsgPackSetting { Folder = Path.Combine(_folder, "two"), NameOverride = "same" });

        InvalidOperationException? e = Assert.Throws<InvalidOperationException>(
            () => XmsgFileServerStore.BuildPacks(config, Path.Combine(_folder, "cache"), null, null, out _));
        Assert.That(e!.Message, Does.Contain("name override"));
    }

    [Test]
    public void AnImagePack_IsNamedByTheImage_AndIsReadOnlyByDefault()
    {
        if (!File.Exists(Floppy))
        {
            Assert.Ignore("Test image not found: " + Floppy);
        }

        XmsgNodeServerConfiguration config = new XmsgNodeServerConfiguration { FileServerEnabled = true };
        config.Packs.Add(new XmsgPackSetting { Image = Floppy });

        FaPackSet? packs = XmsgFileServerStore.BuildPacks(config, Path.Combine(_folder, "cache"), null, null, out IDisposable? open);
        using (open)
        {
            IReadOnlyList<FaPack> list = packs!.List();
            Assert.That(list.Count, Is.EqualTo(1), "no single setting, so no PACK-ONE");
            TestContext.Out.WriteLine("pack name from the image: " + list[0].Name);
            Assert.That(list[0].Name, Is.Not.Empty);
            Assert.That(list[0].ReadOnly, Is.True);
            Assert.That(packs.DefaultName, Is.EqualTo(list[0].Name));
            Assert.That(list[0].Folders.ListUsers().Count, Is.GreaterThan(0));
        }
    }
}
