//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.IO;
using Microsoft.Extensions.Configuration;
using NUnit.Framework;
using RetroIO.Identity;
using RetroIO.Protocols.Econet.FileServer.Discs;
using RetroIO.Protocols.Econet.FileServer.Sessions;
using RetroIO.Protocols.Econet.FileServer.Users;
using RetroIO.Protocols.Tnfs.Server;
using RetroIO.Protocols.Xmsg.Ndfs;
using RetroIO.Server.Core.FileSystem;
using RetroIO.Server.Hosting;
using RetroIO.Storage.Core;
using RetroIO.Tests.Econet;
using RetroIO.Tests.TNFS;

namespace RetroIO.Tests.Server;

/// <summary>
/// The storage's one root with the shared layout under it (Ronny, 2026-12-01): users/USER/econet,
/// users/USER/cosmos, users/USER/tnfs, users/USER/shared and public, used by TNFS, Econet and the COSMOS
/// file server through the same storage and its rights check.
/// </summary>
[TestFixture]
[Category("Unit")]
public sealed class StorageLayoutTests
{
    private const string Root = "/data";

    /// <summary>
    /// Two Econet users each get a home of their own, users/NAME/econet, made at the first login. Before
    /// 2026-12-01 both got the one shared USER folder of the disc.
    /// </summary>
    [Test]
    public void Econet_TwoUsers_GetSeparateHomes()
    {
        MockFileSystemBackend fs = new MockFileSystemBackend();
        EconetSampleCatalogFixture.Seed(fs);
        EconetUserDirectory users = EconetTestUsers.CreateDirectory(out IRetroIDP _);
        DiscCatalog discs = new DiscCatalog(fs, "/econet-root", "RetroFS");
        FileServerSessionManager sessions = new FileServerSessionManager(fs, users, discs, "/econet-root");

        Assert.That(sessions.TryLogin(1, 1, "USER", string.Empty, out FileServerSession? user, out _, out _), Is.True);
        Assert.That(sessions.TryLogin(1, 2, "SYST", string.Empty, out FileServerSession? syst, out _, out _), Is.True);

        string disc = discs.GetDiscDirectoryPath(0);
        Assert.That(user!.HomeDirectoryUnix, Is.EqualTo(fs.CombinePath(disc, "users/USER/econet")));
        Assert.That(syst!.HomeDirectoryUnix, Is.EqualTo(fs.CombinePath(disc, "users/SYST/econet")));
        Assert.That(user.HomeDirectoryUnix, Is.Not.EqualTo(syst.HomeDirectoryUnix));
        Assert.That(fs.DirectoryExists(SystemSecurityContext.Instance, user.HomeDirectoryUnix), Is.True, "the home is made at the first login");
        Assert.That(user.AcornHomePath, Does.EndWith(".users.USER.econet"));
    }

    /// <summary>
    /// The one root is what all three servers serve: Econet's disc $ is the root, TNFS shows the user's
    /// tnfs area, shared and public under it, and the COSMOS user folder is the cosmos area under it.
    /// </summary>
    [Test]
    public void OneRoot_IsVisibleFromAllThreeServers()
    {
        MockFileSystemBackend fs = new MockFileSystemBackend();
        StorageFolderSettings settings = new StorageFolderSettings { Root = Root };

        // Econet: the root is the one disc.
        EconetUserDirectory users = EconetTestUsers.CreateDirectory(out IRetroIDP _);
        DiscCatalog discs = new DiscCatalog(fs, Root, "RetroSrv", true);
        Assert.That(discs.GetDiscDirectoryPath(0), Is.EqualTo(Root));
        FileServerSessionManager sessions = new FileServerSessionManager(fs, users, discs, Root, settings);
        Assert.That(sessions.TryLogin(1, 1, "USER", string.Empty, out FileServerSession? econet, out _, out _), Is.True);
        Assert.That(econet!.HomeDirectoryUnix, Is.EqualTo(fs.CombinePath(Root, "users/USER/econet")));
        Assert.That(fs.DirectoryExists(SystemSecurityContext.Instance, fs.CombinePath(Root, "public")), Is.True);

        // TNFS: home, shared and public of the same root.
        TnfsFolderView? view = TnfsFolderView.Build(settings, fs, Root, "USER", true);
        Assert.That(view, Is.Not.Null);
        Assert.That(TargetOf(view!, "home"), Is.EqualTo(fs.CombinePath(Root, "users/USER/tnfs")));
        Assert.That(TargetOf(view!, "shared"), Is.EqualTo(fs.CombinePath(Root, "users/USER/shared")));
        Assert.That(TargetOf(view!, "public"), Is.EqualTo(fs.CombinePath(Root, "public")));

        // COSMOS: (USER) is the cosmos area of the same root, on the same storage.
        FaUserFolders cosmos = XmsgFileServerStore.OverSharedLayout(fs, Root, name => string.Equals(name, "USER", StringComparison.OrdinalIgnoreCase));
        Assert.That(cosmos.Backend, Is.SameAs(fs));
        Assert.That(cosmos.ForUser("USER"), Is.Not.Null);
        Assert.That(fs.DirectoryExists(SystemSecurityContext.Instance, Root + "/users/USER/cosmos"), Is.True);
        Assert.That(cosmos.ForUser("NOBODY"), Is.Null, "a user the user store does not know has no folder");
    }

    /// <summary>
    /// The COSMOS file server on the shared layout reaches its files through the shared storage's rights
    /// check: the owner may create in its own area, another user may not.
    /// </summary>
    [Test]
    public void Cosmos_GoesThroughTheRightsLayer()
    {
        string temp = Path.Combine(Path.GetTempPath(), "retroio-layout-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            StorageFolderSettings settings = new StorageFolderSettings { Root = temp, CheckRights = true };
            RightsCheckingFileSystemBackend shared = new RightsCheckingFileSystemBackend(new LocalFileSystemBackend(), settings, null);
            FileSystemBackendSlot slot = new FileSystemBackendSlot();
            FaUserFolders cosmos = XmsgFileServerStore.OverSharedLayout(slot, temp, name => true);
            slot.Fill(shared);

            ISecurityContext alice = new UserSecurityContext("ALICE", "ALICE");
            ISecurityContext bob = new UserSecurityContext("BOB", "BOB");
            IFaFileStore? aliceOwn = cosmos.ForUser("ALICE", alice);
            Assert.That(aliceOwn, Is.Not.Null);
            Assert.That(aliceOwn!.Create("LETTER:SYMB", out _), Is.EqualTo(FaStoreStatus.Ok));
            Assert.That(File.Exists(Path.Combine(temp, "users", "ALICE", "cosmos", "LETTER.SYMB")), Is.True);

            IFaFileStore? bobInAlice = cosmos.ForUser("ALICE", bob);
            Assert.That(bobInAlice, Is.Not.Null);
            Assert.That(bobInAlice!.Create("OTHER:SYMB", out _), Is.Not.EqualTo(FaStoreStatus.Ok), "the rights check refuses another user's create");
            Assert.That(File.Exists(Path.Combine(temp, "users", "ALICE", "cosmos", "OTHER.SYMB")), Is.False);
        }
        finally
        {
            Directory.Delete(temp, true);
        }
    }

    [Test]
    public void Rights_AreCheckedByDefault()
    {
        // Ronny, 2026-12-01: rights checking is on unless a storage's settings switch it off.
        Assert.That(new StorageFolderSettings().CheckRights, Is.True, "a new settings object checks rights");

        Microsoft.Extensions.Configuration.IConfiguration empty = new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build();
        Assert.That(RetroServerHostingExtensions.ReadFolderSettings(empty).CheckRights, Is.True, "appsettings.json with no CheckRights key checks rights");

        Microsoft.Extensions.Configuration.IConfiguration off = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(new System.Collections.Generic.Dictionary<string, string?> { ["FileSystem:Folders:CheckRights"] = "false", ["FileSystem:Folders:CheckRightsChosen"] = "true" })
            .Build();
        Assert.That(RetroServerHostingExtensions.ReadFolderSettings(off).CheckRights, Is.False, "CheckRights false still switches it off");

        StorageFolderSettings cleared = new StorageFolderSettings { CheckRights = false };
        StorageFolderRegistry.CopyInto(cleared, null);
        Assert.That(cleared.CheckRights, Is.True, "clearing a storage's settings goes back to the default, on");

        // A file with no rights of its own: SINTRAN defaults, so another user may read but not delete it.
        MockFileSystemBackend mock = new MockFileSystemBackend();
        mock.AddDirectory("/data/users/ALICE");
        mock.AddFile("/data/users/ALICE/OLD", new byte[] { 1 });
        RightsCheckingFileSystemBackend shared = new RightsCheckingFileSystemBackend(mock, new StorageFolderSettings { Root = "/data" }, null);
        ISecurityContext bob = new UserSecurityContext("BOB", "BOB");
        Assert.That(shared.IsChecking, Is.True);
        Assert.That(shared.FileExists(bob, "/data/users/ALICE/OLD"), Is.True, "others may read");
        Assert.Throws<UnauthorizedAccessException>(() => shared.DeleteFile(bob, "/data/users/ALICE/OLD"), "others may not delete");
    }

    [Test]
    public void OldSavedCheckRightsFalse_IsIgnoredOnce_AndAChosenOffSticks()
    {
        // Ronny, 2026-12-01: a CheckRights false saved before the update (when every value was written) is
        // ignored, so every storage checks; an off saved by an admin after the update stays off.
        StorageFolderSettings old = System.Text.Json.JsonSerializer.Deserialize<StorageFolderSettings>("{\"HomeFolderPattern\":\"home/{user}\",\"CheckRights\":false}")!;
        Assert.That(old.CheckRights, Is.True, "an old record's false is ignored");

        StorageFolderSettings chosen = System.Text.Json.JsonSerializer.Deserialize<StorageFolderSettings>("{\"CheckRights\":false,\"CheckRightsChosen\":true}")!;
        Assert.That(chosen.CheckRights, Is.False, "an admin's off after the update stays off");

        IConfiguration oldConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new System.Collections.Generic.Dictionary<string, string?> { ["FileSystem:Folders:CheckRights"] = "false" })
            .Build();
        Assert.That(RetroServerHostingExtensions.ReadFolderSettings(oldConfig).CheckRights, Is.True, "an old appsettings.json false is ignored");

        IConfiguration chosenConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new System.Collections.Generic.Dictionary<string, string?>
            {
                ["FileSystem:Folders:CheckRights"] = "false",
                ["FileSystem:Folders:CheckRightsChosen"] = "true",
            })
            .Build();
        Assert.That(RetroServerHostingExtensions.ReadFolderSettings(chosenConfig).CheckRights, Is.False);

        // What is written back carries the mark, so it reads back the same.
        string written = System.Text.Json.JsonSerializer.Serialize(chosen);
        Assert.That(System.Text.Json.JsonSerializer.Deserialize<StorageFolderSettings>(written)!.CheckRights, Is.False);
    }

    /// <summary>
    /// Ronny, 2026-12-01: each user's shared folder is visible inside every protocol. Econet shows it as
    /// $.SHARED (the user's own users/NAME/shared), COSMOS as the pseudo-user (SHARED).
    /// </summary>
    [Test]
    public void Shared_IsSeenAsDollarSharedInEconet_AndAsTheUserSharedInCosmos()
    {
        MockFileSystemBackend fs = new MockFileSystemBackend();
        SharedAreaFileSystemBackend econetView = new SharedAreaFileSystemBackend(fs, Root, "SHARED", StorageLayout.SharedArea);
        EconetUserDirectory users = EconetTestUsers.CreateDirectory(out IRetroIDP _);
        DiscCatalog discs = new DiscCatalog(econetView, Root, "RetroSrv", true);
        FileServerSessionManager sessions = new FileServerSessionManager(econetView, users, discs, Root, new StorageFolderSettings { Root = Root });
        Assert.That(sessions.TryLogin(1, 1, "USER", string.Empty, out FileServerSession? user, out _, out _), Is.True);
        Assert.That(sessions.TryLogin(1, 2, "SYST", string.Empty, out FileServerSession? syst, out _, out _), Is.True);

        RetroIO.Protocols.Econet.FileServer.Paths.PathResolver paths = new RetroIO.Protocols.Econet.FileServer.Paths.PathResolver(econetView, discs, Root);
        Assert.That(paths.TryResolve(user!, "$.SHARED", out string userShared, out _, out _), Is.True, "$.SHARED is there for the user");
        econetView.WriteWholeFile(user!.Caller, userShared + "/NOTE", new byte[] { 1 });
        Assert.That(fs.FileExists(SystemSecurityContext.Instance, Root + "/users/USER/shared/NOTE"), Is.True, "$.SHARED is the user's own users/USER/shared");
        Assert.That(paths.TryResolve(syst!, "$.SHARED.NOTE", out _, out _, out _), Is.False, "another user's $.SHARED is their own folder");

        bool listed = false;
        using (System.Collections.Generic.IEnumerator<string> e = econetView.EnumerateFileSystemEntries(user.Caller, Root).GetEnumerator())
        {
            while (e.MoveNext())
            {
                listed |= string.Equals(fs.GetFileName(e.Current), "SHARED", StringComparison.Ordinal);
            }
        }

        Assert.That(listed, Is.True, "*CAT of $ lists SHARED");

        // COSMOS: (SHARED) is the calling user's shared folder.
        FaUserFolders cosmos = XmsgFileServerStore.OverSharedLayout(fs, Root, name => true);
        IFaFileStore? shared = cosmos.ForUser("SHARED", new UserSecurityContext("USER", "USER"));
        Assert.That(shared, Is.Not.Null, "(SHARED) is a folder for a named user");
        Assert.That(shared!.Create("LETTER:SYMB", out _), Is.EqualTo(FaStoreStatus.Ok));
        Assert.That(fs.FileExists(SystemSecurityContext.Instance, Root + "/users/USER/shared/LETTER.SYMB"), Is.True);
    }

    /// <summary>
    /// The name rule for the folders every protocol sees (docfx storage/name-rules.md, accepted by Ronny on
    /// 2026-12-01): the examples of the page, the case rule, and the place it applies.
    /// </summary>
    [TestCase("LETTER.SYMB", true)]
    [TestCase("GAME.ATR", true)]
    [TestCase("README", true)]
    [TestCase("MY_FILE-2", true)]
    [TestCase("ELITE-128K.TAP", true)]
    [TestCase("ELITE-128KB.TAP", false)]
    [TestCase("MY FILE.TXT", false)]
    [TestCase("DATA.BASIC", false)]
    [TestCase("A.B.C", false)]
    [TestCase("GAME.ATR.xat", true)]
    public void NameRule_TheExamplesOfThePage(string name, bool allowed)
    {
        Assert.That(SharedNameRule.IsAllowed(name, out _, out _), Is.EqualTo(allowed));
    }

    [Test]
    public void NameRule_IsKeptInSharedAndPublic_ByEveryServer()
    {
        MockFileSystemBackend fs = new MockFileSystemBackend();
        fs.AddDirectory(Root);
        fs.AddDirectory(Root + "/public");
        fs.AddDirectory(Root + "/users");
        fs.AddDirectory(Root + "/users/USER");
        fs.AddDirectory(Root + "/users/USER/shared");
        fs.AddDirectory(Root + "/users/USER/econet");
        NameRuleFileSystemBackend storage = new NameRuleFileSystemBackend(fs, Root);
        ISecurityContext user = new UserSecurityContext("USER", "USER");

        storage.WriteWholeFile(user, Root + "/public/GAME.ATR", new byte[] { 1 });
        StorageNameRuleException? tooLong = Assert.Throws<StorageNameRuleException>(() => storage.WriteWholeFile(user, Root + "/public/ELITE-128KB.TAP", new byte[] { 1 }));
        Assert.That(tooLong!.TooLong, Is.True);
        Assert.Throws<StorageNameRuleException>(() => storage.CreateDirectory(user, Root + "/users/USER/shared/MY DIR"));
        Assert.Throws<StorageNameRuleException>(() => storage.WriteWholeFile(user, Root + "/public/game.atr", new byte[] { 1 }), "differs only in case");
        Assert.Throws<StorageNameRuleException>(() => storage.MoveFile(user, Root + "/public/GAME.ATR", Root + "/public/DATA.BASIC"));
        storage.WriteWholeFile(user, Root + "/users/USER/econet/ANY LONG NAME.TEXT", new byte[] { 1 });
        Assert.That(fs.FileExists(SystemSecurityContext.Instance, Root + "/users/USER/econet/ANY LONG NAME.TEXT"), Is.True, "a protocol's own area keeps its own rules");

        // COSMOS: a name the rule refuses is the file server's bad name.
        FaUserFolders cosmos = XmsgFileServerStore.OverSharedLayout(storage, Root, name => true);
        IFaFileStore? shared = cosmos.ForUser("SHARED", user);
        Assert.That(shared!.Create("LONGERNAME1:SYMB", out _), Is.EqualTo(FaStoreStatus.BadName));
        Assert.That(shared.Create("LETTER:SYMB", out _), Is.EqualTo(FaStoreStatus.Ok));

        // Econet: the stored dot is shown as "/", and NAME/TYPE reaches NAME.TYPE.
        Assert.That(RetroIO.Protocols.Econet.Common.AcornPath.AcornFullToUnixRelative("$.public.GAME/ATR"), Is.EqualTo("public/GAME.ATR"));
        Assert.That(RetroIO.Protocols.Econet.Common.AcornPath.StoredToAcornName("GAME.ATR"), Is.EqualTo("GAME/ATR"));
    }

    private static string? TargetOf(TnfsFolderView view, string name)
    {
        for (int i = 0; i < view.Count; i++)
        {
            if (string.Equals(view.NameAt(i), name, StringComparison.Ordinal))
            {
                return view.TargetAt(i);
            }
        }

        return null;
    }
}
