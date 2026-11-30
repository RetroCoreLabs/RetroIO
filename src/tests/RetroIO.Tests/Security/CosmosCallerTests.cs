//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using NUnit.Framework;
using RetroIO.Protocols.Xmsg.Ndfs;
using RetroIO.Storage.Core;
using RetroIO.Tests.Econet;
using RetroIO.Tests.TNFS;

namespace RetroIO.Tests.Security;

/// <summary>
/// Tests that the COSMOS file server passes the user name it was given with every call to the storage.
/// </summary>
[TestFixture]
public sealed class CosmosCallerTests
{
    [Test]
    public void UserName_IsPassedWithEveryStorageCallOfThatUsersFiles()
    {
        MockFileSystemBackend inner = new MockFileSystemBackend();
        inner.AddDirectory("/srv");
        inner.AddDirectory("/srv/BOB");
        inner.AddFile("/srv/BOB/HELLO:SYMB", new byte[] { 1, 2, 3 });
        RecordingFileSystemBackend backend = new RecordingFileSystemBackend(inner);
        FaUserFolders folders = new FaUserFolders(backend, "/srv", "test");

        IFaFileStore? store = folders.ForUser("BOB");
        Assert.That(store, Is.Not.Null);

        // Finding the folder is the server's own work; what is done in BOB's files is BOB's.
        backend.ResetCalls();
        store!.ListFiles();

        Assert.That(backend.Callers.Count, Is.GreaterThan(0));
        for (int i = 0; i < backend.Callers.Count; i++)
        {
            Assert.That(backend.Callers[i].UserId, Is.EqualTo("BOB"), "call " + i);
            Assert.That(backend.Callers[i].UserDisplayName, Is.EqualTo("BOB"));
        }
    }
}
