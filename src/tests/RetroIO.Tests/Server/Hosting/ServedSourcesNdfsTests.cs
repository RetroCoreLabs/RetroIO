//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Collections.Generic;
using System.IO;

using NUnit.Framework;

using RetroIO.Server.Hosting;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;

namespace RetroIO.Tests.Server.Hosting;

/// <summary>
/// The servers can serve an NDFS disk image (a SINTRAN pack) as well as a folder.
/// </summary>
[TestFixture]
public class ServedSourcesNdfsTests
{
    /// <summary>
    /// A small SINTRAN floppy from the personal test-image collection.
    /// </summary>
    private static string Floppy => TestData.FromVariable(TestData.TestImagesVariable, "ndfs/FLOPPY-360KB.img");

    [Test]
    public void AnNdfsImage_OpensReadOnly_AndListsItsUsersAsFolders()
    {
        if (!File.Exists(Floppy))
        {
            Assert.Ignore("Test image not found: " + Floppy);
        }

        using (ServedSources sources = new ServedSources())
        {
            IFileSource source = sources.Open("ndfs", Floppy, true);

            Assert.That(source.Describe().IsReadOnly, Is.True);
            IReadOnlyList<FileMetadata> users = source.ListAsync("/").GetAwaiter().GetResult();
            Assert.That(users.Count, Is.GreaterThan(0));
            int folders = 0;
            for (int i = 0; i < users.Count; i++)
            {
                TestContext.Out.WriteLine(users[i].Name + (users[i].IsDirectory ? " (user)" : string.Empty));
                if (users[i].IsDirectory)
                {
                    folders++;
                }
            }

            Assert.That(folders, Is.EqualTo(users.Count), "every entry at the top of a pack is a user");
        }
    }
}
