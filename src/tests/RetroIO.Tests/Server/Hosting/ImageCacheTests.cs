//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.IO;
using System.IO.Compression;

using NUnit.Framework;

using RetroIO.Protocols.Xmsg.Ndfs;
using RetroIO.Server.Hosting;
using RetroIO.Server.Hosting.Configuration;

namespace RetroIO.Tests.Server.Hosting;

/// <summary>
/// A packed image (<c>.img.gz</c>) is unpacked once into the cache and served read-only from there.
/// </summary>
[TestFixture]
public class ImageCacheTests
{
    private static string Floppy => TestData.FromVariable(TestData.TestImagesVariable, "ndfs/FLOPPY-360KB.img");

    private string _folder = string.Empty;

    [SetUp]
    public void SetUp()
    {
        _folder = Path.Combine(Path.GetTempPath(), "image-cache-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_folder);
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
    public void APackedImage_IsUnpackedOnce_AndTheSecondAskHitsTheCache()
    {
        byte[] content = new byte[5000];
        for (int i = 0; i < content.Length; i++)
        {
            content[i] = (byte)(i * 7);
        }

        string packed = Pack(content, "disk.img.gz");
        ImageCache cache = new ImageCache(Path.Combine(_folder, "cache"));

        string first = cache.Unpack(packed);
        string second = cache.Unpack(packed);

        Assert.That(second, Is.EqualTo(first));
        Assert.That(cache.UnpackCount, Is.EqualTo(1));
        Assert.That(Path.GetFileName(first), Is.EqualTo(ImageCache.Md5Of(packed) + ".img"));
        Assert.That(File.ReadAllBytes(first), Is.EqualTo(content));

        // A new cache object over the same folder finds the file there and unpacks nothing.
        ImageCache again = new ImageCache(Path.Combine(_folder, "cache"));
        Assert.That(again.Unpack(packed), Is.EqualTo(first));
        Assert.That(again.UnpackCount, Is.EqualTo(0));
    }

    [Test]
    public void ACorruptPackedImage_FailsCleanly_AndLeavesNothingInTheCache()
    {
        string packed = Path.Combine(_folder, "broken.img.gz");
        File.WriteAllBytes(packed, new byte[] { 0x1F, 0x8B, 0x08, 0x00, 0x01, 0x02, 0x03 });
        ImageCache cache = new ImageCache(Path.Combine(_folder, "cache"));

        Assert.That(() => cache.Unpack(packed), Throws.InstanceOf<InvalidDataException>().Or.InstanceOf<EndOfStreamException>());
        string[] left = Directory.Exists(cache.Folder) ? Directory.GetFiles(cache.Folder) : Array.Empty<string>();
        Assert.That(left, Is.Empty);
    }

    [Test]
    public void APackedImagePack_IsServedReadOnlyFromTheCache_EvenWhenTheSettingAsksForWrites()
    {
        if (!File.Exists(Floppy))
        {
            Assert.Ignore("Test image not found: " + Floppy);
        }

        string packed = Pack(File.ReadAllBytes(Floppy), "floppy.img.gz");
        XmsgNodeServerConfiguration config = new XmsgNodeServerConfiguration
        {
            FileServerEnabled = true,
            ImageCacheFolder = Path.Combine(_folder, "cache"),
        };
        config.Packs.Add(new XmsgPackSetting { Image = packed, ReadOnly = false });

        FaPackSet? packs = XmsgFileServerStore.BuildPacks(config, Path.Combine(_folder, "temp"), null, null, out IDisposable? open);
        using (open)
        {
            Assert.That(packs!.List()[0].ReadOnly, Is.True);
            Assert.That(packs.List()[0].Folders.ListUsers().Count, Is.GreaterThan(0));
        }

        Assert.That(File.Exists(Path.Combine(_folder, "cache", ImageCache.Md5Of(packed) + ".img")), Is.True);
    }

    private string Pack(byte[] content, string name)
    {
        string path = Path.Combine(_folder, name);
        using (FileStream file = new FileStream(path, FileMode.Create))
        using (GZipStream gzip = new GZipStream(file, CompressionLevel.Fastest))
        {
            gzip.Write(content, 0, content.Length);
        }

        return path;
    }
}
