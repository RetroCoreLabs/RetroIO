//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using NUnit.Framework;
using RetroIO.Server.Core.FileSystem;
using RetroIO.Storage.Core;
using RetroIO.Storage.Ndfs.Elements;
using RetroIO.Storage.Ndfs.PropertyBags;
using RetroIO.Storage.Ndfs.Security;

namespace RetroIO.Tests;

/// <summary>
/// The .xat faults found in December 2026: the side file written by emptying it first, the six-bit
/// access layout of <see cref="AccessPermissions"/>, and byte 32 of the object entry exported under
/// the name <c>ndfs.file_type</c>.
/// </summary>
[TestFixture]
[Category("Unit")]
public sealed class XatFaultTests
{
    private string _dir = null!;

    [SetUp]
    public void SetUp()
    {
        _dir = Path.Combine(Path.GetTempPath(), "retroio-xatfault-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    [TearDown]
    public void TearDown()
    {
        try
        {
            Directory.Delete(_dir, true);
        }
        catch (IOException)
        {
            // Leaving a temp folder behind is harmless.
        }
    }

    /// <summary>
    /// A rewrite of an existing .xat file replaces its content, and leaves no temporary file behind.
    /// </summary>
    [Test]
    public void XatWrite_OverExistingFile_ReplacesContentAndLeavesNoTemporaryFile()
    {
        LocalFileSystemBackend backend = new LocalFileSystemBackend();
        string file = Path.Combine(_dir, "HELLO.DATA");
        File.WriteAllBytes(file, new byte[] { 1 });

        XatSidecar.Write(backend, SystemSecurityContext.Instance, file, new Dictionary<string, object> { ["rights"] = 1 });
        XatSidecar.Write(backend, SystemSecurityContext.Instance, file, new Dictionary<string, object> { ["rights"] = 1183 });

        IDictionary<string, object>? bag = XatSidecar.Read(backend, SystemSecurityContext.Instance, file);
        Assert.That(bag, Is.Not.Null);
        Assert.That(bag!["rights"], Is.EqualTo(1183));
        Assert.That(File.Exists(XatSidecar.GetXatPath(file) + ".tmp"), Is.False, "the temporary file is renamed over the .xat file");
    }

    /// <summary>
    /// When the new content cannot be written, the old .xat file is still whole. The old write opened the
    /// .xat file with FileMode.Create, which empties it before the first byte is written; the new one
    /// writes a temporary file and only renames it over the old file once it is complete. The temporary
    /// path is blocked here with a folder of that name, so the write must fail before the rename.
    /// </summary>
    [Test]
    public void XatWrite_WhenTheNewContentCannotBeWritten_KeepsTheOldFileWhole()
    {
        LocalFileSystemBackend backend = new LocalFileSystemBackend();
        string file = Path.Combine(_dir, "KEEP.DATA");
        File.WriteAllBytes(file, new byte[] { 1 });
        XatSidecar.Write(backend, SystemSecurityContext.Instance, file, new Dictionary<string, object> { ["rights"] = 31 });
        string xatPath = XatSidecar.GetXatPath(file);
        byte[] before = File.ReadAllBytes(xatPath);

        Directory.CreateDirectory(xatPath + ".tmp");

        Assert.That(
            () => XatSidecar.Write(backend, SystemSecurityContext.Instance, file, new Dictionary<string, object> { ["rights"] = 1183 }),
            Throws.InstanceOf<Exception>());
        Assert.That(File.ReadAllBytes(xatPath), Is.EqualTo(before), "the old .xat file is untouched");
    }

    /// <summary>
    /// ND's own example word 002377 octal (0x04FF, ND-30.003.007) is own RWACD, friend RWA, public R under
    /// the settled 5/5/5 layout.
    /// </summary>
    [Test]
    public void AccessPermissions_NdExampleWord_DecodesAsFiveFiveFive()
    {
        AccessPermissions permissions = new AccessPermissions(0x04FF);

        Assert.That(permissions.OwnPermissions, Is.EqualTo(0x1F));
        Assert.That(permissions.FriendPermissions, Is.EqualTo(0x07));
        Assert.That(permissions.PublicPermissions, Is.EqualTo(0x01));

        Assert.That(permissions.CanRead(FileAccessType.Public), Is.True);
        Assert.That(permissions.CanWrite(FileAccessType.Public), Is.False);
        Assert.That(permissions.CanAppend(FileAccessType.Friend), Is.True);
        Assert.That(permissions.CanExecute(FileAccessType.Friend), Is.False);
        Assert.That(permissions.CanDelete(FileAccessType.Friend), Is.False);
        Assert.That(permissions.CanDelete(FileAccessType.Own), Is.True);
        Assert.That(permissions.ToString(), Is.EqualTo("Own:RWACD Friend:RWA-- Public:R----"));
    }

    /// <summary>
    /// Building the word from three tiers gives the same word as <see cref="SintranAccessForm"/>.
    /// </summary>
    [Test]
    public void AccessPermissions_FromTiers_MatchesSintranAccessForm()
    {
        AccessPermissions permissions = new AccessPermissions(0x1F, 0x07, 0x01);

        Assert.That(permissions.AccessBits, Is.EqualTo((ushort)0x04FF));
        Assert.That(SintranAccessForm.ApplyAccessTriple(0, "R,RWA,RWACD"), Is.EqualTo(permissions.AccessBits));
    }

    /// <summary>
    /// The exported access text is SINTRAN's PUBLIC,FRIEND,OWN form, which the import reads back.
    /// </summary>
    [Test]
    public void Export_AccessString_IsSintranTriple()
    {
        Dictionary<string, object> bag = new Dictionary<string, object>();
        NdfsPropertyBagSerializer.SerializeObjectEntry(new ObjectEntry { AccessBits = 0x04FF }, bag);

        Assert.That(bag[NdfsPropertyBagKeys.AccessPermissionString], Is.EqualTo("R,RWA,RWACD"));
    }

    /// <summary>
    /// Byte 32 (the reserving user's main-directory index) is exported under its real name, and the
    /// old wrong name is no longer written.
    /// </summary>
    [Test]
    public void Export_Byte32_IsReservingUserDirectoryIndex()
    {
        byte[] raw = new byte[64];
        raw[0] = 0x80; // in use
        raw[32] = 3;
        raw[33] = 9;
        raw[34] = 5;
        ObjectEntry entry = ObjectEntry.FromBytes(raw, 0)!;
        Dictionary<string, object> bag = new Dictionary<string, object>();

        NdfsPropertyBagSerializer.SerializeObjectEntry(entry, bag);

        Assert.That(bag[NdfsPropertyBagKeys.ReservingUserDirectoryIndex], Is.EqualTo(3u));
        Assert.That(bag[NdfsPropertyBagKeys.UserIndexOfReservingUser], Is.EqualTo(9u));
        Assert.That(bag.ContainsKey(NdfsPropertyBagKeys.FileType), Is.False);
    }

    /// <summary>
    /// An export made before December 2026 holds byte 32 as <c>ndfs.file_type</c>; it is still read.
    /// </summary>
    [Test]
    public void Import_OldFileTypeKey_IsReadAsByte32()
    {
        Dictionary<string, object> bag = new Dictionary<string, object> { [NdfsPropertyBagKeys.FileType] = 4 };

        ObjectEntry entry = new ObjectEntry();
        NdfsPropertyBagSerializer.DeserializeObjectEntry(bag, entry);

        Assert.That(entry.ReservingUserDirectoryIndex, Is.EqualTo(4u));
        byte[] buffer = new byte[64];
        entry.ToBytes(buffer, 0);
        Assert.That(buffer[32], Is.EqualTo(4));
    }
}
