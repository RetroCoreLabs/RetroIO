//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Moq;
using RetroIO.Identity;
using RetroIO.Management.Api.Controllers;
using RetroIO.Management.Contracts;
using RetroIO.Server.Core.FileSystem;
using RetroIO.Server.Hosting;
using RetroIO.Server.Hosting.Configuration;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;
using RetroIO.Storage.Ndfs.Creation;
using RetroIO.Storage.Ndfs.Drivers;
using RetroIO.Storage.Ndfs.FileSystems;
using RetroIO.Storage.Ndfs.Security;
using RetroIO.Storage.Providers;

namespace RetroIO.Management.Api.Tests.Controllers;

/// <summary>
/// The rights endpoints: reading an entry gives the three levels and the lock, a change needs an
/// administrator and goes through the rights layer, an unknown storage is 404, rights on a SINTRAN disk image
/// are written into the file's access word there, and a ninth friend is refused.
/// </summary>
[TestFixture]
public class RightsControllerTests
{
    private string _top = null!;
    private string _data = null!;
    private string _root = null!;
    private RightsCheckingFileSystemBackend _shared = null!;

    [SetUp]
    public void SetUp()
    {
        _top = Path.Combine(Path.GetTempPath(), "retroio-rights-api-" + Guid.NewGuid().ToString("N"));
        _data = Path.Combine(_top, "data");
        _root = Path.Combine(_top, "served");
        Directory.CreateDirectory(_data);
        Directory.CreateDirectory(Path.Combine(_root, "home", "bob"));

        // TNFS and Econet serve the same folder, so the top of the shared storage is that folder.
        TnfsServerConfiguration tnfs = TnfsServerConfiguration.GetDefault();
        tnfs.RootDirectory = _root;
        ProtocolConfigurationLoader.SaveSettingsFile(_data, ProtocolConfigurationLoader.TnfsConfigurationFileName, tnfs);
        EconetServerConfiguration econet = EconetServerConfiguration.GetDefault();
        econet.RootDirectory = _root;
        ProtocolConfigurationLoader.SaveSettingsFile(_data, ProtocolConfigurationLoader.EconetConfigurationFileName, econet);

        StorageFolderSettings settings = new StorageFolderSettings { HomeFolderPattern = "home/{user}", CheckRights = true };
        _shared = new RightsCheckingFileSystemBackend(new LocalFileSystemBackend(), settings, null);
        File.WriteAllBytes(Path.Combine(_root, "home", "bob", "notes.txt"), new byte[] { 1 });
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_top))
        {
            Directory.Delete(_top, true);
        }
    }

    private RightsController Make(bool admin)
    {
        RightsController controller = new RightsController(_shared, null, null, _data, null);
        if (admin)
        {
            ClaimsIdentity identity = new ClaimsIdentity(new[]
            {
                new Claim(ManagementAuth.UserIdClaim, Guid.NewGuid().ToString()),
                new Claim(ClaimTypes.Name, "admin"),
                new Claim(ManagementAuth.AdminClaim, "true"),
            }, "test");
            controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) } };
        }

        return controller;
    }

    private void Store(string relative, string key, object value)
    {
        string full = Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));
        IDictionary<string, object> bag = _shared.GetObjectProperties(SystemSecurityContext.Instance, full) ?? new Dictionary<string, object>();
        bag[key] = value;
        _shared.SetObjectProperties(SystemSecurityContext.Instance, full, bag);
    }

    private static T Data<T>(ActionResult<ApiResponse<T>> result)
    {
        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>(), "the call was refused");
        return ((ApiResponse<T>)((OkObjectResult)result.Result!).Value!).Data!;
    }

    private static int Status<T>(ActionResult<ApiResponse<T>> result)
    {
        Assert.That(result.Result, Is.InstanceOf<ObjectResult>());
        return ((ObjectResult)result.Result!).StatusCode ?? 0;
    }

    /// <summary>
    /// Get gives the owner (from the home folder), each level as letters, the lock and where it came from.
    /// </summary>
    [Test]
    public void Get_ReturnsTheLevelsAndTheLock()
    {
        FileRights stored = FileRights.Pack(
            FileRightBits.Read | FileRightBits.Write | FileRightBits.Directory,
            FileRightBits.Read | FileRightBits.Append,
            FileRightBits.Common,
            true);
        Store("home/bob/notes.txt", FileRights.PropertyKey, (int)stored.Word);

        FileRightsDto rights = Data(Make(true).GetEntry("shared", "home/bob/notes.txt"));

        Assert.That(rights.Owner, Is.EqualTo("bob"));
        Assert.That(rights.OwnerRights, Is.EqualTo("RWD"));
        Assert.That(rights.FriendRights, Is.EqualTo("RA"));
        Assert.That(rights.OtherRights, Is.EqualTo("C"));
        Assert.That(rights.Locked, Is.True);
        Assert.That(rights.Source, Is.EqualTo("stored"));
    }

    /// <summary>
    /// A file with nothing stored shows the SINTRAN defaults; the folder listing shows its summary.
    /// </summary>
    [Test]
    public void List_ShowsEachEntryWithOwnerAndSummary()
    {
        RightsFolderDto folder = Data(Make(true).GetFolder("shared", "home/bob"));

        Assert.That(folder.CheckingRights, Is.True);
        Assert.That(folder.Entries.Count, Is.EqualTo(1));
        Assert.That(folder.Entries[0].Name, Is.EqualTo("notes.txt"));
        Assert.That(folder.Entries[0].Path, Is.EqualTo("home/bob/notes.txt"));
        Assert.That(folder.Entries[0].IsDirectory, Is.False);
        Assert.That(folder.Entries[0].Owner, Is.EqualTo("bob"));
        Assert.That(folder.Entries[0].Summary, Is.EqualTo("RWACD/RWA/R"));
    }

    /// <summary>
    /// A change from a caller that is not an administrator is refused and nothing is stored.
    /// </summary>
    [Test]
    public async Task Put_NeedsAdmin()
    {
        FileRightsDto change = new FileRightsDto { Owner = "bob", OwnerRights = "R", FriendRights = string.Empty, OtherRights = string.Empty };

        ActionResult<ApiResponse<FileRightsDto>> refused = await Make(false).PutEntry("shared", "home/bob/notes.txt", change);

        Assert.That(Status(refused), Is.EqualTo(403));
        Assert.That(Data(Make(true).GetEntry("shared", "home/bob/notes.txt")).Source, Is.EqualTo("default"));
    }

    /// <summary>
    /// An administrator's change is stored through the rights layer and read back the same.
    /// </summary>
    [Test]
    public async Task Put_AsAdmin_StoresTheRightsAndTheOwner()
    {
        FileRightsDto change = new FileRightsDto { Owner = "eve", OwnerRights = "rwacd", FriendRights = "R", OtherRights = "-", Locked = true };

        FileRightsDto saved = Data(await Make(true).PutEntry("shared", "home/bob/notes.txt", change));

        Assert.That(saved.Owner, Is.EqualTo("eve"));
        Assert.That(saved.OwnerRights, Is.EqualTo("RWACD"));
        Assert.That(saved.FriendRights, Is.EqualTo("R"));
        Assert.That(saved.OtherRights, Is.EqualTo(string.Empty));
        Assert.That(saved.Locked, Is.True);
        Assert.That(saved.Source, Is.EqualTo("stored"));
    }

    /// <summary>
    /// Letters other than R W A C D are refused.
    /// </summary>
    [Test]
    public async Task Put_WithAnUnknownLetter_Gives400()
    {
        FileRightsDto change = new FileRightsDto { OwnerRights = "RX" };

        Assert.That(Status(await Make(true).PutEntry("shared", "home/bob/notes.txt", change)), Is.EqualTo(400));
    }

    // A SINTRAN disk image with BOB's file DATA:SYMB, its access word PUBLIC none, FRIEND R, OWN RWACD.
    private string MakeSintranImage()
    {
        string image = Path.Combine(_top, "pack.img");
        NdfsImageCreator.CreateImageFromTemplate(image, NdfsImageTemplate.Floppy360KB, directoryName: "RIGHTS", bootLoaderType: NdfsBootLoaderType.Floppy);
        using (NdfsDriver driver = new NdfsDriver())
        {
            driver.Mount(new FileStream(image, FileMode.Open, FileAccess.ReadWrite), readOnly: false);
            driver.CreateDirectory("/BOB");
            INdfsFileSystem fs = driver.GetFileSystem()!;
            fs.WriteFile("BOB/DATA:SYMB", System.Text.Encoding.ASCII.GetBytes("HELLO\r\n"));
            fs.SetFileAccess("BOB/DATA:SYMB", SintranAccessForm.ApplyAccessTriple(fs.GetFileAccess("BOB/DATA:SYMB"), "N,R,RWACD"));
        }

        return image;
    }

    // Changes the rights of BOB's file on a SINTRAN image through the API, served as "mount:pack", then
    // reads the access word back from the image with a fresh opening of it.
    private async Task<(ActionResult<ApiResponse<FileRightsDto>> Result, ushort WordBefore, ushort WordAfter)> PutOnSintranImage(FileRightsDto change)
    {
        string image = MakeSintranImage();
        NdfsDriver driver = new NdfsDriver();
        driver.Mount(new FileStream(image, FileMode.Open, FileAccess.ReadWrite), readOnly: false);
        ushort before = driver.GetFileSystem()!.GetFileAccess("BOB/DATA:SYMB");
        ActionResult<ApiResponse<FileRightsDto>> result;
        using (DriverFileSource source = new DriverFileSource(driver, "pack", image, false, driver))
        {
            FileSourceFileSystemBackend pack = new FileSourceFileSystemBackend(source, string.Empty, Path.Combine(_top, "temp"));
            StorageFolderSettings settings = new StorageFolderSettings { HomeFolderPattern = "{user}", CheckRights = true };
            ServedStorages served = new ServedStorages();
            served.Add("mount:pack", new RightsCheckingFileSystemBackend(pack, settings, null), "/");
            RightsController controller = new RightsController(null, null, null, _data, null, served);
            controller.ControllerContext = Make(true).ControllerContext;
            result = await controller.PutEntry("mount:pack", "BOB/DATA:SYMB", change);
        }

        using NdfsDriver check = new NdfsDriver();
        check.Mount(new FileStream(image, FileMode.Open, FileAccess.Read), readOnly: true);
        ushort after = check.GetFileSystem()!.GetFileAccess("BOB/DATA:SYMB");
        return (result, before, after);
    }

    /// <summary>
    /// Rights on a SINTRAN disk image are saved: they are written into the file's access word in the image.
    /// </summary>
    [Test]
    public async Task Put_OnASintranImage_SavesTheRightsInTheAccessWord()
    {
        // PUBLIC R, FRIEND RW, OWN RWACD.
        FileRightsDto change = new FileRightsDto { OwnerRights = "RWACD", FriendRights = "RW", OtherRights = "R" };

        (ActionResult<ApiResponse<FileRightsDto>> result, ushort before, ushort after) = await PutOnSintranImage(change);

        FileRightsDto saved = Data(result);
        Assert.That(saved.Owner, Is.EqualTo("BOB"));
        Assert.That(saved.FriendRights, Is.EqualTo("RW"));
        Assert.That(saved.OtherRights, Is.EqualTo("R"));
        Assert.That(after, Is.EqualTo(SintranAccessForm.ApplyAccessTriple(before, "R,RW,RWACD")), "the access word in the image");
    }

    /// <summary>
    /// A different owner on a SINTRAN disk image is refused in plain words and the image is not changed:
    /// the image keeps no owner for a file, the owner is the user folder.
    /// </summary>
    [Test]
    public async Task Put_OnASintranImage_ADifferentOwnerIsRefused()
    {
        FileRightsDto change = new FileRightsDto { Owner = "EVE", OwnerRights = "RWACD", FriendRights = "RW", OtherRights = "R" };

        (ActionResult<ApiResponse<FileRightsDto>> result, ushort before, ushort after) = await PutOnSintranImage(change);

        Assert.That(Status(result), Is.EqualTo(409));
        string? message = ((ApiResponse<FileRightsDto>)((ObjectResult)result.Result!).Value!).Error?.Message;
        Assert.That(message, Does.Contain("owner is the user whose folder holds it"));
        Assert.That(after, Is.EqualTo(before), "the image is unchanged");
    }
    /// <summary>
    /// An unknown storage id is 404 for the listing, the read and the change.
    /// </summary>
    [Test]
    public async Task UnknownStorage_Gives404()
    {
        Assert.That(Status(Make(true).GetFolder("mount:nothing", null)), Is.EqualTo(404));
        Assert.That(Status(Make(true).GetEntry("no-such-storage", "x")), Is.EqualTo(404));
        Assert.That(Status(await Make(true).PutEntry("econet-disc:7", "x", new FileRightsDto())), Is.EqualTo(404));
    }

    /// <summary>
    /// A path that leaves the storage is refused.
    /// </summary>
    [Test]
    public void PathOutsideTheStorage_Gives400()
    {
        Assert.That(Status(Make(true).GetFolder("shared", "home/../..")), Is.EqualTo(400));
    }

    /// <summary>
    /// A ninth friend is refused with 400 and the store is not asked to add it.
    /// </summary>
    [Test]
    public async Task NinthFriend_Gives400()
    {
        Guid owner = Guid.NewGuid();
        Guid ninth = Guid.NewGuid();
        RetroFriend[] eight = new RetroFriend[RetroFriend.MaxFriendsPerUser];
        for (int i = 0; i < eight.Length; i++)
        {
            eight[i] = new RetroFriend { UserId = Guid.NewGuid(), Mask = 7 };
        }

        Mock<IRetroIDP> idp = new Mock<IRetroIDP>();
        idp.Setup(x => x.GetUserAsync(owner, It.IsAny<CancellationToken>())).Returns(new ValueTask<RetroUser?>(new RetroUser { UserId = owner, Username = "bob" }));
        idp.Setup(x => x.GetUserAsync(ninth, It.IsAny<CancellationToken>())).Returns(new ValueTask<RetroUser?>(new RetroUser { UserId = ninth, Username = "eve" }));
        idp.Setup(x => x.GetFriendsAsync(owner, It.IsAny<CancellationToken>())).Returns(new ValueTask<RetroFriend[]>(eight));
        UsersController users = new UsersController(idp.Object, new Mock<ILogger<UsersController>>().Object);

        ActionResult<ApiResponse<FriendDto>> result = await users.SetFriend(owner.ToString(), ninth.ToString(), new SetFriendRequest { Rights = "R" });

        Assert.That(Status(result), Is.EqualTo(400));
        idp.Verify(x => x.SetFriendAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<byte>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>
    /// A rights change on an Econet disc the server has open reaches the server at once: the API works on
    /// the server's own opening of the disc, not on a second one whose rights cache the server never sees.
    /// </summary>
    [Test]
    public async Task Put_OnADiscTheServerHasOpen_IsSeenByTheServerAtOnce()
    {
        string discFolder = Path.Combine(_top, "disc0");
        Directory.CreateDirectory(discFolder);
        File.WriteAllBytes(Path.Combine(discFolder, "F"), new byte[] { 1 });
        EconetServerConfiguration econet = EconetServerConfiguration.GetDefault();
        econet.RootDirectory = "/econet-root";
        econet.Discs = new List<EconetDiscConfiguration>
        {
            new EconetDiscConfiguration
            {
                Index = 0,
                AcornName = "AAA",
                Provider = "native",
                Uri = discFolder,
                Folders = new StorageFolderSettings { CheckRights = true },
            },
        };
        ProtocolConfigurationLoader.SaveSettingsFile(_data, ProtocolConfigurationLoader.EconetConfigurationFileName, econet);

        StorageFolderRegistry registry = new StorageFolderRegistry();
        ServedStorages served = new ServedStorages();
        (RetroIO.Storage.Providers.CompositeVfsFileSystemBackend server, ServedSources sources) =
            EconetVfsDiscs.BuildComposite(econet, Path.Combine(_top, "cache"), null, registry, null, served);
        using (sources)
        {
            // Bob reads the file through the server: the defaults let others read, and the server now
            // holds those rights in its cache.
            UserSecurityContext bob = new UserSecurityContext("bob", "bob");
            using (server.OpenFile(bob, "/econet-root/0AAA/F", FileMode.Open, FileAccess.Read))
            {
            }

            RightsController controller = new RightsController(null, null, null, _data, registry, served);
            ClaimsIdentity identity = new ClaimsIdentity(new[]
            {
                new Claim(ManagementAuth.UserIdClaim, Guid.NewGuid().ToString()),
                new Claim(ClaimTypes.Name, "admin"),
                new Claim(ManagementAuth.AdminClaim, "true"),
            }, "test");
            controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) } };

            FileRightsDto change = new FileRightsDto { Owner = "eve", OwnerRights = "RWACD", FriendRights = string.Empty, OtherRights = string.Empty };
            Data(await controller.PutEntry("econet-disc:0", "F", change));

            Assert.Throws<UnauthorizedAccessException>(
                () => server.OpenFile(bob, "/econet-root/0AAA/F", FileMode.Open, FileAccess.Read).Dispose(),
                "the server still reads with the rights from before the change");
        }
    }

    /// <summary>
    /// The friend list shows each friend's user name and letters.
    /// </summary>
    [Test]
    public async Task Friends_AreListedWithNameAndLetters()
    {
        Guid owner = Guid.NewGuid();
        Guid eve = Guid.NewGuid();
        Mock<IRetroIDP> idp = new Mock<IRetroIDP>();
        idp.Setup(x => x.GetUserAsync(owner, It.IsAny<CancellationToken>())).Returns(new ValueTask<RetroUser?>(new RetroUser { UserId = owner, Username = "bob" }));
        idp.Setup(x => x.GetUserAsync(eve, It.IsAny<CancellationToken>())).Returns(new ValueTask<RetroUser?>(new RetroUser { UserId = eve, Username = "eve" }));
        idp.Setup(x => x.GetFriendsAsync(owner, It.IsAny<CancellationToken>())).Returns(new ValueTask<RetroFriend[]>(new[] { new RetroFriend { UserId = eve, Mask = 0x13 } }));
        UsersController users = new UsersController(idp.Object, new Mock<ILogger<UsersController>>().Object);

        List<FriendDto> friends = Data(await users.GetFriends(owner.ToString()));

        Assert.That(friends.Count, Is.EqualTo(1));
        Assert.That(friends[0].Username, Is.EqualTo("eve"));
        Assert.That(friends[0].Rights, Is.EqualTo("RWD"));
    }
}
