//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Collections.Generic;
using Microsoft.Extensions.Configuration;
using NUnit.Framework;
using RetroIO.Server.Hosting;
using RetroIO.Storage.Core;

namespace RetroIO.Tests.Server.Hosting;

/// <summary>
/// Tests reading the folder settings of the shared storage from the FileSystem:Folders keys.
/// </summary>
[TestFixture]
public sealed class FolderSettingsTests
{
    [Test]
    public void AllKeys_AreRead()
    {
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["FileSystem:Folders:HomeFolderPattern"] = "home/{user}",
            ["FileSystem:Folders:PublicFolder"] = "public",
            ["FileSystem:Folders:MappedFolders:0:Name"] = "games",
            ["FileSystem:Folders:MappedFolders:0:Path"] = "shared/games",
            ["FileSystem:Folders:DefaultUser"] = "guest",
            ["FileSystem:Folders:DefaultUserGroups:0"] = "visitors",
        }).Build();

        StorageFolderSettings settings = RetroServerHostingExtensions.ReadFolderSettings(configuration);

        Assert.That(settings.HomeFolderOf("bob"), Is.EqualTo("home/bob"));
        Assert.That(settings.PublicFolder, Is.EqualTo("public"));
        Assert.That(settings.MappedFolders![0].Name, Is.EqualTo("games"));
        Assert.That(settings.MappedFolders[0].Path, Is.EqualTo("shared/games"));
        ISecurityContext guest = settings.MakeDefaultCaller();
        Assert.That(guest.UserDisplayName, Is.EqualTo("guest"));
        Assert.That(guest.Groups, Is.EqualTo(new[] { "visitors" }));
    }

    [Test]
    public void NothingSet_MeansNoFoldersAndNoDefaultUser()
    {
        IConfiguration configuration = new ConfigurationBuilder().Build();

        StorageFolderSettings settings = RetroServerHostingExtensions.ReadFolderSettings(configuration);

        Assert.That(settings.HasFolders(), Is.False);
        Assert.That(settings.MakeDefaultCaller(), Is.SameAs(AnonymousSecurityContext.Instance));
    }
}
