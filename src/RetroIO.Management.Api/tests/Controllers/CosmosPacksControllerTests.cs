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
using RetroIO.Server.Hosting.Configuration;

namespace RetroIO.Management.Api.Tests.Controllers;

/// <summary>
/// The COSMOS packs and the Norsk Data archive through the management API: every change reaches the
/// live pack list the file server serves, is kept in xmsgnode-config.json, and a name clash is a 409.
/// </summary>
[TestFixture]
public class CosmosPacksControllerTests
{
    private string _top = null!;
    private FaPackSet _packs = null!;
    private List<CosmosPackOrigin> _origins = null!;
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
        _top = Path.Combine(Path.GetTempPath(), "retroio-cosmos-packs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(_top, "one", "SYSTEM"));
        Directory.CreateDirectory(Path.Combine(_top, "two", "SYSTEM"));
        Directory.CreateDirectory(Path.Combine(_top, "data"));

        // The file server as it starts with only the old single setting: PACK-ONE, not saved as a pack.
        _packs = new FaPackSet(name => name == "SYSTEM");
        _packs.Add(new FaPack(FaPackSet.DefaultPackName, new FaUserFolders(Path.Combine(_top, "one")), false, false));
        _origins = new List<CosmosPackOrigin> { new CosmosPackOrigin(FaPackSet.DefaultPackName, null, null) };
        ImageCache cache = new ImageCache(Path.Combine(_top, "image-cache"));
        _fake = new FakeArchive();
        _host = new CosmosPackHost(_packs, _origins, Path.Combine(_top, "fa-cache"), cache, _fake.Client(cache));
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
    public void WithTheFileServerOff_EveryCallSaysSo()
    {
        CosmosPacksController controller = new CosmosPacksController(null, Data);
        Assert.That(controller.GetPacks().Result, Is.InstanceOf<NotFoundObjectResult>());
        Assert.That(controller.AddPack(new CosmosPackAddRequest()).Result, Is.InstanceOf<NotFoundObjectResult>());
        ArchiveController archive = new ArchiveController(null, Data);
        Assert.That(archive.Search("x", CancellationToken.None).GetAwaiter().GetResult().Result, Is.InstanceOf<NotFoundObjectResult>());
    }

    [Test]
    public void AddAFolder_IsServedAtOnce_AndSaved_AndASecondWithTheSameNameIs409()
    {
        CosmosPacksController controller = Controller();
        List<CosmosPackDto> list = Packs(controller.AddPack(new CosmosPackAddRequest { Folder = Path.Combine(_top, "two"), NameOverride = "pack-two", Security = true }));

        Assert.That(list.Count, Is.EqualTo(2));
        Assert.That(list[1].Name, Is.EqualTo("PACK-TWO"));
        Assert.That(list[1].Kind, Is.EqualTo("folder"));
        Assert.That(list[1].Security, Is.True);
        Assert.That(list[1].Saved, Is.True);
        Assert.That(list[0].IsDefault, Is.True);
        Assert.That(list[0].Saved, Is.False, "the single pack is not in the Packs list");
        Assert.That(_packs.ForUser("PACK-TWO", "SYSTEM", out _), Is.Not.Null, "the file server serves it at once");

        XmsgNodeServerConfiguration saved = Saved();
        Assert.That(saved.Packs.Count, Is.EqualTo(1));
        Assert.That(saved.Packs[0].NameOverride, Is.EqualTo("pack-two"));
        Assert.That(saved.Packs[0].Security, Is.True);

        ActionResult<ApiResponse<List<CosmosPackDto>>> again = controller.AddPack(new CosmosPackAddRequest { Folder = Path.Combine(_top, "one"), NameOverride = "PACK-TWO" });
        ConflictObjectResult conflict = (ConflictObjectResult)again.Result!;
        Assert.That(((ApiResponse<List<CosmosPackDto>>)conflict.Value!).Error!.Message, Does.Contain("PACK-TWO"));

        Assert.That(controller.AddPack(new CosmosPackAddRequest { Folder = Path.Combine(_top, "one") }).Result, Is.InstanceOf<BadRequestObjectResult>(), "a folder needs a name");
        Assert.That(_packs.List().Count, Is.EqualTo(2));
    }

    [Test]
    public void Remove_TakesThePackOffTheServerAndTheFile_AndAnUnknownPackIs404()
    {
        CosmosPacksController controller = Controller();
        Packs(controller.AddPack(new CosmosPackAddRequest { Folder = Path.Combine(_top, "two"), NameOverride = "PACK-TWO" }));

        List<CosmosPackDto> list = Packs(controller.RemovePack("pack-two"));
        Assert.That(list.Count, Is.EqualTo(1));
        Assert.That(_packs.Find("PACK-TWO"), Is.Null);
        Assert.That(Saved().Packs.Count, Is.EqualTo(0));
        Assert.That(controller.RemovePack("PACK-TWO").Result, Is.InstanceOf<NotFoundObjectResult>());
    }

    [Test]
    public void Rename_ChangesTheLiveName_AndIsSaved_AndATakenNameIs409()
    {
        CosmosPacksController controller = Controller();
        Packs(controller.AddPack(new CosmosPackAddRequest { Folder = Path.Combine(_top, "two"), NameOverride = "PACK-TWO" }));

        Packs(controller.RenamePack("PACK-TWO", new CosmosPackRenameRequest { NewName = "games" }));
        Assert.That(_packs.Find("PACK-TWO"), Is.Null);
        Assert.That(_packs.Find("GAMES"), Is.Not.Null);
        Assert.That(Saved().Packs[0].NameOverride, Is.EqualTo("GAMES"));

        Assert.That(controller.RenamePack("GAMES", new CosmosPackRenameRequest { NewName = "pack-one" }).Result, Is.InstanceOf<ConflictObjectResult>());
        Assert.That(controller.RenamePack("NOPE", new CosmosPackRenameRequest { NewName = "X" }).Result, Is.InstanceOf<NotFoundObjectResult>());

        // The single pack can be renamed too; it lasts until the server stops and is not saved.
        List<CosmosPackDto> list = Packs(controller.RenamePack("PACK-ONE", new CosmosPackRenameRequest { NewName = "MAIN" }));
        Assert.That(list[0].Name, Is.EqualTo("MAIN"));
        Assert.That(list[0].IsDefault, Is.True);
        Assert.That(Saved().Packs.Count, Is.EqualTo(1));
    }

    [Test]
    public void ReadOnly_RefusesChangesOnTheLiveServer_AndOffAgainAllowsThem()
    {
        CosmosPacksController controller = Controller();

        // Added read-only: the folder is opened read-only, so making it writable must open it again.
        Packs(controller.AddPack(new CosmosPackAddRequest { Folder = Path.Combine(_top, "two"), NameOverride = "PACK-TWO", ReadOnly = true }));
        Assert.That(_packs.ForUser("PACK-TWO", "SYSTEM", out _)!.Create("OLD:SYMB", out _), Is.Not.EqualTo(FaStoreStatus.Ok));
        Packs(controller.SetReadOnly("PACK-TWO", new CosmosPackReadOnlyRequest { ReadOnly = false }));
        Assert.That(Saved().Packs[0].ReadOnly, Is.False);
        Assert.That(_packs.ForUser("PACK-TWO", "SYSTEM", out _)!.Create("OLD:SYMB", out _), Is.EqualTo(FaStoreStatus.Ok));
        File.Delete(Directory.GetFiles(Path.Combine(_top, "two", "SYSTEM"))[0]);

        List<CosmosPackDto> list = Packs(controller.SetReadOnly("PACK-TWO", new CosmosPackReadOnlyRequest { ReadOnly = true }));
        Assert.That(list[1].ReadOnly, Is.True);
        Assert.That(Saved().Packs[0].ReadOnly, Is.True);
        IFaFileStore store = _packs.ForUser("PACK-TWO", "SYSTEM", out _)!;
        Assert.That(store.Create("NEW:SYMB", out _), Is.Not.EqualTo(FaStoreStatus.Ok));
        Assert.That(Directory.GetFileSystemEntries(Path.Combine(_top, "two", "SYSTEM")), Is.Empty, "nothing reached the disk");

        Packs(controller.SetReadOnly("PACK-TWO", new CosmosPackReadOnlyRequest { ReadOnly = false }));
        store = _packs.ForUser("PACK-TWO", "SYSTEM", out _)!;
        Assert.That(store.Create("NEW:SYMB", out _), Is.EqualTo(FaStoreStatus.Ok));
    }

    [Test]
    public void Security_IsTurnedOnAndOff_OnTheLiveServer()
    {
        CosmosPacksController controller = Controller();
        Directory.CreateDirectory(Path.Combine(_top, "one", "GUEST"));
        Assert.That(_packs.ForUser("PACK-ONE", "GUEST", out _), Is.Not.Null);

        List<CosmosPackDto> list = Packs(controller.SetSecurity("PACK-ONE", new CosmosPackSecurityRequest { Security = true }));
        Assert.That(list[0].Security, Is.True);
        Assert.That(_packs.ForUser("PACK-ONE", "GUEST", out _), Is.Null, "GUEST is not in the user list");
        Assert.That(_packs.ForUser("PACK-ONE", "SYSTEM", out _), Is.Not.Null);

        Packs(controller.SetSecurity("PACK-ONE", new CosmosPackSecurityRequest { Security = false }));
        Assert.That(_packs.ForUser("PACK-ONE", "GUEST", out _), Is.Not.Null);
    }

    [Test]
    public void ArchiveSearch_CarriesEveryField()
    {
        byte[] content = new byte[] { 1, 2, 3 };
        _fake.Add("img-1", "ND-COBOL", "cobol_disk", "COBOL-100", content);
        _fake.Add("img-2", "PASCAL", "pascal_disk", "", new byte[] { 4, 5 });
        ArchiveController controller = new ArchiveController(CosmosPackHostSlot.Fixed(_host), Data);

        ActionResult<ApiResponse<List<ArchiveImageDto>>> result = controller.Search("cobol", CancellationToken.None).GetAwaiter().GetResult();
        List<ArchiveImageDto> found = ((ApiResponse<List<ArchiveImageDto>>)((OkObjectResult)result.Result!).Value!).Data!;
        Assert.That(found.Count, Is.EqualTo(1));
        Assert.That(found[0].Md5, Is.EqualTo(Md5(content)));
        Assert.That(found[0].Id, Is.EqualTo("img-1"));
        Assert.That(found[0].PackName, Is.EqualTo("ND-COBOL"));
        Assert.That(found[0].ImageName, Is.EqualTo("cobol_disk"));
        Assert.That(found[0].Product, Is.EqualTo("COBOL-100"));
        Assert.That(found[0].SizeBytes, Is.EqualTo(3));
        Assert.That(found[0].Kind, Is.EqualTo("floppy"));
    }

    [Test]
    public void ArchiveMount_UnknownMd5Is404_AMountIsReadOnlyAndSaved_AndTheSameNameAgainIs409()
    {
        if (Floppy == null || !File.Exists(Floppy))
        {
            Assert.Ignore("Test image not found: " + Floppy);
        }

        // The catalogue is read once, on first use, so the image is listed before the first call.
        byte[] content = File.ReadAllBytes(Floppy!);
        string md5 = Md5(content);
        _fake.Add("img-1", "ARCHIVE-PACK", "floppy", "", content);
        ArchiveController controller = new ArchiveController(CosmosPackHostSlot.Fixed(_host), Data);
        Assert.That(controller.Mount("00000000000000000000000000000000", null).Result, Is.InstanceOf<NotFoundObjectResult>());

        List<CosmosPackDto> list = Packs(controller.Mount(md5, new ArchiveMountRequest()));
        Assert.That(list.Count, Is.EqualTo(2));
        Assert.That(list[1].Name, Is.EqualTo("ARCHIVE-PACK"));
        Assert.That(list[1].Kind, Is.EqualTo("archive"));
        Assert.That(list[1].Source, Is.EqualTo(md5));
        Assert.That(list[1].ReadOnly, Is.True);
        Assert.That(list[1].AlwaysReadOnly, Is.True);
        Assert.That(Saved().Packs[0].ArchiveMd5, Is.EqualTo(md5));

        CosmosPacksController packs = Controller();
        Assert.That(packs.SetReadOnly("ARCHIVE-PACK", new CosmosPackReadOnlyRequest { ReadOnly = false }).Result, Is.InstanceOf<BadRequestObjectResult>());
        Assert.That(_packs.Find("ARCHIVE-PACK")!.ReadOnly, Is.True);

        Assert.That(controller.Mount(md5, new ArchiveMountRequest()).Result, Is.InstanceOf<ConflictObjectResult>());
        List<CosmosPackDto> two = Packs(controller.Mount(md5, new ArchiveMountRequest { NameOverride = "COPY" }));
        Assert.That(two.Count, Is.EqualTo(3));
    }

    private string Data => Path.Combine(_top, "data");

    private CosmosPacksController Controller()
    {
        return new CosmosPacksController(CosmosPackHostSlot.Fixed(_host), Data);
    }

    private XmsgNodeServerConfiguration Saved()
    {
        return ProtocolConfigurationLoader.ReadSettingsFile(
            Data, ProtocolConfigurationLoader.XmsgNodeConfigurationFileName, XmsgNodeServerConfiguration.GetDefault);
    }

    private static List<CosmosPackDto> Packs(ActionResult<ApiResponse<List<CosmosPackDto>>> result)
    {
        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>(), () => ((ObjectResult)result.Result!).Value is ApiResponse<List<CosmosPackDto>> r ? r.Error?.Message ?? string.Empty : string.Empty);
        return ((ApiResponse<List<CosmosPackDto>>)((OkObjectResult)result.Result!).Value!).Data!;
    }

    private static string Md5(byte[] data)
    {
        return Convert.ToHexString(MD5.HashData(data)).ToLowerInvariant();
    }

    // Serves a catalogue and .img.gz files the way the archive lays them out.
    private sealed class FakeArchive : HttpMessageHandler
    {
        private readonly Dictionary<string, byte[]> _files = new Dictionary<string, byte[]>();
        private readonly System.Text.StringBuilder _catalogue = new System.Text.StringBuilder("[");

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
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(_catalogue.ToString() + "]") });
            }

            if (_files.TryGetValue(path, out byte[]? content))
            {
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
