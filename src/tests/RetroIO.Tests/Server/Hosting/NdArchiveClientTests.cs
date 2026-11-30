//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

using NUnit.Framework;

using RetroIO.Protocols.Xmsg.Ndfs;
using RetroIO.Server.Hosting;
using RetroIO.Server.Hosting.Configuration;

namespace RetroIO.Tests.Server.Hosting;

/// <summary>
/// The Norsk Data archive client reads the catalogue, searches it, downloads an image once, checks
/// its MD5 on the unpacked bytes, and a pack setting can mount one by MD5.
/// </summary>
[TestFixture]
public class NdArchiveClientTests
{
    private static string Floppy => TestData.FromVariable(TestData.TestImagesVariable, "ndfs/FLOPPY-360KB.img");

    private string _folder = string.Empty;

    [SetUp]
    public void SetUp()
    {
        _folder = Path.Combine(Path.GetTempPath(), "nd-archive-test-" + Guid.NewGuid().ToString("N"));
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
    public void TheCatalogue_IsSearchedByIdPackImageAndProduct()
    {
        FakeArchive fake = new FakeArchive();
        fake.Add("img-1", "ND-COBOL", "cobol_disk", "COBOL-100", new byte[] { 1, 2, 3 });
        fake.Add("img-2", "PACK-TWO", "pascal_disk", "PASCAL", new byte[] { 4, 5, 6 });
        NdArchiveClient client = fake.Client(new ImageCache(Path.Combine(_folder, "cache")));

        Assert.That(client.SearchAsync("cobol").GetAwaiter().GetResult().Count, Is.EqualTo(1));
        Assert.That(client.SearchAsync("pascal_DISK").GetAwaiter().GetResult()[0].PackName, Is.EqualTo("PACK-TWO"));
        Assert.That(client.SearchAsync("img-").GetAwaiter().GetResult().Count, Is.EqualTo(2));
        Assert.That(client.SearchAsync("nothing").GetAwaiter().GetResult().Count, Is.EqualTo(0));

        // Each field alone finds the image: "img-2" only in the id, "pack-two" only in the pack name,
        // "pascal_" only in the image name, "cobol-100" only in the product.
        Assert.That(client.SearchAsync("img-2").GetAwaiter().GetResult()[0].Id, Is.EqualTo("img-2"));
        Assert.That(client.SearchAsync("pack-two").GetAwaiter().GetResult().Count, Is.EqualTo(1));
        Assert.That(client.SearchAsync("pascal_").GetAwaiter().GetResult().Count, Is.EqualTo(1));
        Assert.That(client.SearchAsync("cobol-100").GetAwaiter().GetResult().Count, Is.EqualTo(1));

        NdArchiveImage one = client.SearchAsync("ND-COBOL").GetAwaiter().GetResult()[0];
        Assert.That(one.Md5, Is.EqualTo(Md5(new byte[] { 1, 2, 3 })));
        Assert.That(one.Id, Is.EqualTo("img-1"));
        Assert.That(one.ImageName, Is.EqualTo("cobol_disk"));
        Assert.That(one.Product, Is.EqualTo("COBOL-100"));
        Assert.That(one.SizeBytes, Is.EqualTo(3));
        Assert.That(one.Kind, Is.EqualTo("floppy"));
    }

    [Test]
    public void AnImage_IsDownloadedOnce_AndCheckedOnItsUnpackedBytes()
    {
        byte[] content = new byte[4096];
        content[100] = 42;
        FakeArchive fake = new FakeArchive();
        fake.Add("img-1", "ND-COBOL", "cobol_disk", "", content);
        NdArchiveClient client = fake.Client(new ImageCache(Path.Combine(_folder, "cache")));
        NdArchiveImage image = client.FindAsync(Md5(content)).GetAwaiter().GetResult()!;

        string path = client.FetchAsync(image).GetAwaiter().GetResult();
        string again = client.FetchAsync(image).GetAwaiter().GetResult();

        Assert.That(again, Is.EqualTo(path));
        Assert.That(File.ReadAllBytes(path), Is.EqualTo(content));
        Assert.That(fake.ImageDownloads, Is.EqualTo(1));
        Assert.That(fake.CatalogueDownloads, Is.EqualTo(1));
    }

    [Test]
    public void AnImageWhoseBytesDoNotMatchTheCatalogue_IsNotKept()
    {
        FakeArchive fake = new FakeArchive();
        fake.Add("img-1", "ND-COBOL", "cobol_disk", "", new byte[] { 1, 2, 3 });
        fake.ServeInstead = new byte[] { 9, 9, 9 };
        ImageCache cache = new ImageCache(Path.Combine(_folder, "cache"));
        NdArchiveClient client = fake.Client(cache);
        NdArchiveImage image = client.SearchAsync(null).GetAwaiter().GetResult()[0];

        Assert.That(() => client.FetchAsync(image).GetAwaiter().GetResult(), Throws.InstanceOf<InvalidDataException>());
        Assert.That(Directory.GetFiles(cache.Folder), Is.Empty);
    }

    [Test]
    public void APackSetting_MountsAnArchiveImageByMd5_ReadOnly_NamedFromTheCatalogue()
    {
        if (!File.Exists(Floppy))
        {
            Assert.Ignore("Test image not found: " + Floppy);
        }

        byte[] content = File.ReadAllBytes(Floppy);
        FakeArchive fake = new FakeArchive();
        fake.Add("img-1", "ARCHIVE-PACK", "floppy", "", content);
        ImageCache cache = new ImageCache(Path.Combine(_folder, "cache"));
        NdArchiveClient client = fake.Client(cache);

        XmsgNodeServerConfiguration config = new XmsgNodeServerConfiguration { FileServerEnabled = true };
        config.Packs.Add(new XmsgPackSetting { ArchiveMd5 = Md5(content), ReadOnly = false });
        FaPackSet? packs = XmsgFileServerStore.BuildPacks(config, Path.Combine(_folder, "temp"), null, null, client, out IDisposable? open);
        using (open)
        {
            FaPack pack = packs!.List()[0];
            Assert.That(pack.Name, Is.EqualTo("ARCHIVE-PACK"));
            Assert.That(pack.ReadOnly, Is.True);
            Assert.That(pack.Folders.ListUsers().Count, Is.GreaterThan(0));
        }
    }

    [Test]
    [Category("Live")]
    public void Live_TheRealCatalogue_ReadsAndHasImages()
    {
        using (HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) })
        {
            NdArchiveClient client = new NdArchiveClient(http, new ImageCache(Path.Combine(_folder, "cache")));
            IReadOnlyList<NdArchiveImage> all;
            try
            {
                all = client.GetCatalogueAsync().GetAwaiter().GetResult();
            }
            catch (Exception e) when (e is HttpRequestException || e is TaskCanceledException)
            {
                Assert.Ignore("No network to the archive: " + e.Message);
                return;
            }

            Assert.That(all.Count, Is.GreaterThan(0));
            Assert.That(all[0].Md5.Length, Is.EqualTo(32));
            Assert.That(all[0].ImagePath, Does.EndWith(".img.gz"));
        }
    }

    private static string Md5(byte[] data)
    {
        return Convert.ToHexString(MD5.HashData(data)).ToLowerInvariant();
    }

    private sealed class FakeArchive : HttpMessageHandler
    {
        private readonly Dictionary<string, byte[]> _files = new Dictionary<string, byte[]>();
        private readonly System.Text.StringBuilder _catalogue = new System.Text.StringBuilder("[");

        public int ImageDownloads { get; private set; }

        public int CatalogueDownloads { get; private set; }

        public byte[]? ServeInstead { get; set; }

        public void Add(string id, string pack, string name, string product, byte[] content)
        {
            string md5 = Md5(content);
            string path = "images/" + md5 + "/" + name + ".img.gz";
            if (_catalogue.Length > 1)
            {
                _catalogue.Append(',');
            }

            _catalogue.Append("{\"id\":\"" + id + "\",\"type\":\"floppy\",\"md5\":\"" + md5 + "\",\"volumeName\":\"" + pack
                + "\",\"productId\":" + (product.Length == 0 ? "null" : "\"" + product + "\"")
                + ",\"imageSizeBytes\":" + content.Length + ",\"storage\":{\"git\":{\"imagePath\":\"" + path + "\"}}}");
            _files[path] = content;
        }

        public NdArchiveClient Client(ImageCache cache)
        {
            return new NdArchiveClient(new HttpClient(this), cache, "https://archive.test/");
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = request.RequestUri!.AbsolutePath.TrimStart('/');
            if (path == NdArchiveClient.CataloguePath)
            {
                CatalogueDownloads++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(_catalogue.ToString() + "]"),
                });
            }

            if (_files.TryGetValue(path, out byte[]? content))
            {
                ImageDownloads++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(Gzip(ServeInstead ?? content)),
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }

        private static byte[] Gzip(byte[] content)
        {
            using (MemoryStream memory = new MemoryStream())
            {
                using (GZipStream gzip = new GZipStream(memory, CompressionLevel.Fastest, true))
                {
                    gzip.Write(content, 0, content.Length);
                }

                return memory.ToArray();
            }
        }
    }
}
