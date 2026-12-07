//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using RetroIO.Protocols.Xmsg.Ndfs;
using RetroIO.Server.Hosting;
using RetroIO.Server.Hosting.Configuration;
using RetroIO.Storage.Core;

namespace RetroIO.Management.Api.Tests.Controllers;

/// <summary>
/// A COSMOS pack made from a SINTRAN disk image with security on shows ALL of the image's users, and
/// the rights check decides what a logged-in user may do with each user's files (Ronny, 2026-11-30):
/// the SINTRAN access word of each file, public, friend or own.
/// </summary>
[TestFixture]
public sealed class SecurePackUsersTests
{
    private string _top = null!;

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
        _top = Path.Combine(Path.GetTempPath(), "retroio-secure-pack-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_top);
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_top))
        {
            Directory.Delete(_top, true);
        }
    }

    /// <summary>
    /// ALICE is in the shared user store; the image's own users are not. Every user on the image is
    /// reachable by ALICE on the secure pack, and opening each file for reading gives what the file's
    /// public access bits say: allowed with public read, not read access without it. A caller the user
    /// store does not know is still let in nowhere.
    /// </summary>
    [Test]
    public void ASecureImagePack_ShowsEveryUserOnTheImage_AndTheRightsDecide()
    {
        if (Floppy == null || !File.Exists(Floppy))
        {
            Assert.Ignore("Test image not found: " + Floppy);
        }

        // Work on an own copy, read while letting others keep the shared image open.
        byte[] content;
        using (FileStream shared = new FileStream(Floppy!, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            content = new byte[shared.Length];
            shared.ReadExactly(content);
        }

        string ownCopy = Path.Combine(_top, "FLOPPY-360KB.img");
        File.WriteAllBytes(ownCopy, content);

        XmsgPackSetting setting = new XmsgPackSetting { Image = ownCopy, NameOverride = "SECURE", Security = true };
        ImageCache cache = new ImageCache(Path.Combine(_top, "image-cache"));
        using XmsgFileServerStore.DisposeAll owned = new XmsgFileServerStore.DisposeAll();
        FaPack pack = XmsgFileServerStore.OpenPack(setting, 0, Path.Combine(_top, "fa-cache"), cache, null, null, owned, null);
        FaPackSet packs = new FaPackSet(name => string.Equals(name, "ALICE", StringComparison.OrdinalIgnoreCase));
        packs.Add(pack);
        UserSecurityContext alice = new UserSecurityContext("ALICE", "ALICE");
        UserSecurityContext stranger = new UserSecurityContext("MALLORY", "MALLORY");

        IReadOnlyList<string> users = pack.Folders.ListUsers();
        Assert.That(users.Count, Is.GreaterThan(0), "the test image has users");

        int filesChecked = 0;
        for (int u = 0; u < users.Count; u++)
        {
            string user = users[u];
            Assert.That(user, Is.Not.EqualTo("ALICE"), "the test needs image users the user store does not know");
            IFaFileStore? store = packs.ForUser("SECURE", user, alice, out _);
            Assert.That(store, Is.Not.Null, "image user " + user + " is shown on the secure pack");
            Assert.That(packs.ForUser("SECURE", user, stranger, out _), Is.Null, "a caller the user store does not know gets nothing");

            IReadOnlyList<FaFileInfo> files = store!.ListFiles();
            for (int f = 0; f < files.Count; f++)
            {
                FaFileInfo file = files[f];
                bool publicRead = (FileRights.FromSintranAccess(file.AccessWord).Other & FileRightBits.Read) != 0;
                FaStoreStatus expected = publicRead ? FaStoreStatus.Ok : FaStoreStatus.NoReadAccess;
                string spec = file.Name.Type == null ? file.Name.Name : file.Name.Name + ":" + file.Name.Type;
                FaStoreStatus got = store.Open(spec, false, out ushort handle);
                if (got == FaStoreStatus.Ok)
                {
                    store.Close(handle);
                }

                Assert.That(got, Is.EqualTo(expected), "(" + user + ")" + spec + " access word 0x" + file.AccessWord.ToString("X4"));
                filesChecked++;
            }
        }

        Assert.That(filesChecked, Is.GreaterThan(0), "the test image has files to check");
    }
}
