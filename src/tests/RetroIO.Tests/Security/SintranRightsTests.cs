//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.IO;
using System.Text;
using NUnit.Framework;
using RetroIO.Protocols.Xmsg.Ndfs;
using RetroIO.Server.Core.FileSystem;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;
using RetroIO.Storage.Providers;
using RetroIO.Storage.Ndfs.Creation;
using RetroIO.Storage.Ndfs.Drivers;
using RetroIO.Storage.Ndfs.FileSystems;
using RetroIO.Storage.Ndfs.Security;

namespace RetroIO.Tests.Security;

/// <summary>
/// The SINTRAN access word on a pack is the rights word the servers check: same layout (own bits
/// 0-4, friend 5-9, public 10-14), so the rights check reads it unchanged.
/// </summary>
[TestFixture]
public sealed class SintranRightsTests
{
    private const string DataFile = "BOB/DATA:SYMB";

    private string _directory = string.Empty;

    [SetUp]
    public void SetUp()
    {
        _directory = Path.Combine(Path.GetTempPath(), "retrofs-sintran-rights", Guid.NewGuid().ToString("N"));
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

    private string MakeImage()
    {
        string image = Path.Combine(_directory, "pack.img");
        NdfsImageCreator.CreateImageFromTemplate(image, NdfsImageTemplate.Floppy360KB, directoryName: "RIGHTS", bootLoaderType: NdfsBootLoaderType.Floppy);
        using (NdfsDriver driver = Mount(image))
        {
            INdfsFileSystem fs = driver.GetFileSystem()!;
            // A new floppy gives SYSTEM every page, so nothing is unreserved. As an operator would on
            // SINTRAN, take SYSTEM's unused pages back first (TAKE-USER-SPACE) so BOB can be given pages
            // for his file (GIVE-USER-SPACE refuses with error 54B otherwise).
            Assert.That(fs.UpdateUserQuota(0, fs.GetUser(0)!.PagesUsed), Is.True);
            driver.CreateDirectory("/BOB");
            driver.CreateDirectory("/EVE");
            fs.WriteFile(DataFile, Encoding.ASCII.GetBytes("HELLO\r\n"));

            // PUBLIC none, FRIEND read only, OWN everything.
            fs.SetFileAccess(DataFile, SintranAccessForm.ApplyAccessTriple(fs.GetFileAccess(DataFile), "N,R,RWACD"));
        }

        return image;
    }

    private static NdfsDriver Mount(string image)
    {
        NdfsDriver driver = new NdfsDriver();
        driver.Mount(new FileStream(image, FileMode.Open, FileAccess.ReadWrite), readOnly: false);
        return driver;
    }

    [Test]
    public void AFriendOfBob_ReadsBobsFile_WithTheFriendRRight()
    {
        string image = MakeImage();
        NdfsDriver driver = Mount(image);
        using DriverFileSource source = new DriverFileSource(driver, "pack", image, false, driver);
        FileSourceFileSystemBackend pack = new FileSourceFileSystemBackend(source, string.Empty, Path.Combine(_directory, "temp"));

        // The users of a pack are the folders at its top, so the home pattern is the user alone.
        StorageFolderSettings settings = new StorageFolderSettings { HomeFolderPattern = "{user}", CheckRights = true };
        RightsCheckingFileSystemBackend backend = new RightsCheckingFileSystemBackend(pack, settings, new EveIsBobsFriend());
        string file = "/" + DataFile;

        FileRights rights = backend.GetEffectiveRights(file, out string? owner);
        Assert.That(owner, Is.EqualTo("BOB"));
        Assert.That(rights.Word, Is.EqualTo((ushort)0x003F), "the access word is the rights word, unchanged");

        // EVE is BOB's friend with SINTRAN's @CREATE-FRIEND mask (read, write, append); the file's
        // friend level is R only, so she may read but not write. Anybody else may not even read.
        backend.Demand(Eve, file, FileOperation.Read);
        Assert.Throws<UnauthorizedAccessException>(() => backend.Demand(Eve, file, FileOperation.Write));
        Assert.Throws<UnauthorizedAccessException>(() => backend.Demand(Cat, file, FileOperation.Read));
        backend.Demand(Bob, file, FileOperation.Delete);
    }

    private static readonly ISecurityContext Bob = new UserSecurityContext("1", "BOB");
    private static readonly ISecurityContext Eve = new UserSecurityContext("2", "EVE");
    private static readonly ISecurityContext Cat = new UserSecurityContext("3", "CAT");

    private sealed class EveIsBobsFriend : IFileFriendDirectory
    {
        public FileRightBits FriendMask(string ownerName, string callerName)
        {
            return string.Equals(ownerName, "BOB", StringComparison.OrdinalIgnoreCase)
                && string.Equals(callerName, "EVE", StringComparison.OrdinalIgnoreCase)
                ? FileRightBits.Read | FileRightBits.Write | FileRightBits.Append
                : FileRightBits.None;
        }
    }
    private RightsCheckingFileSystemBackend CheckedPack(string image, out NdfsDriver driver, out DriverFileSource source)
    {
        driver = Mount(image);
        source = new DriverFileSource(driver, "pack", image, false, driver);
        FileSourceFileSystemBackend pack = new FileSourceFileSystemBackend(source, string.Empty, Path.Combine(_directory, "temp"));
        StorageFolderSettings settings = new StorageFolderSettings { HomeFolderPattern = "{user}", CheckRights = true };
        return new RightsCheckingFileSystemBackend(pack, settings, new EveIsBobsFriend());
    }

    [Test]
    public void ChangingTheRights_WritesTheAccessWordIntoTheImage()
    {
        string image = MakeImage();
        string file = "/" + DataFile;
        RightsCheckingFileSystemBackend backend = CheckedPack(image, out _, out DriverFileSource source);
        using (source)
        {
            // PUBLIC R, FRIEND RW, OWN RWACD, and the Acorn lock, which a SINTRAN word cannot hold.
            FileRights wanted = FileRights.Pack(FileRightBits.All, FileRightBits.Read | FileRightBits.Write, FileRightBits.Read, true);
            backend.SetObjectProperties(Bob, file, new System.Collections.Generic.Dictionary<string, object> { [FileRights.PropertyKey] = wanted.Word });
            Assert.That(backend.GetEffectiveRights(file, out _).Word, Is.EqualTo((ushort)(wanted.Word & 0x7FFF)));
        }

        // Read back from the image itself.
        using NdfsDriver reread = Mount(image);
        Assert.That(reread.GetFileSystem()!.GetFileAccess(DataFile), Is.EqualTo((ushort)0x047F));
    }

    [Test]
    public void ChangingTheRights_NeedsD_SoAFriendCannot()
    {
        string image = MakeImage();
        RightsCheckingFileSystemBackend backend = CheckedPack(image, out _, out DriverFileSource source);
        using (source)
        {
            Assert.Throws<UnauthorizedAccessException>(() => backend.SetObjectProperties(Eve, "/" + DataFile,
                new System.Collections.Generic.Dictionary<string, object> { [FileRights.PropertyKey] = (ushort)0x7FFF }));
        }

        using NdfsDriver reread = Mount(image);
        Assert.That(reread.GetFileSystem()!.GetFileAccess(DataFile), Is.EqualTo((ushort)0x003F), "nothing changed");
    }

    [Test]
    public void ANewFile_IsOwnedByTheUserWhoseFolderHoldsIt()
    {
        string image = MakeImage();
        RightsCheckingFileSystemBackend backend = CheckedPack(image, out _, out DriverFileSource source);
        using (source)
        {
            // Before, recording the creator wrote an owner key the pack has no place for, and failed.
            using (FileStream stream = backend.OpenFile(Bob, "/BOB/NEW:SYMB", FileMode.CreateNew, FileAccess.Write))
            {
                stream.WriteByte(0x41);
            }

            backend.GetEffectiveRights("/BOB/NEW:SYMB", out string? owner);
            Assert.That(owner, Is.EqualTo("BOB"));

            // An NDFS object entry has no owner but its user folder, so another owner is refused.
            Assert.Throws<NotSupportedException>(() => backend.SetObjectProperties(Bob, "/BOB/NEW:SYMB",
                new System.Collections.Generic.Dictionary<string, object> { [FileRights.OwnerPropertyKey] = "EVE" }));
        }
    }

    [Test]
    public void CosmosListing_OfAPack_SendsTheFilesOwnAccessWord()
    {
        string image = MakeImage();
        RightsCheckingFileSystemBackend backend = CheckedPack(image, out _, out DriverFileSource source);
        using (source)
        {
            FolderFileStore store = new FolderFileStore(backend, "/BOB", "pack", Bob);
            System.Collections.Generic.IReadOnlyList<FaFileInfo> files = store.ListFiles();
            Assert.That(files.Count, Is.EqualTo(1));
            Assert.That(files[0].AccessWord, Is.EqualTo((ushort)0x003F), "N,R,RWACD, not the default 0x04F7");

            // The listing record is built the way FaServer builds it: bytes 26-27 carry the word.
            byte[] record = FaFolderEntry.BuildRecord(files[0], 0, 0, files[0].AccessWord);
            Assert.That((record[26] << 8) | record[27], Is.EqualTo(0x003F));
        }
    }

    [Test]
    public void CosmosListing_CarriesTheFilesOwnAccessWord()
    {
        FileRights rights = FileRights.Pack(FileRightBits.All, FileRightBits.Read, FileRightBits.None, true);
        Assert.That(FaFolderEntry.AccessWordOf(rights), Is.EqualTo((ushort)0x003F));

        // Record bytes 26-27, big-endian, are the access word.
        FaFileInfo file = new FaFileInfo(1, new FaFileName(null, "HELLO", "TXT"), 19, new DateTime(1998, 8, 4, 12, 0, 0, DateTimeKind.Utc));
        byte[] record = FaFolderEntry.BuildRecord(file, 0, 0, FaFolderEntry.AccessWordOf(rights));
        Assert.That((record[26] << 8) | record[27], Is.EqualTo(0x003F));
    }
}
