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
using RetroIO.Server.Core.FileSystem;
using RetroIO.Server.Hosting;
using RetroIO.Server.Hosting.Configuration;
using RetroIO.Storage.Core;

namespace RetroIO.Tests.Server.Hosting;

/// <summary>
/// The XMSG file server's store is built from the node settings: off, a local folder, a mounts.json
/// volume, and the settings that cannot be used.
/// </summary>
[TestFixture]
public class XmsgFileServerStoreTests
{
    private string _folder = string.Empty;

    [SetUp]
    public void SetUp()
    {
        _folder = Path.Combine(Path.GetTempPath(), "xmsg-fa-store-test-" + Guid.NewGuid().ToString("N"));
        // One folder per SINTRAN user under the served root.
        Directory.CreateDirectory(Path.Combine(_folder, "files", "SYSTEM"));
        File.WriteAllText(Path.Combine(_folder, "files", "SYSTEM", "HELLO.SYMB"), "hello");
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, true);
    }

    [Test]
    public void Off_GivesNoStore()
    {
        FaUserFolders? store = XmsgFileServerStore.Build(new XmsgNodeServerConfiguration(), _folder, null, out IDisposable? vfs);
        Assert.That(store, Is.Null);
        Assert.That(vfs, Is.Null);
    }

    [Test]
    public void LocalFolder_IsServedStraightFromDisk()
    {
        XmsgNodeServerConfiguration config = new XmsgNodeServerConfiguration
        {
            FileServerEnabled = true,
            FileServerProvider = "native",
            FileServerUri = Path.Combine(_folder, "files"),
        };

        FaUserFolders? store = XmsgFileServerStore.Build(config, Path.Combine(_folder, "cache"), null, out IDisposable? vfs);

        Assert.That(vfs, Is.Null, "a plain folder needs no storage layer");
        Assert.That(store, Is.Not.Null);
        Assert.That(store!.ForUser("SYSTEM")!.ListFiles().Count, Is.EqualTo(1));
    }

    [Test]
    public void ReadOnlyMount_GoesThroughTheStorageLayer()
    {
        List<UnifiedMountEntry> registry = new List<UnifiedMountEntry>
        {
            new UnifiedMountEntry
            {
                VolumeId = "cosmos-volume",
                ProviderType = "native",
                SourceUri = Path.Combine(_folder, "files"),
                IsReadOnly = true,
            },
        };
        XmsgNodeServerConfiguration config = new XmsgNodeServerConfiguration
        {
            FileServerEnabled = true,
            FileServerMountRef = "cosmos-volume",
        };

        FaUserFolders? store = XmsgFileServerStore.Build(config, Path.Combine(_folder, "cache"), registry, out IDisposable? vfs);
        try
        {
            Assert.That(vfs, Is.Not.Null, "a read-only mount is served through a file source");
            Assert.That(store, Is.Not.Null);
            Assert.That(store!.ForUser("SYSTEM")!.ListFiles().Count, Is.EqualTo(1));
            Assert.That(store.Location, Does.StartWith("native:"));
        }
        finally
        {
            vfs?.Dispose();
        }
    }

    /// <summary>
    /// A writable local folder made from a mounts.json volume has the rights check in front of it: with
    /// CheckRights on in the volume's settings, a file whose rights give nobody write cannot be opened for
    /// writing; with it off, the same open works as before.
    /// </summary>
    /// <param name="checkRights">
    /// The volume's rights switch.
    /// </param>
    [TestCase(true)]
    [TestCase(false)]
    public void WritableVolume_HasTheRightsCheckInFront(bool checkRights)
    {
        string files = Path.Combine(_folder, "files");

        // Read only, for the owner, friends and others alike: nobody may write.
        FileRights readOnly = FileRights.Pack(FileRightBits.Read, FileRightBits.Read, FileRightBits.Read, false);
        LocalFileSystemBackend local = new LocalFileSystemBackend();
        string hello = Path.Combine(files, "SYSTEM", "HELLO.SYMB");
        IDictionary<string, object> bag = local.GetObjectProperties(SystemSecurityContext.Instance, hello) ?? new Dictionary<string, object>();
        bag[FileRights.PropertyKey] = (int)readOnly.Word;
        local.SetObjectProperties(SystemSecurityContext.Instance, hello, bag);

        List<UnifiedMountEntry> registry = new List<UnifiedMountEntry>
        {
            new UnifiedMountEntry
            {
                VolumeId = "cosmos-volume",
                ProviderType = "native",
                SourceUri = files,
                IsReadOnly = false,
                Folders = new StorageFolderSettings { HomeFolderPattern = "{user}", CheckRights = checkRights },
            },
        };
        XmsgNodeServerConfiguration config = new XmsgNodeServerConfiguration
        {
            FileServerEnabled = true,
            FileServerMountRef = "cosmos-volume",
        };

        FaUserFolders? store = XmsgFileServerStore.Build(config, Path.Combine(_folder, "cache"), registry, out IDisposable? vfs);
        try
        {
            IFaFileStore system = store!.ForUser("SYSTEM")!;
            FaStoreStatus status = system.Open("HELLO:SYMB", true, out ushort handle);
            if (status == FaStoreStatus.Ok)
            {
                system.Close(handle);
            }

            if (checkRights)
            {
                Assert.That(status, Is.Not.EqualTo(FaStoreStatus.Ok), "nobody may write this file");
            }
            else
            {
                Assert.That(status, Is.EqualTo(FaStoreStatus.Ok));
            }
        }
        finally
        {
            vfs?.Dispose();
        }
    }

    [Test]
    public void UnusableSettings_AreRefused_WithTheirReason()
    {
        XmsgNodeServerConfiguration neither = new XmsgNodeServerConfiguration { FileServerEnabled = true };
        Assert.Throws<InvalidOperationException>(() => XmsgFileServerStore.Build(neither, _folder, null, out _));

        XmsgNodeServerConfiguration unknownMount = new XmsgNodeServerConfiguration
        {
            FileServerEnabled = true,
            FileServerMountRef = "nowhere",
        };
        Assert.Throws<InvalidOperationException>(
            () => XmsgFileServerStore.Build(unknownMount, _folder, new List<UnifiedMountEntry>(), out _));

        XmsgNodeServerConfiguration ftp = new XmsgNodeServerConfiguration
        {
            FileServerEnabled = true,
            FileServerProvider = "ftp",
            FileServerUri = "ftp://host/",
        };
        Assert.Throws<NotSupportedException>(() => XmsgFileServerStore.Build(ftp, _folder, null, out _));
    }
}
