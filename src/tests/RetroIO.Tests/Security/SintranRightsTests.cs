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
            driver.CreateDirectory("/BOB");
            driver.CreateDirectory("/EVE");
            INdfsFileSystem fs = driver.GetFileSystem()!;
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
