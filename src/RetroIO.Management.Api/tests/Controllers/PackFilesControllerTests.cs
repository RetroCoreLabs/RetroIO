//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Mvc;
using RetroIO.Management.Api.Controllers;
using RetroIO.Management.Contracts;
using RetroIO.Protocols.Xmsg.Ndfs;
using RetroIO.Server.Hosting;

namespace RetroIO.Management.Api.Tests.Controllers;

/// <summary>
/// The archive record, and reading one file from an archive image or a mounted pack, through the
/// management API.
/// </summary>
[TestFixture]
public class PackFilesControllerTests
{
    private string _top = null!;
    private FaPackSet _packs = null!;
    private CosmosPackHost _host = null!;
    private FakeArchive _fake = null!;

    private static string? Floppy
    {
        get
        {
            string? images = Environment.GetEnvironmentVariable("RETROIO_TEST_IMAGES");
            return images == null ? null : Path.Combine(images, "ndfs", "FLOPPY-360KB.img");
        }
    }

    [SetUp]
    public void SetUp()
    {
        _top = Path.Combine(Path.GetTempPath(), "retroio-pack-files-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(_top, "one", "SYSTEM"));
        Directory.CreateDirectory(Path.Combine(_top, "data"));
        _packs = new FaPackSet(name => name == "SYSTEM");
        _packs.Add(new FaPack(FaPackSet.DefaultPackName, new FaUserFolders(Path.Combine(_top, "one")), false, false));
        List<CosmosPackOrigin> origins = new List<CosmosPackOrigin> { new CosmosPackOrigin(FaPackSet.DefaultPackName, null, null) };
        ImageCache cache = new ImageCache(Path.Combine(_top, "image-cache"));
        _fake = new FakeArchive();
        _host = new CosmosPackHost(_packs, origins, Path.Combine(_top, "fa-cache"), cache, new NdArchiveClient(new HttpClient(_fake), cache, "https://archive.test/"));
    }

    [TearDown]
    public void TearDown()
    {
        _host.Dispose();
        _fake.Dispose();
        if (Directory.Exists(_top))
        {
            Directory.Delete(_top, true);
        }
    }

    [Test]
    public void ArchiveRecord_CarriesEveryCatalogueField_AndPhotosAsRawUrls()
    {
        byte[] content = new byte[] { 1, 2, 3 };
        string md5 = Md5(content);

        // The shape of a real catalog/floppies.json entry (field names as on the archive's main branch).
        _fake.AddEntry(md5, content, "{\"id\":\"img-1\",\"type\":\"floppy\",\"md5\":\"" + md5 + "\",\"volumeName\":\"ND-COBOL\","
            + "\"productId\":\"ND-250306\",\"version\":\"K05\",\"diskNumber\":2,\"diskTotal\":3,\"imageSizeBytes\":3,"
            + "\"totalPages\":616,\"bootFormat\":\"bpun\","
            + "\"ndfs\":{\"users\":[{\"name\":\"FLOPPY-USER\",\"pagesUsed\":260}],\"files\":[{\"name\":\"DMAC:BPUN\",\"type\":\"BPUN\","
            + "\"pages\":19,\"bytes\":37000,\"userName\":\"FLOPPY-USER\",\"dateCreated\":1,\"dateCreatedStr\":\"1988-06-08 14:45:58\","
            + "\"lastDateReadStr\":\"1990-03-20 11:00:24\",\"lastDateWrittenStr\":\"1988-06-08 14:46:09\",\"bpunValid\":true},"
            + "{\"name\":\"X:DATA\",\"type\":\"DATA\",\"pages\":1,\"bytes\":10,\"userName\":null,\"dateCreatedStr\":null,\"bpunValid\":null}]},"
            + "\"provenance\":{\"contributor\":\"paal\",\"dateImaged\":\"2023-10-20\"},"
            + "\"storage\":{\"git\":{\"imagePath\":\"images/" + md5 + "/cobol disk.img.gz\","
            + "\"diskPhotos\":[\"images/" + md5 + "/ND Keyboard & VKM.jpg\"],\"setPhotos\":[\"collections/nd-10152/DSC_0772.JPG\"]}}}");
        ArchiveController controller = new ArchiveController(CosmosPackHostSlot.Fixed(_host), Data);

        ActionResult<ApiResponse<ArchiveRecordDto>> result = controller.GetRecord(md5, CancellationToken.None).GetAwaiter().GetResult();
        ArchiveRecordDto r = ((ApiResponse<ArchiveRecordDto>)((OkObjectResult)result.Result!).Value!).Data!;
        Assert.That(r.Md5, Is.EqualTo(md5));
        Assert.That(r.Id, Is.EqualTo("img-1"));
        Assert.That(r.VolumeName, Is.EqualTo("ND-COBOL"));
        Assert.That(r.ImageName, Is.EqualTo("cobol disk"));
        Assert.That(r.Product, Is.EqualTo("ND-250306"));
        Assert.That(r.Version, Is.EqualTo("K05"));
        Assert.That(r.DiskNumber, Is.EqualTo(2));
        Assert.That(r.DiskTotal, Is.EqualTo(3));
        Assert.That(r.SizeBytes, Is.EqualTo(3));
        Assert.That(r.TotalPages, Is.EqualTo(616));
        Assert.That(r.BootFormat, Is.EqualTo("bpun"));
        Assert.That(r.Users.Count, Is.EqualTo(1));
        Assert.That(r.Users[0].Name, Is.EqualTo("FLOPPY-USER"));
        Assert.That(r.Users[0].PagesUsed, Is.EqualTo(260));
        Assert.That(r.Files.Count, Is.EqualTo(2));
        NdfsFileDto f = r.Files[0];
        Assert.That(f.Name, Is.EqualTo("DMAC:BPUN"));
        Assert.That(f.Type, Is.EqualTo("BPUN"));
        Assert.That(f.Pages, Is.EqualTo(19));
        Assert.That(f.Bytes, Is.EqualTo(37000));
        Assert.That(f.User, Is.EqualTo("FLOPPY-USER"));
        Assert.That(f.Created, Is.EqualTo("1988-06-08 14:45:58"));
        Assert.That(f.LastRead, Is.EqualTo("1990-03-20 11:00:24"));
        Assert.That(f.LastWritten, Is.EqualTo("1988-06-08 14:46:09"));
        Assert.That(f.ChecksumValid, Is.True);
        Assert.That(r.Files[1].ChecksumValid, Is.Null);
        Assert.That(r.Files[1].User, Is.Null);
        Assert.That(r.Files[1].Created, Is.Null);
        Assert.That(r.Contributor, Is.EqualTo("paal"));
        Assert.That(r.DateImaged, Is.EqualTo("2023-10-20"));
        Assert.That(r.DiskPhotoUrls, Is.EqualTo(new[] { "https://archive.test/images/" + md5 + "/ND%20Keyboard%20%26%20VKM.jpg" }));
        Assert.That(r.SetPhotoUrls, Is.EqualTo(new[] { "https://archive.test/collections/nd-10152/DSC_0772.JPG" }));

        Assert.That(controller.GetRecord("00000000000000000000000000000000", CancellationToken.None).GetAwaiter().GetResult().Result, Is.InstanceOf<NotFoundObjectResult>());
    }

    [Test]
    public void ArchiveFile_IsReadFromTheImageWithoutMounting_AndAnUnknownFileIs404()
    {
        if (Floppy == null || !File.Exists(Floppy))
        {
            Assert.Ignore("Test image not found: " + Floppy);
        }

        // The shared test image is read once, letting anyone else keep it open (File.ReadAllBytes
        // refuses while another process has it open for writing), and the test then works only on
        // its own copy. Opening the shared image itself as a pack makes the test fail whenever any
        // other program or test run holds it open for writing.
        byte[] content;
        using (FileStream shared = new FileStream(Floppy!, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            content = new byte[shared.Length];
            shared.ReadExactly(content);
        }

        string ownCopy = Path.Combine(_top, "FLOPPY-360KB.img");
        File.WriteAllBytes(ownCopy, content);
        string md5 = Md5(content);
        _fake.AddEntry(md5, content, "{\"id\":\"img-1\",\"type\":\"floppy\",\"md5\":\"" + md5 + "\",\"volumeName\":\"FLOPPY\",\"imageSizeBytes\":"
            + content.Length + ",\"storage\":{\"git\":{\"imagePath\":\"images/" + md5 + "/floppy.img.gz\"}}}");

        // What the image holds, read the same way the file server reads a pack.
        List<CosmosPackFile> files;
        using (XmsgFileServerStore.DisposeAll owned = new XmsgFileServerStore.DisposeAll())
        {
            files = CosmosPackFiles.List(CosmosPackFiles.OpenImage(ownCopy,Path.Combine(_top, "fa-cache"), "test", owned));
        }

        Assert.That(files.Count, Is.GreaterThan(0), "the test image has files");
        CosmosPackFile wanted = files[0];
        ArchiveController controller = new ArchiveController(CosmosPackHostSlot.Fixed(_host), Data);

        ActionResult<ApiResponse<FileContentDto>> result = controller.ReadFile(md5, wanted.User, wanted.Name, CancellationToken.None).GetAwaiter().GetResult();
        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>(), () => Error(result));
        FileContentDto got = ((ApiResponse<FileContentDto>)((OkObjectResult)result.Result!).Value!).Data!;
        Assert.That(got.Size, Is.EqualTo(wanted.Bytes));
        Assert.That(got.Bytes.Length, Is.EqualTo(wanted.Bytes));
        Assert.That(got.User, Is.EqualTo(wanted.User));
        Assert.That(got.Name, Is.EqualTo(wanted.Name));
        Assert.That(_packs.List().Count, Is.EqualTo(1), "nothing was mounted");
        Assert.That(_fake.ImageDownloads, Is.EqualTo(1));

        // A second read uses the cached image.
        Assert.That(controller.ReadFile(md5, wanted.User, wanted.Name, CancellationToken.None).GetAwaiter().GetResult().Result, Is.InstanceOf<OkObjectResult>());
        Assert.That(_fake.ImageDownloads, Is.EqualTo(1));

        Assert.That(controller.ReadFile(md5, wanted.User, "NO-SUCH-FILE:DATA", CancellationToken.None).GetAwaiter().GetResult().Result, Is.InstanceOf<NotFoundObjectResult>());
        Assert.That(controller.ReadFile(md5, null, wanted.Name, CancellationToken.None).GetAwaiter().GetResult().Result, Is.InstanceOf<BadRequestObjectResult>());
        Assert.That(controller.ReadFile("00000000000000000000000000000000", wanted.User, wanted.Name, CancellationToken.None).GetAwaiter().GetResult().Result, Is.InstanceOf<NotFoundObjectResult>());
    }

    [Test]
    public void PackFile_IsListedAndRead_AndAFileOverTheLimitIs413()
    {
        IFaFileStore store = _packs.ForUser("PACK-ONE", "SYSTEM", out _)!;
        byte[] small = new byte[] { (byte)'H', (byte)'I', 0, 255 };
        Write(store, "HELLO:SYMB", small);
        Write(store, "BIG:DATA", new byte[FileContentDto.MaxBytes + 1]);
        CosmosPacksController controller = new CosmosPacksController(CosmosPackHostSlot.Fixed(_host), Data);

        ActionResult<ApiResponse<List<NdfsFileDto>>> listed = controller.ListFiles("pack-one");
        List<NdfsFileDto> list = ((ApiResponse<List<NdfsFileDto>>)((OkObjectResult)listed.Result!).Value!).Data!;
        NdfsFileDto? hello = null;
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Name == "HELLO:SYMB")
            {
                hello = list[i];
            }
        }

        Assert.That(list.Count, Is.EqualTo(2));
        Assert.That(hello, Is.Not.Null);
        Assert.That(hello!.User, Is.EqualTo("SYSTEM"));
        Assert.That(hello.Type, Is.EqualTo("SYMB"));
        Assert.That(hello.Bytes, Is.EqualTo(4));
        Assert.That(hello.Pages, Is.EqualTo(1));
        Assert.That(hello.LastWritten, Is.Not.Null);
        Assert.That(controller.ListFiles("NOPE").Result, Is.InstanceOf<NotFoundObjectResult>());

        ActionResult<ApiResponse<FileContentDto>> read = controller.ReadFile("PACK-ONE", "system", "hello:symb");
        Assert.That(read.Result, Is.InstanceOf<OkObjectResult>(), () => Error(read));
        Assert.That(((ApiResponse<FileContentDto>)((OkObjectResult)read.Result!).Value!).Data!.Bytes, Is.EqualTo(small));

        ActionResult<ApiResponse<FileContentDto>> big = controller.ReadFile("PACK-ONE", "SYSTEM", "BIG:DATA");
        ObjectResult refused = (ObjectResult)big.Result!;
        Assert.That(refused.StatusCode, Is.EqualTo(413));
        Assert.That(((ApiResponse<FileContentDto>)refused.Value!).Error!.Message, Does.Contain(FileContentDto.MaxBytes.ToString()));

        Assert.That(controller.ReadFile("PACK-ONE", "SYSTEM", "NONE:SYMB").Result, Is.InstanceOf<NotFoundObjectResult>());
        Assert.That(controller.ReadFile("NOPE", "SYSTEM", "HELLO:SYMB").Result, Is.InstanceOf<NotFoundObjectResult>());
        Assert.That(controller.ReadFile("PACK-ONE", "SYSTEM", null).Result, Is.InstanceOf<BadRequestObjectResult>());
    }

    private string Data => Path.Combine(_top, "data");

    private static void Write(IFaFileStore store, string name, byte[] bytes)
    {
        Assert.That(store.Create(name, out _), Is.EqualTo(FaStoreStatus.Ok));
        Assert.That(store.Open(name, true, out ushort handle), Is.EqualTo(FaStoreStatus.Ok));
        Assert.That(store.Write(handle, 0, bytes), Is.EqualTo(FaStoreStatus.Ok));
        Assert.That(store.Close(handle), Is.EqualTo(FaStoreStatus.Ok));
    }

    private static string Error<T>(ActionResult<ApiResponse<T>> result)
    {
        return ((ObjectResult)result.Result!).Value is ApiResponse<T> r ? r.Error?.Message ?? string.Empty : string.Empty;
    }

    private static string Md5(byte[] data)
    {
        return Convert.ToHexString(MD5.HashData(data)).ToLowerInvariant();
    }

    // Serves a catalogue of whole entries and their .img.gz files the way the archive lays them out.
    private sealed class FakeArchive : HttpMessageHandler
    {
        private readonly Dictionary<string, byte[]> _files = new Dictionary<string, byte[]>();
        private readonly System.Text.StringBuilder _catalogue = new System.Text.StringBuilder("[");

        public int ImageDownloads { get; private set; }

        public void AddEntry(string md5, byte[] content, string json)
        {
            if (_catalogue.Length > 1)
            {
                _catalogue.Append(',');
            }

            _catalogue.Append(json);
            using (System.Text.Json.JsonDocument doc = System.Text.Json.JsonDocument.Parse(json))
            {
                _files[doc.RootElement.GetProperty("storage").GetProperty("git").GetProperty("imagePath").GetString()!] = content;
            }
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = Uri.UnescapeDataString(request.RequestUri!.AbsolutePath.TrimStart('/'));
            if (path == NdArchiveClient.CataloguePath)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(_catalogue.ToString() + "]") });
            }

            if (_files.TryGetValue(path, out byte[]? content))
            {
                ImageDownloads++;
                using (MemoryStream memory = new MemoryStream())
                {
                    using (GZipStream gzip = new GZipStream(memory, CompressionLevel.Fastest, true))
                    {
                        gzip.Write(content, 0, content.Length);
                    }

                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(memory.ToArray()) });
                }
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
