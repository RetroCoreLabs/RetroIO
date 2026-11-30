//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Collections.Generic;
using System.Text;
using NUnit.Framework;
using RetroIO.Protocols.Econet.FileServer.Metadata;
using RetroIO.Protocols.Econet.FileServer.Paths;
using RetroIO.Protocols.Econet.FileServer.Sessions;
using RetroIO.Protocols.Econet.Protocol.FileServer;
using RetroIO.Server.Core.FileSystem;
using RetroIO.Storage.Core;

namespace RetroIO.Tests.Econet;

/// <summary>
/// Tests the Econet file server behind the rights check: its access byte is the rights, and owner or
/// public depends on the path (through the home folder the owner, from $ public only, even for the
/// user's own folder; Acorn Econet Level 2/3 user guide, pages 24-26).
/// </summary>
[TestFixture]
[Category("Unit")]
public sealed class EconetRightsTests
{
    private const string Home = EconetSampleCatalogFixture.UserDirectory;

    private static EconetFsTestHarness MakeChecked()
    {
        StorageFolderSettings settings = new StorageFolderSettings { HomeFolderPattern = "0RetroFS/{user}", CheckRights = true };
        EconetFsTestHarness harness = EconetFsTestHarness.WithBackend(mock => new RightsCheckingFileSystemBackend(mock, settings, null));
        harness.LoginAsUser();
        return harness;
    }

    private static byte[] Open(EconetFsTestHarness harness, string name)
    {
        byte[] nameBytes = Encoding.ASCII.GetBytes(name + "\r");
        byte[] parameters = new byte[nameBytes.Length + 2];
        parameters[0] = 1;
        parameters[1] = 1;
        nameBytes.CopyTo(parameters, 2);
        return harness.Send(FileServerOpcodes.Open, parameters).Payload;
    }

    [Test]
    public void OwnFile_ReachedByADollarPath_GetsPublicRights()
    {
        EconetFsTestHarness harness = MakeChecked();

        // Owner read and write, nothing for the public.
        Assert.That(harness.HandleOsCli("ACCESS HELLO WR/\r").Payload[1], Is.EqualTo(0));

        Assert.That(Open(harness, "$.USER.HELLO")[1], Is.EqualTo(FileServerErrors.InsufficientAccess), "from $ the owner is public");
        Assert.That(Open(harness, "HELLO")[1], Is.EqualTo(0), "through the home folder the owner reads");
    }

    [Test]
    public void OwnFile_ByADollarPath_CannotBeDeletedOrHaveItsAccessSet()
    {
        EconetFsTestHarness harness = MakeChecked();

        Assert.That(harness.HandleOsCli("ACCESS $.USER.HELLO R/R\r").Payload[1], Is.EqualTo(FileServerErrors.InsufficientAccess));
        byte[] delete = harness.Send(FileServerOpcodes.Delete, Encoding.ASCII.GetBytes("$.USER.README\r")).Payload;
        Assert.That(delete[1], Is.EqualTo(FileServerErrors.InsufficientAccess));
        Assert.That(harness.FileSystem.FileExists(SystemSecurityContext.Instance, Home + "/README"), Is.True);

        byte[] ownDelete = harness.Send(FileServerOpcodes.Delete, Encoding.ASCII.GetBytes("README\r")).Payload;
        Assert.That(ownDelete[1], Is.EqualTo(0));
    }

    [Test]
    public void LockedFile_CannotBeDeletedEvenByTheOwner()
    {
        EconetFsTestHarness harness = MakeChecked();
        Assert.That(harness.HandleOsCli("ACCESS BASIC LWR/R\r").Payload[1], Is.EqualTo(0));

        // Level 3 DELCHK (Uade0DA) checks the lock before anything else: 0xC3 "Entry locked".
        byte[] delete = harness.Send(FileServerOpcodes.Delete, Encoding.ASCII.GetBytes("BASIC\r")).Payload;
        Assert.That(delete[1], Is.EqualTo(FileServerErrors.EntryLocked));
    }

    [Test]
    public void Examine_ShowsTheSameLettersAsWithoutTheRightsCheck()
    {
        EconetFsTestHarness plain = new EconetFsTestHarness();
        plain.LoginAsUser();
        EconetFsTestHarness checkedHarness = MakeChecked();

        Assert.That(plain.HandleOsCli("ACCESS HELLO LWR/R\r").Payload[1], Is.EqualTo(0));
        Assert.That(checkedHarness.HandleOsCli("ACCESS HELLO LWR/R\r").Payload[1], Is.EqualTo(0));

        byte[] plainReply = plain.Send(FileServerOpcodes.Examine, [3, 0, 255, 13]).Payload;
        byte[] checkedReply = checkedHarness.Send(FileServerOpcodes.Examine, [3, 0, 255, 13]).Payload;
        Assert.That(checkedReply, Is.EqualTo(plainReply));

        // The byte Examine reads is the one *ACCESS stored.
        AcornAttributeStore.TryReadAttributes(checkedHarness.FileSystem, SystemSecurityContext.Instance, Home + "/HELLO", out _, out _, out _, out byte access);
        Assert.That(access, Is.EqualTo((byte)(EconetAccess.Locked | EconetAccess.OwnerWrite | EconetAccess.OwnerRead | EconetAccess.PublicRead)));
    }

    [Test]
    public void DirFromDollar_MakesRelativePathsPublic_UntilDirBackHome()
    {
        EconetFsTestHarness harness = MakeChecked();
        Assert.That(harness.HandleOsCli("ACCESS HELLO WR/\r").Payload[1], Is.EqualTo(0));

        harness.HandleOsCli("DIR $.USER\r");
        Assert.That(Open(harness, "HELLO")[1], Is.EqualTo(FileServerErrors.InsufficientAccess));

        harness.HandleOsCli("DIR\r");
        Assert.That(Open(harness, "HELLO")[1], Is.EqualTo(0));
    }

    [Test]
    public void CallerFor_PicksOneOfTwoCallersMadeOnce_AndAllocatesNothing()
    {
        EconetFsTestHarness harness = MakeChecked();
        FileServerSession session = harness.Sessions.GetSession(1, 1)!;
        Assert.That(PathResolver.CallerFor(session, "HELLO"), Is.SameAs(session.Caller));
        Assert.That(PathResolver.CallerFor(session, "&.HELLO"), Is.SameAs(session.Caller));
        Assert.That(PathResolver.CallerFor(session, "$.USER.HELLO"), Is.SameAs(session.PublicCaller));
        Assert.That(PathResolver.CallerFor(session, ":RetroFS.$.USER"), Is.SameAs(session.PublicCaller));

        long before = System.GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            PathResolver.CallerFor(session, "$.USER.HELLO");
            PathResolver.CallerFor(session, "HELLO");
        }

        Assert.That(System.GC.GetAllocatedBytesForCurrentThread() - before, Is.EqualTo(0));
    }

    [Test]
    public void AcornAccessByte_MapsOntoTheRightsWord()
    {
        FileRights file = FileRights.FromAcornAccess((byte)(EconetAccess.OwnerRead | EconetAccess.OwnerWrite | EconetAccess.PublicRead | EconetAccess.Locked), false);
        Assert.That(file.Owner, Is.EqualTo(FileRightBits.Read | FileRightBits.Write | FileRightBits.Append | FileRightBits.Directory));
        Assert.That(file.Friend, Is.EqualTo(FileRightBits.None));
        Assert.That(file.Other, Is.EqualTo(FileRightBits.Read));
        Assert.That(file.IsLocked, Is.True);

        FileRights folder = FileRights.FromAcornAccess(0, true);
        Assert.That(folder.Owner, Is.EqualTo(FileRightBits.All));
        Assert.That(folder.Other, Is.EqualTo(FileRightBits.Read));

        // The key the rights check reads is the key the Econet server writes.
        Assert.That(FileRights.AcornAccessPropertyKey, Is.EqualTo(AcornProperties.Access));

        // A stored rights word keeps its friend level when the Acorn byte is put into it.
        FileRights mixed = FileRights.Pack(FileRightBits.All, FileRightBits.Read, FileRightBits.None, false).WithAcornAccess((byte)EconetAccess.PublicRead);
        Assert.That(mixed.Friend, Is.EqualTo(FileRightBits.Read));
        Assert.That(mixed.Owner, Is.EqualTo(FileRightBits.Common | FileRightBits.Directory));
        Assert.That(mixed.Other, Is.EqualTo(FileRightBits.Read));
    }

    [Test]
    public void StoredRightsWord_TakesTheAccessByteFromAccess()
    {
        EconetFsTestHarness harness = MakeChecked();
        IDictionary<string, object> bag = harness.FileSystem.GetObjectProperties(SystemSecurityContext.Instance, Home + "/HELLO") ?? new Dictionary<string, object>();
        bag[FileRights.PropertyKey] = (int)FileRights.SintranDefault.Word;
        harness.FileSystem.SetObjectProperties(SystemSecurityContext.Instance, Home + "/HELLO", bag);

        Assert.That(harness.HandleOsCli("ACCESS HELLO WR/\r").Payload[1], Is.EqualTo(0));
        Assert.That(Open(harness, "$.USER.HELLO")[1], Is.EqualTo(FileServerErrors.InsufficientAccess));
    }
}
