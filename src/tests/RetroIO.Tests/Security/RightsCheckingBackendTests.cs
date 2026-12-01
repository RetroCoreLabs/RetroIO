//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using RetroIO.Server.Core.FileSystem;
using RetroIO.Server.Hosting;
using RetroIO.Storage.Core;

namespace RetroIO.Tests.Security;

/// <summary>
/// Tests the rights check that sits in front of the shared storage.
/// </summary>
[TestFixture]
public sealed class RightsCheckingBackendTests
{
    private string _directory = string.Empty;

    [SetUp]
    public void SetUp()
    {
        _directory = Path.Combine(Path.GetTempPath(), "retrofs-rights-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, true);
        }
    }

    [Test]
    public void SharedStorage_IsBehindTheRightsCheck_AndWorksAsBefore_WhenCheckRightsIsFalse()
    {
        ServiceCollection services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["FileSystem:Backend"] = "Local", ["FileSystem:Folders:CheckRights"] = "false", ["FileSystem:Folders:CheckRightsChosen"] = "true" })
            .Build();
        services.AddRetroFileSystemBackend(configuration, _directory, false);
        using ServiceProvider provider = services.BuildServiceProvider();

        IFileSystemBackend backend = provider.GetRequiredService<IFileSystemBackend>();
        Assert.That(backend, Is.InstanceOf<RightsCheckingFileSystemBackend>());

        // Rights are checked by default since 2026-12-01; switched off, another user's write, delete and
        // listing all go through, as they did before the check.
        ISecurityContext someone = new UserSecurityContext("bob", "bob");
        string file = Path.Combine(_directory, "HELLO.TXT");
        using (FileStream stream = backend.OpenFile(someone, file, FileMode.Create, FileAccess.Write))
        {
            stream.WriteByte(42);
        }

        Assert.That(backend.FileExists(someone, file), Is.True);
        backend.DeleteFile(AnonymousSecurityContext.Instance, file);
        Assert.That(backend.FileExists(someone, file), Is.False);
    }

    private static readonly ISecurityContext Bob = new UserSecurityContext("11111111-0000-0000-0000-000000000001", "bob");
    private static readonly ISecurityContext Eve = new UserSecurityContext("11111111-0000-0000-0000-000000000002", "eve");
    private static readonly ISecurityContext Admin = new UserSecurityContext("11111111-0000-0000-0000-000000000003", "root", null, true);

    /// <summary>
    /// A storage with checking on, home folders at home/{user}, and bob's home made.
    /// </summary>
    private RightsCheckingFileSystemBackend MakeChecked(IFileFriendDirectory? friends = null)
    {
        StorageFolderSettings settings = new StorageFolderSettings { HomeFolderPattern = "home/{user}", CheckRights = true };
        RightsCheckingFileSystemBackend backend = new RightsCheckingFileSystemBackend(new LocalFileSystemBackend(), settings, friends);
        Directory.CreateDirectory(Path.Combine(_directory, "home", "bob"));
        return backend;
    }

    private string BobFile(RightsCheckingFileSystemBackend backend, string name)
    {
        string file = Path.Combine(_directory, "home", "bob", name);
        using (FileStream stream = backend.OpenFile(Bob, file, FileMode.Create, FileAccess.Write))
        {
            stream.WriteByte(1);
        }

        return file;
    }

    private static void SetRights(RightsCheckingFileSystemBackend backend, string path, FileRights rights)
    {
        IDictionary<string, object> bag = backend.GetObjectProperties(Admin, path) ?? new Dictionary<string, object>();
        bag[FileRights.PropertyKey] = (int)rights.Word;
        backend.SetObjectProperties(Admin, path, bag);
    }

    private static void SetGrants(RightsCheckingFileSystemBackend backend, string path, params FileRightsGrant[] grants)
    {
        IDictionary<string, object> bag = backend.GetObjectProperties(Admin, path) ?? new Dictionary<string, object>();
        bag[FileRightsGrants.PropertyKey] = FileRightsGrants.Format(grants);
        backend.SetObjectProperties(Admin, path, bag);
    }

    private static readonly ISecurityContext Staffer = new UserSecurityContext("11111111-0000-0000-0000-000000000004", "sam", new[] { "staff" });

    /// <summary>
    /// A grant to one user adds its letters to what that user had as everybody else; others are not touched.
    /// </summary>
    [Test]
    public void Grant_ToAUser_AddsItsLettersOnTopOfEverybodyElse()
    {
        RightsCheckingFileSystemBackend backend = MakeChecked();
        string file = BobFile(backend, "A.TXT");
        SetRights(backend, file, FileRights.Pack(FileRightBits.All, FileRightBits.None, FileRightBits.Read, false));
        SetGrants(backend, file, new FileRightsGrant(false, "EVE", FileRightBits.Write));

        backend.OpenFile(Eve, file, FileMode.Open, FileAccess.ReadWrite).Dispose();
        Assert.Throws<UnauthorizedAccessException>(() => backend.OpenFile(Staffer, file, FileMode.Open, FileAccess.Write).Dispose());
        Assert.Throws<UnauthorizedAccessException>(() => backend.DeleteFile(Eve, file), "the grant gave W, not D");
    }

    /// <summary>
    /// A grant to a group reaches every caller in that group.
    /// </summary>
    [Test]
    public void Grant_ToAGroup_ReachesItsMembers()
    {
        RightsCheckingFileSystemBackend backend = MakeChecked();
        string file = BobFile(backend, "A.TXT");
        SetRights(backend, file, FileRights.Pack(FileRightBits.All, FileRightBits.None, FileRightBits.None, false));
        SetGrants(backend, file, new FileRightsGrant(true, "Staff", FileRightBits.Read | FileRightBits.Directory));

        backend.OpenFile(Staffer, file, FileMode.Open, FileAccess.Read).Dispose();
        Assert.Throws<UnauthorizedAccessException>(() => backend.OpenFile(Eve, file, FileMode.Open, FileAccess.Read).Dispose());
        backend.DeleteFile(Staffer, file);
    }

    /// <summary>
    /// The levels add up (union): the owner also has what everybody else has, and two grants that both
    /// reach a caller give the letters of both.
    /// </summary>
    [Test]
    public void Levels_AddUp_OwnerGetsEverybodyElse_AndGrantsCombine()
    {
        RightsCheckingFileSystemBackend backend = MakeChecked();
        string file = BobFile(backend, "A.TXT");
        SetRights(backend, file, FileRights.Pack(FileRightBits.Read, FileRightBits.None, FileRightBits.Write, false));
        backend.OpenFile(Bob, file, FileMode.Open, FileAccess.ReadWrite).Dispose();

        SetRights(backend, file, FileRights.Pack(FileRightBits.All, FileRightBits.None, FileRightBits.None, false));
        SetGrants(
            backend,
            file,
            new FileRightsGrant(false, "sam", FileRightBits.Read),
            new FileRightsGrant(true, "staff", FileRightBits.Write));
        backend.OpenFile(Staffer, file, FileMode.Open, FileAccess.ReadWrite).Dispose();
    }

    /// <summary>
    /// A grant is kept when a server that knows nothing of grants writes the file's properties.
    /// </summary>
    [Test]
    public void Grants_AreKept_WhenAServerWritesThePropertiesWithoutThem()
    {
        RightsCheckingFileSystemBackend backend = MakeChecked();
        string file = BobFile(backend, "A.TXT");
        SetGrants(backend, file, new FileRightsGrant(false, "eve", FileRightBits.Read));

        backend.SetObjectProperties(Bob, file, new Dictionary<string, object> { ["note"] = "x" });

        Assert.That(backend.GetGrants(file).Length, Is.EqualTo(1));
        Assert.That(backend.UsesNorskDataModel(file), Is.False);
    }

    /// <summary>
    /// Changing the grants is a rights change: it needs D, like changing the letters.
    /// </summary>
    [Test]
    public void ChangingGrants_ByOther_IsRefused()
    {
        RightsCheckingFileSystemBackend backend = MakeChecked();
        string file = BobFile(backend, "A.TXT");
        IDictionary<string, object> bag = backend.GetObjectProperties(Admin, file) ?? new Dictionary<string, object>();
        bag[FileRightsGrants.PropertyKey] = "user:eve=RWACD";

        Assert.Throws<UnauthorizedAccessException>(() => backend.SetObjectProperties(Eve, file, bag));
    }

    [Test]
    public void GrantsLine_ReadsBackWhatWasWritten()
    {
        FileRightsGrant[] grants = { new FileRightsGrant(false, "eve", FileRightBits.Read | FileRightBits.Write), new FileRightsGrant(true, "staff", FileRightBits.None) };
        string line = FileRightsGrants.Format(grants);

        Assert.That(line, Is.EqualTo("user:eve=RW;group:staff=-"));
        Assert.That(FileRightsGrants.TryParse(line, out FileRightsGrant[] back), Is.True);
        Assert.That(back, Is.EqualTo(grants));
        Assert.That(FileRightsGrants.TryParse(null, out FileRightsGrant[] none) && none.Length == 0, Is.True, "no key: no grants");
        Assert.That(FileRightsGrants.TryParse("other:x=R", out _), Is.False);
        Assert.Throws<ArgumentException>(() => FileRightsGrants.Format(new[] { new FileRightsGrant(false, "a;b", FileRightBits.Read) }));
    }

    [Test]
    public void Creator_IsStoredAsOwner_AndOthersGetTheSintranDefaults()
    {
        RightsCheckingFileSystemBackend backend = MakeChecked();
        string file = BobFile(backend, "A.TXT");

        FileRights rights = backend.GetEffectiveRights(file, out string? owner);
        Assert.That(owner, Is.EqualTo("bob"));
        Assert.That(rights, Is.EqualTo(FileRights.SintranDefault));

        // Eve is other: she may read, but not write or delete.
        using (FileStream read = backend.OpenFile(Eve, file, FileMode.Open, FileAccess.Read))
        {
            Assert.That(read.ReadByte(), Is.EqualTo(1));
        }

        Assert.Throws<UnauthorizedAccessException>(() => backend.OpenFile(Eve, file, FileMode.Open, FileAccess.Write).Dispose());
        Assert.Throws<UnauthorizedAccessException>(() => backend.DeleteFile(Eve, file));
        Assert.Throws<UnauthorizedAccessException>(() => backend.OpenFile(Eve, Path.Combine(_directory, "home", "bob", "B.TXT"), FileMode.Create, FileAccess.Write).Dispose());
    }

    [Test]
    public void Write_IsRefusedWithoutW_EvenForTheOwner()
    {
        RightsCheckingFileSystemBackend backend = MakeChecked();
        string file = BobFile(backend, "A.TXT");
        SetRights(backend, file, FileRights.Pack(FileRightBits.Read | FileRightBits.Directory, FileRightBits.None, FileRightBits.None, false));

        Assert.Throws<UnauthorizedAccessException>(() => backend.OpenFile(Bob, file, FileMode.Open, FileAccess.Write).Dispose());
        Assert.Throws<UnauthorizedAccessException>(() => backend.OpenFile(Bob, file, FileMode.Create, FileAccess.Write).Dispose());
    }

    [Test]
    public void AppendOnly_AllowsWritingAtTheEndOnly()
    {
        RightsCheckingFileSystemBackend backend = MakeChecked();
        string file = BobFile(backend, "LOG.TXT");
        SetRights(backend, file, FileRights.Pack(FileRightBits.All, FileRightBits.None, FileRightBits.Read | FileRightBits.Append, false));

        using (FileStream append = backend.OpenFile(Eve, file, FileMode.Append, FileAccess.Write))
        {
            append.WriteByte(2);
        }

        Assert.That(File.ReadAllBytes(file), Is.EqualTo(new byte[] { 1, 2 }));
        Assert.Throws<UnauthorizedAccessException>(() => backend.OpenFile(Eve, file, FileMode.Open, FileAccess.Write).Dispose());
        Assert.Throws<UnauthorizedAccessException>(() => backend.OpenFile(Eve, file, FileMode.Create, FileAccess.Write).Dispose());
    }

    [Test]
    public void LockedFile_CannotBeDeleted_UntilTheLockIsTakenOff()
    {
        RightsCheckingFileSystemBackend backend = MakeChecked();
        string file = BobFile(backend, "KEEP.TXT");
        SetRights(backend, file, FileRights.Pack(FileRightBits.All, FileRightBits.None, FileRightBits.Read, true));

        Assert.Throws<UnauthorizedAccessException>(() => backend.DeleteFile(Bob, file));
        Assert.That(File.Exists(file), Is.True);

        // Bob has D, so he may take the lock off himself; then the delete goes through.
        IDictionary<string, object> bag = backend.GetObjectProperties(Bob, file)!;
        bag[FileRights.PropertyKey] = (int)FileRights.Pack(FileRightBits.All, FileRightBits.None, FileRightBits.Read, false).Word;
        backend.SetObjectProperties(Bob, file, bag);
        backend.DeleteFile(Bob, file);
        Assert.That(File.Exists(file), Is.False);
    }

    [Test]
    public void ChangingRights_ByOther_IsRefused_ButOtherPropertiesNeedW()
    {
        RightsCheckingFileSystemBackend backend = MakeChecked();
        string file = BobFile(backend, "A.TXT");
        Dictionary<string, object> bag = new Dictionary<string, object> { [FileRights.PropertyKey] = 0x7FFF };
        Assert.Throws<UnauthorizedAccessException>(() => backend.SetObjectProperties(Eve, file, bag));

        // A bag from a server that knows nothing of rights keeps the stored owner.
        backend.SetObjectProperties(Bob, file, new Dictionary<string, object> { ["load"] = 5 });
        backend.GetEffectiveRights(file, out string? owner);
        Assert.That(owner, Is.EqualTo("bob"));
    }

    [Test]
    public void Friend_GetsItsMaskAndedWithTheFriendLevel()
    {
        FakeFriends friends = new FakeFriends("bob", "eve", FileRightBits.Read | FileRightBits.Write);
        RightsCheckingFileSystemBackend backend = MakeChecked(friends);
        string file = BobFile(backend, "A.TXT");

        // Friend level of the defaults is R W A; eve's mask R W: she may write but not delete.
        using (FileStream write = backend.OpenFile(Eve, file, FileMode.Open, FileAccess.Write))
        {
            write.WriteByte(3);
        }

        Assert.Throws<UnauthorizedAccessException>(() => backend.DeleteFile(Eve, file));
    }

    [Test]
    public void Administrator_AndTheSystem_PassEveryCheck()
    {
        RightsCheckingFileSystemBackend backend = MakeChecked();
        string file = BobFile(backend, "A.TXT");
        SetRights(backend, file, FileRights.Pack(FileRightBits.None, FileRightBits.None, FileRightBits.None, true));
        backend.Demand(SystemSecurityContext.Instance, file, FileOperation.Delete);
        backend.DeleteFile(Admin, file);
        Assert.That(File.Exists(file), Is.False);
    }

    [Test]
    public void FileFromBefore_TakesTheOwnerOfItsHomeFolder()
    {
        RightsCheckingFileSystemBackend backend = MakeChecked();
        string file = Path.Combine(_directory, "home", "bob", "OLD.TXT");
        File.WriteAllBytes(file, new byte[] { 9 });
        backend.GetEffectiveRights(file, out string? owner);
        Assert.That(owner, Is.EqualTo("bob"));
        backend.DeleteFile(Bob, file);
    }

    [Test]
    public void Cache_DropsTheEntry_WhenPropertiesChange()
    {
        RightsCheckingFileSystemBackend backend = MakeChecked();
        string file = BobFile(backend, "A.TXT");
        backend.Demand(Eve, file, FileOperation.Read);
        Assert.That(backend.CachedPathCount, Is.GreaterThan(0));

        SetRights(backend, file, FileRights.Pack(FileRightBits.All, FileRightBits.None, FileRightBits.None, false));
        Assert.Throws<UnauthorizedAccessException>(() => backend.Demand(Eve, file, FileOperation.Read));
    }

    [Test]
    public void Check_OnTheHotPath_AllocatesNothing()
    {
        RightsCheckingFileSystemBackend backend = MakeChecked();
        string file = BobFile(backend, "A.TXT");

        // Fill the cache, then measure owner and other checks.
        backend.Demand(Bob, file, FileOperation.Write);
        backend.Demand(Eve, file, FileOperation.Read);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10000; i++)
        {
            backend.Demand(Bob, file, FileOperation.Write);
            backend.Demand(Eve, file, FileOperation.Read);
        }

        long after = GC.GetAllocatedBytesForCurrentThread();
        Assert.That(after - before, Is.EqualTo(0));
    }

    [Test]
    public void FriendCheck_FromTheUserStore_AllocatesNothing_AndSeesAFriendListChange()
    {
        RetroIO.Identity.JsonRetroIDP idp = new RetroIO.Identity.JsonRetroIDP(
            Path.Combine(_directory, "users.json"), Path.Combine(_directory, "groups.json"));
        Guid bobId = idp.CreateUserAsync(new RetroIO.Identity.RetroUser { UserId = Guid.NewGuid(), Username = "bob", IsActive = true }).AsTask().GetAwaiter().GetResult();
        Guid eveId = idp.CreateUserAsync(new RetroIO.Identity.RetroUser { UserId = Guid.NewGuid(), Username = "eve", IsActive = true }).AsTask().GetAwaiter().GetResult();
        Assert.That(idp.SetFriendAsync(bobId, eveId, (byte)(FileRightBits.Read | FileRightBits.Write)).AsTask().GetAwaiter().GetResult(), Is.True);

        RightsCheckingFileSystemBackend backend = MakeChecked(new RetroIdpFileFriendDirectory(idp));
        string file = BobFile(backend, "A.TXT");

        // Fill the caches, then measure a friend check.
        backend.Demand(Eve, file, FileOperation.Write);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10000; i++)
        {
            backend.Demand(Eve, file, FileOperation.Write);
        }

        Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.EqualTo(0));

        // Taking eve off the list is seen at once: she is other again and may not write.
        Assert.That(idp.RemoveFriendAsync(bobId, eveId).AsTask().GetAwaiter().GetResult(), Is.True);
        Assert.Throws<UnauthorizedAccessException>(() => backend.Demand(Eve, file, FileOperation.Write));
    }

    /// <summary>
    /// A friend line naming a group makes every member of the group a friend; the user store, not the
    /// caller, says who is in the group, so a COSMOS caller (which carries no groups) is reached too.
    /// Joining the group later is seen at once.
    /// </summary>
    [Test]
    public void GroupFriend_FromTheUserStore_GivesEveryMemberTheFriendLevel()
    {
        RetroIO.Identity.JsonRetroIDP idp = new RetroIO.Identity.JsonRetroIDP(
            Path.Combine(_directory, "users.json"), Path.Combine(_directory, "groups.json"));
        Guid bobId = idp.CreateUserAsync(new RetroIO.Identity.RetroUser { UserId = Guid.NewGuid(), Username = "bob", IsActive = true }).AsTask().GetAwaiter().GetResult();
        Guid eveId = idp.CreateUserAsync(new RetroIO.Identity.RetroUser { UserId = Guid.NewGuid(), Username = "eve", IsActive = true }).AsTask().GetAwaiter().GetResult();
        Guid staff = idp.CreateGroupAsync(new RetroIO.Identity.RetroGroup { GroupName = "staff" }).AsTask().GetAwaiter().GetResult();
        Assert.That(idp.SetGroupFriendAsync(bobId, staff, (byte)(FileRightBits.Read | FileRightBits.Write)).AsTask().GetAwaiter().GetResult(), Is.True);

        RightsCheckingFileSystemBackend backend = MakeChecked(new RetroIdpFileFriendDirectory(idp));
        string file = BobFile(backend, "A.TXT");
        SetRights(backend, file, FileRights.Pack(FileRightBits.All, FileRightBits.Read | FileRightBits.Write, FileRightBits.None, false));
        Assert.Throws<UnauthorizedAccessException>(() => backend.Demand(Eve, file, FileOperation.Read), "eve is not in the group yet");

        Assert.That(idp.AddUserToGroupAsync(eveId, staff).AsTask().GetAwaiter().GetResult(), Is.True);
        backend.Demand(Eve, file, FileOperation.Write);
    }

    private sealed class FakeFriends : IFileFriendDirectory
    {
        private readonly string _owner;
        private readonly string _friend;
        private readonly FileRightBits _mask;

        public FakeFriends(string owner, string friend, FileRightBits mask)
        {
            _owner = owner;
            _friend = friend;
            _mask = mask;
        }

        public FileRightBits FriendMask(string ownerName, string callerName)
        {
            return string.Equals(ownerName, _owner, StringComparison.OrdinalIgnoreCase)
                && string.Equals(callerName, _friend, StringComparison.OrdinalIgnoreCase)
                ? _mask
                : FileRightBits.None;
        }
    }

    [Test]
    public void PathContainment_LooksThroughTheRightsCheck_SoALinkOutIsStillCaught()
    {
        // A link inside the served folder that leads out of it: the host check follows links and
        // refuses it, and it must still be used when the rights check sits in front.
        string served = Path.Combine(_directory, "served");
        string secret = Path.Combine(_directory, "secret");
        Directory.CreateDirectory(served);
        Directory.CreateDirectory(secret);
        string link = Path.Combine(served, "out");
        FolderLinkKind kind = OperatingSystem.IsWindows() ? FolderLinkKind.Junction : FolderLinkKind.Symlink;
        LinkMaker.MakeFolderLinkOrSkip(kind, link, secret);
        try
        {
            RightsCheckingFileSystemBackend backend = new RightsCheckingFileSystemBackend(new LocalFileSystemBackend());
            Assert.That(BackendPathContainment.IsInside(backend, served, Path.Combine(served, "A")), Is.True);
            Assert.That(BackendPathContainment.IsInside(backend, served, Path.Combine(link, "FILE")), Is.False);
        }
        finally
        {
            LinkMaker.RemoveLinkThenFolder(link, string.Empty);
        }
    }
}
