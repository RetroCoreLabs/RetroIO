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
using RetroIO.Protocols.Xmsg.Ndfs;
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
            INdfsFileSystem fs = driver.GetFileSystem()!;
            // A new floppy gives SYSTEM every page, so nothing is unreserved. As an operator would on
            // SINTRAN, take SYSTEM's unused pages back first (TAKE-USER-SPACE) so BOB can be given pages
            // for his file (GIVE-USER-SPACE refuses with error 54B otherwise).
            Assert.That(fs.UpdateUserQuota(0, fs.GetUser(0)!.PagesUsed), Is.True);
            driver.CreateDirectory("/BOB");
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
    /// A shared folder uses the owner, other and grants model; grants sent are stored and read back,
    /// grants left out (null) are kept, and an empty list takes them away.
    /// </summary>
    [Test]
    public async Task Grants_OnASharedFolder_AreStoredKeptAndCleared()
    {
        Assert.That(Data(Make(true).GetFolder("shared", "home/bob")).Model, Is.EqualTo(RightsModelNames.OwnerOtherGrants));
        FileRightsDto change = new FileRightsDto
        {
            OwnerRights = "RWACD",
            OtherRights = "R",
            Grants = new List<RightsGrantDto>
            {
                new RightsGrantDto { Kind = "user", Name = "eve", Rights = "rw" },
                new RightsGrantDto { Kind = "group", Name = "staff", Rights = "R" },
            },
        };

        FileRightsDto saved = Data(await Make(true).PutEntry("shared", "home/bob/notes.txt", change));

        Assert.That(saved.Model, Is.EqualTo(RightsModelNames.OwnerOtherGrants));
        Assert.That(saved.Grants!.Count, Is.EqualTo(2));
        Assert.That(saved.Grants[0].Kind, Is.EqualTo("user"));
        Assert.That(saved.Grants[0].Name, Is.EqualTo("eve"));
        Assert.That(saved.Grants[0].Rights, Is.EqualTo("RW"));
        Assert.That(saved.Grants[1].Kind, Is.EqualTo("group"));

        change.Grants = null;
        change.OtherRights = string.Empty;
        Assert.That(Data(await Make(true).PutEntry("shared", "home/bob/notes.txt", change)).Grants!.Count, Is.EqualTo(2), "left out: kept");

        change.Grants = new List<RightsGrantDto>();
        Assert.That(Data(await Make(true).PutEntry("shared", "home/bob/notes.txt", change)).Grants!.Count, Is.EqualTo(0), "empty: cleared");
    }

    /// <summary>
    /// A grant with a bad kind or bad letters is refused with 400.
    /// </summary>
    [Test]
    public async Task Grant_WithABadKind_Gives400()
    {
        FileRightsDto change = new FileRightsDto { OwnerRights = "RWACD", Grants = new List<RightsGrantDto> { new RightsGrantDto { Kind = "robot", Name = "x", Rights = "R" } } };

        Assert.That(Status(await Make(true).PutEntry("shared", "home/bob/notes.txt", change)), Is.EqualTo(400));
    }

    /// <summary>
    /// A SINTRAN disk image uses the Norsk Data model: a grant there is refused with 409 in plain words
    /// and the image is not changed.
    /// </summary>
    [Test]
    public async Task Grant_OnASintranImage_IsRefused()
    {
        FileRightsDto change = new FileRightsDto
        {
            OwnerRights = "RWACD",
            FriendRights = "RW",
            OtherRights = "R",
            Grants = new List<RightsGrantDto> { new RightsGrantDto { Kind = "user", Name = "EVE", Rights = "R" } },
        };

        (ActionResult<ApiResponse<FileRightsDto>> result, ushort before, ushort after) = await PutOnSintranImage(change);

        Assert.That(Status(result), Is.EqualTo(409));
        string? message = ((ApiResponse<FileRightsDto>)((ObjectResult)result.Result!).Value!).Error?.Message;
        Assert.That(message, Does.Contain("owner, friend and other only"));
        Assert.That(after, Is.EqualTo(before), "the image is unchanged");
    }

    /// <summary>
    /// A rights read on a SINTRAN disk image says it uses the Norsk Data model, with no grants.
    /// </summary>
    [Test]
    public async Task Read_OnASintranImage_SaysNorskData()
    {
        (ActionResult<ApiResponse<FileRightsDto>> result, _, _) = await PutOnSintranImage(new FileRightsDto { OwnerRights = "RWACD", FriendRights = "R" });

        FileRightsDto saved = Data(result);
        Assert.That(saved.Model, Is.EqualTo(RightsModelNames.NorskData));
        Assert.That(saved.Grants!.Count, Is.EqualTo(0));
    }

    /// <summary>
    /// A group can be put on a friend list; the friend line says it is a group, and the user store's
    /// group call is used, not the user one.
    /// </summary>
    [Test]
    public async Task GroupFriend_IsStoredAndShownAsAGroup()
    {
        Guid owner = Guid.NewGuid();
        Guid staff = Guid.NewGuid();
        Mock<IRetroIDP> idp = new Mock<IRetroIDP>();
        idp.Setup(x => x.GetUserAsync(owner, It.IsAny<CancellationToken>())).Returns(new ValueTask<RetroUser?>(new RetroUser { UserId = owner, Username = "bob" }));
        idp.Setup(x => x.GetUserAsync(staff, It.IsAny<CancellationToken>())).Returns(new ValueTask<RetroUser?>((RetroUser?)null));
        idp.Setup(x => x.GetGroupAsync(staff, It.IsAny<CancellationToken>())).Returns(new ValueTask<RetroGroup?>(new RetroGroup { GroupId = staff, GroupName = "staff" }));
        idp.Setup(x => x.GetFriendsAsync(owner, It.IsAny<CancellationToken>())).Returns(new ValueTask<RetroFriend[]>(Array.Empty<RetroFriend>()));
        idp.Setup(x => x.SetGroupFriendAsync(owner, staff, It.IsAny<byte>(), It.IsAny<CancellationToken>())).Returns(new ValueTask<bool>(true));
        UsersController users = new UsersController(idp.Object, new Mock<ILogger<UsersController>>().Object);

        FriendDto saved = Data(await users.SetFriend(owner.ToString(), staff.ToString(), new SetFriendRequest { Rights = "R" }));

        Assert.That(saved.Kind, Is.EqualTo("group"));
        Assert.That(saved.GroupName, Is.EqualTo("staff"));
        Assert.That(saved.GroupId, Is.EqualTo(staff.ToString()));
        idp.Verify(x => x.SetFriendAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<byte>(), It.IsAny<CancellationToken>()), Times.Never);

        idp.Setup(x => x.GetFriendsAsync(owner, It.IsAny<CancellationToken>())).Returns(new ValueTask<RetroFriend[]>(new[] { new RetroFriend { GroupId = staff, Mask = 1 } }));
        List<FriendDto> listed = Data(await users.GetFriends(owner.ToString()));
        Assert.That(listed[0].Kind, Is.EqualTo("group"));
        Assert.That(listed[0].GroupName, Is.EqualTo("staff"));
        Assert.That(listed[0].Rights, Is.EqualTo("R"));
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
    /// A rights change on the mounts.json volume the XMSG file server serves (mount: and the volume id)
    /// reaches the running file server at its next file open, with no restart: the API works on the file
    /// server's own opening, not on a second one whose rights cache the server never sees.
    /// </summary>
    [Test]
    public async Task Put_OnTheVolumeTheXmsgFileServerServes_IsSeenAtTheNextOpen()
    {
        string volumeFolder = Path.Combine(_top, "xmsg-volume");
        Directory.CreateDirectory(Path.Combine(volumeFolder, "BOB"));
        File.WriteAllBytes(Path.Combine(volumeFolder, "BOB", "F"), new byte[] { 1 });
        UnifiedMountEntry volume = new UnifiedMountEntry
        {
            VolumeId = "vol",
            ProviderType = "native",
            SourceUri = volumeFolder,
            Folders = new StorageFolderSettings { CheckRights = true },
        };
        UnifiedMountConfig mounts = new UnifiedMountConfig();
        mounts.Mounts.Add(volume);
        UnifiedMountConfigStore.Save(mounts, Path.Combine(_data, "mounts.json"));
        XmsgNodeServerConfiguration node = new XmsgNodeServerConfiguration { FileServerEnabled = true, FileServerMountRef = "vol" };

        StorageFolderRegistry registry = new StorageFolderRegistry();
        ServedStorages served = new ServedStorages();
        FaPackSet? packs = XmsgFileServerStore.BuildPacks(
            node, Path.Combine(_top, "fa-cache"), mounts.Mounts, null, null, null, registry, null, served, out IDisposable? keepOpen);
        using (keepOpen)
        {
            FaUserFolders folders = packs!.Find(FaPackSet.DefaultPackName)!.Folders;
            IFileSystemBackend server = folders.Backend!;
            string file = server.CombinePath(server.CombinePath(folders.Root, "BOB"), "F");

            // ALICE reads BOB's file through the server: the defaults let others read, and the server now
            // holds those rights in its cache.
            UserSecurityContext alice = new UserSecurityContext("ALICE", "ALICE");
            using (server.OpenFile(alice, file, FileMode.Open, FileAccess.Read))
            {
            }

            RightsController controller = new RightsController(null, null, null, _data, registry, served);
            controller.ControllerContext = Make(true).ControllerContext;
            FileRightsDto change = new FileRightsDto { Owner = "BOB", OwnerRights = "RWACD", FriendRights = string.Empty, OtherRights = string.Empty };
            Data(await controller.PutEntry("mount:vol", "BOB/F", change));

            Assert.Throws<UnauthorizedAccessException>(
                () => server.OpenFile(alice, file, FileMode.Open, FileAccess.Read).Dispose(),
                "the running file server still reads with the rights from before the change");
        }
    }

    /// <summary>
    /// A rights change on a mounts.json volume an Econet disc is made from, named as the volume (mount: and
    /// the volume id), reaches the running Econet server at once, as a change named as the disc does.
    /// </summary>
    [Test]
    public async Task Put_OnTheVolumeAnEconetDiscIsMadeFrom_IsSeenByTheServerAtOnce()
    {
        string volumeFolder = Path.Combine(_top, "disc-volume");
        Directory.CreateDirectory(volumeFolder);
        File.WriteAllBytes(Path.Combine(volumeFolder, "F"), new byte[] { 1 });
        UnifiedMountConfig mounts = new UnifiedMountConfig();
        mounts.Mounts.Add(new UnifiedMountEntry
        {
            VolumeId = "dvol",
            ProviderType = "native",
            SourceUri = volumeFolder,
            Folders = new StorageFolderSettings { CheckRights = true },
        });
        UnifiedMountConfigStore.Save(mounts, Path.Combine(_data, "mounts.json"));
        EconetServerConfiguration econet = EconetServerConfiguration.GetDefault();
        econet.RootDirectory = "/econet-root";
        econet.Discs = new List<EconetDiscConfiguration>
        {
            new EconetDiscConfiguration { Index = 0, AcornName = "AAA", MountRef = "dvol" },
        };
        ProtocolConfigurationLoader.SaveSettingsFile(_data, ProtocolConfigurationLoader.EconetConfigurationFileName, econet);

        StorageFolderRegistry registry = new StorageFolderRegistry();
        ServedStorages served = new ServedStorages();
        (RetroIO.Storage.Providers.CompositeVfsFileSystemBackend server, ServedSources sources) =
            EconetVfsDiscs.BuildComposite(econet, Path.Combine(_top, "cache"), mounts.Mounts, registry, null, served);
        using (sources)
        {
            UserSecurityContext bob = new UserSecurityContext("bob", "bob");
            using (server.OpenFile(bob, "/econet-root/0AAA/F", FileMode.Open, FileAccess.Read))
            {
            }

            RightsController controller = new RightsController(null, null, null, _data, registry, served);
            controller.ControllerContext = Make(true).ControllerContext;
            FileRightsDto change = new FileRightsDto { Owner = "eve", OwnerRights = "RWACD", FriendRights = string.Empty, OtherRights = string.Empty };
            Data(await controller.PutEntry("mount:dvol", "F", change));

            Assert.Throws<UnauthorizedAccessException>(
                () => server.OpenFile(bob, "/econet-root/0AAA/F", FileMode.Open, FileAccess.Read).Dispose(),
                "the server still reads with the rights from before the change");
        }
    }

    /// <summary>
    /// The XMSG file server and an Econet disc both made from one mounts.json volume: a rights change made
    /// through the management API (mount: and the volume id) is seen by BOTH running servers at their next
    /// open. The rights live once, on the volume; each server's rights check keeps its own copy of them,
    /// and every copy must forget the old rights, not only the one the change went through.
    /// </summary>
    [Test]
    public async Task Put_OnAVolumeTwoServersServe_IsSeenByBothAtTheNextOpen()
    {
        string volumeFolder = Path.Combine(_top, "two-server-volume");
        Directory.CreateDirectory(Path.Combine(volumeFolder, "BOB"));
        File.WriteAllBytes(Path.Combine(volumeFolder, "BOB", "F"), new byte[] { 1 });
        UnifiedMountConfig mounts = new UnifiedMountConfig();
        mounts.Mounts.Add(new UnifiedMountEntry
        {
            VolumeId = "both",
            ProviderType = "native",
            SourceUri = volumeFolder,
            Folders = new StorageFolderSettings { CheckRights = true },
        });
        UnifiedMountConfigStore.Save(mounts, Path.Combine(_data, "mounts.json"));
        XmsgNodeServerConfiguration node = new XmsgNodeServerConfiguration { FileServerEnabled = true, FileServerMountRef = "both" };
        EconetServerConfiguration econet = EconetServerConfiguration.GetDefault();
        econet.RootDirectory = "/econet-root";
        econet.Discs = new List<EconetDiscConfiguration>
        {
            new EconetDiscConfiguration { Index = 0, AcornName = "AAA", MountRef = "both" },
        };
        ProtocolConfigurationLoader.SaveSettingsFile(_data, ProtocolConfigurationLoader.EconetConfigurationFileName, econet);

        // One registry and one list of served storages for the host, as RetroServer makes them.
        StorageFolderRegistry registry = new StorageFolderRegistry();
        ServedStorages served = new ServedStorages();
        FaPackSet? packs = XmsgFileServerStore.BuildPacks(
            node, Path.Combine(_top, "fa-cache2"), mounts.Mounts, null, null, null, registry, null, served, out IDisposable? keepOpen);
        (RetroIO.Storage.Providers.CompositeVfsFileSystemBackend econetServer, ServedSources sources) =
            EconetVfsDiscs.BuildComposite(econet, Path.Combine(_top, "cache2"), mounts.Mounts, registry, null, served);
        using (keepOpen)
        using (sources)
        {
            FaUserFolders folders = packs!.Find(FaPackSet.DefaultPackName)!.Folders;
            IFileSystemBackend xmsgServer = folders.Backend!;
            string xmsgFile = xmsgServer.CombinePath(xmsgServer.CombinePath(folders.Root, "BOB"), "F");
            const string EconetFile = "/econet-root/0AAA/BOB/F";

            // ALICE reads BOB's file through both servers: the defaults let others read, and each server
            // now holds those rights in its own cache.
            UserSecurityContext alice = new UserSecurityContext("ALICE", "ALICE");
            using (xmsgServer.OpenFile(alice, xmsgFile, FileMode.Open, FileAccess.Read))
            {
            }

            using (econetServer.OpenFile(alice, EconetFile, FileMode.Open, FileAccess.Read))
            {
            }

            RightsController controller = new RightsController(null, null, null, _data, registry, served);
            controller.ControllerContext = Make(true).ControllerContext;
            FileRightsDto change = new FileRightsDto { Owner = "BOB", OwnerRights = "RWACD", FriendRights = string.Empty, OtherRights = string.Empty };
            Data(await controller.PutEntry("mount:both", "BOB/F", change));

            Assert.Throws<UnauthorizedAccessException>(
                () => xmsgServer.OpenFile(alice, xmsgFile, FileMode.Open, FileAccess.Read).Dispose(),
                "the XMSG file server still reads with the rights from before the change");
            Assert.Throws<UnauthorizedAccessException>(
                () => econetServer.OpenFile(alice, EconetFile, FileMode.Open, FileAccess.Read).Dispose(),
                "the Econet server still reads with the rights from before the change");
        }
    }

    /// <summary>
    /// A COSMOS pack is a storage of the rights endpoints, by cosmos-pack: and its name or by its bare
    /// name, and a change made there is the one the running file server judges with: once BOB's file has
    /// no public rights, ALICE is refused it with not read access.
    /// </summary>
    [Test]
    public async Task ACosmosPack_IsAStorage_AndAChangeReachesTheRunningFileServer()
    {
        string folder = Path.Combine(_top, "cosmos");
        Directory.CreateDirectory(Path.Combine(folder, "BOB"));
        File.WriteAllText(Path.Combine(folder, "BOB", "S.SYMB"), "secret");
        XmsgPackSetting setting = new XmsgPackSetting { Folder = folder, NameOverride = "PACK-ONE", Security = true };
        ImageCache cache = new ImageCache(Path.Combine(_top, "image-cache"));
        XmsgFileServerStore.DisposeAll owned = new XmsgFileServerStore.DisposeAll();
        FaPack pack = XmsgFileServerStore.OpenPack(setting, 0, Path.Combine(_top, "fa-cache"), cache, null, null, owned, null);
        FaPackSet packs = new FaPackSet(name => true);
        packs.Add(pack);
        List<CosmosPackOrigin> origins = new List<CosmosPackOrigin> { new CosmosPackOrigin(pack.Name, setting, owned) };
        using CosmosPackHost host = new CosmosPackHost(packs, origins, Path.Combine(_top, "fa-cache"), cache, null);
        RightsController controller = new RightsController(null, null, null, _data, null, null, host);
        controller.ControllerContext = Make(true).ControllerContext;

        // Before: the SINTRAN defaults, public R, and ALICE reads the file.
        FileRightsDto before = Data(controller.GetEntry("cosmos-pack:PACK-ONE", "BOB/S.SYMB"));
        Assert.That(before.OtherRights, Is.EqualTo("R"));
        Assert.That(before.Owner, Is.EqualTo("BOB"), "an older file belongs to the user whose folder holds it");
        UserSecurityContext alice = new UserSecurityContext("ALICE", "ALICE");
        IFaFileStore asAlice = packs.ForUser(null, "BOB", alice, out _)!;
        Assert.That(asAlice.Open("S:SYMB", false, out ushort handle), Is.EqualTo(FaStoreStatus.Ok));
        asAlice.Close(handle);

        // The bare pack name is the same storage.
        FileRightsDto change = new FileRightsDto { OwnerRights = "RWACD", FriendRights = "R", OtherRights = string.Empty };
        FileRightsDto saved = Data(await controller.PutEntry("PACK-ONE", "BOB/S.SYMB", change));
        Assert.That(saved.OtherRights, Is.EqualTo(string.Empty));

        Assert.That(asAlice.Open("S:SYMB", false, out _), Is.EqualTo(FaStoreStatus.NoReadAccess), "the running server judges with the change");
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
