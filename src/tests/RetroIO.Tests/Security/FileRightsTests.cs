//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using NUnit.Framework;
using RetroIO.Storage.Core;

namespace RetroIO.Tests.Security;

/// <summary>
/// Tests the rights word and its one check: which level applies, the friend AND rule, the lock, and
/// the D right for changing rights.
/// </summary>
[TestFixture]
public sealed class FileRightsTests
{
    [Test]
    public void Word_HasTheSintranLayout()
    {
        // Owner all (31), friend R W A (7), other R (1): 1<<10 | 7<<5 | 31 = 0x04FF.
        Assert.That(FileRights.SintranDefault.Word, Is.EqualTo((ushort)0x04FF));
        FileRights locked = FileRights.Pack(FileRightBits.Read, FileRightBits.None, FileRightBits.None, true);
        Assert.That(locked.Word, Is.EqualTo((ushort)0x8001));
        Assert.That(locked.IsLocked, Is.True);
    }

    [Test]
    public void Owner_GetsTheOwnerLevel()
    {
        FileRights rights = FileRights.Pack(FileRightBits.Read | FileRightBits.Write, FileRightBits.None, FileRightBits.None, false);
        Assert.That(rights.Allows(FileRightsLevel.Owner, FileRightBits.None, FileOperation.Write), Is.True);
        Assert.That(rights.Allows(FileRightsLevel.Other, FileRightBits.None, FileOperation.Read), Is.False);
    }

    [Test]
    public void Friend_GetsItsMaskAndTheFriendLevel()
    {
        FileRights rights = FileRights.Pack(FileRightBits.All, FileRightBits.Read | FileRightBits.Write, FileRightBits.None, false);

        // The friend's mask allows write and append, the file's friend level read and write: only write is common.
        FileRightBits mask = FileRightBits.Write | FileRightBits.Append;
        Assert.That(rights.EffectiveFor(FileRightsLevel.Friend, mask), Is.EqualTo(FileRightBits.Write));
        Assert.That(rights.Allows(FileRightsLevel.Friend, mask, FileOperation.Write), Is.True);
        Assert.That(rights.Allows(FileRightsLevel.Friend, mask, FileOperation.Read), Is.False);
    }

    [Test]
    public void Other_GetsThePublicLevel()
    {
        FileRights rights = FileRights.SintranDefault;
        Assert.That(rights.Allows(FileRightsLevel.Other, FileRightBits.None, FileOperation.Read), Is.True);
        Assert.That(rights.Allows(FileRightsLevel.Other, FileRightBits.None, FileOperation.Write), Is.False);
        Assert.That(rights.Allows(FileRightsLevel.Other, FileRightBits.None, FileOperation.Delete), Is.False);
    }

    [Test]
    public void Append_IsAllowedByAppendAlone_ButWriteIsNot()
    {
        FileRights rights = FileRights.Pack(FileRightBits.None, FileRightBits.None, FileRightBits.Append, false);
        Assert.That(rights.Allows(FileRightsLevel.Other, FileRightBits.None, FileOperation.Append), Is.True);
        Assert.That(rights.Allows(FileRightsLevel.Other, FileRightBits.None, FileOperation.Write), Is.False);
        Assert.That(rights.Allows(FileRightsLevel.Other, FileRightBits.None, FileOperation.Overwrite), Is.False);
    }

    [Test]
    public void Lock_BlocksDeleteRenameAndOverwrite_EvenForTheOwner()
    {
        FileRights rights = FileRights.Pack(FileRightBits.All, FileRightBits.None, FileRightBits.None, true);
        Assert.That(rights.Allows(FileRightsLevel.Owner, FileRightBits.None, FileOperation.Delete), Is.False);
        Assert.That(rights.Allows(FileRightsLevel.Owner, FileRightBits.None, FileOperation.Rename), Is.False);
        Assert.That(rights.Allows(FileRightsLevel.Owner, FileRightBits.None, FileOperation.Overwrite), Is.False);
        Assert.That(rights.Allows(FileRightsLevel.Owner, FileRightBits.None, FileOperation.Read), Is.True);
        Assert.That(rights.Allows(FileRightsLevel.Owner, FileRightBits.None, FileOperation.ChangeRights), Is.True);
    }

    [Test]
    public void ChangingRights_NeedsD()
    {
        FileRights withoutD = FileRights.Pack(FileRightBits.Read | FileRightBits.Write | FileRightBits.Append, FileRightBits.None, FileRightBits.None, false);
        FileRights withD = FileRights.Pack(FileRightBits.Directory, FileRightBits.None, FileRightBits.None, false);
        Assert.That(withoutD.Allows(FileRightsLevel.Owner, FileRightBits.None, FileOperation.ChangeRights), Is.False);
        Assert.That(withD.Allows(FileRightsLevel.Owner, FileRightBits.None, FileOperation.ChangeRights), Is.True);
    }
}
