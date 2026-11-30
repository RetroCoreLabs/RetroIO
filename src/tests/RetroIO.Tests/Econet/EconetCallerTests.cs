//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using NUnit.Framework;
using RetroIO.Protocols.Econet.FileServer.Sessions;
using RetroIO.Storage.Core;
using RetroIO.Tests.TNFS;

namespace RetroIO.Tests.Econet;

/// <summary>
/// Tests that the Econet file server passes the *I AM user with every call to the storage.
/// </summary>
[TestFixture]
[Category("Unit")]
public sealed class EconetCallerTests
{
    [Test]
    public void IAmUser_IsPassedWithEveryStorageCall()
    {
        RecordingFileSystemBackend backend = new RecordingFileSystemBackend(new MockFileSystemBackend());
        EconetFsTestHarness harness = new EconetFsTestHarness(backend);

        // Calls made while the server sets itself up are the server's own.
        backend.ResetCalls();
        harness.LoginAsUser();
        harness.HandleOsCli("CDIR NEWDIR\r");

        FileServerSession? session = harness.Sessions.GetSession(1, 1);
        Assert.That(session, Is.Not.Null);
        Assert.That(backend.Callers.Count, Is.GreaterThan(1), "the login and *CDIR both reach the storage");
        for (int i = 0; i < backend.Callers.Count; i++)
        {
            ISecurityContext caller = backend.Callers[i];
            Assert.That(caller.UserId, Is.EqualTo(session!.RetroUserId.ToString("D")), "call " + i);
            Assert.That(caller.UserDisplayName, Is.EqualTo("USER"), "call " + i);
        }

        Assert.That(backend.Callers[backend.Callers.Count - 1], Is.SameAs(session!.Caller), "one context per session");
    }
}
