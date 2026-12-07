//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using RetroIO.Server.Core.FileSystem;
using RetroIO.Server.Hosting;
using RetroIO.Storage.Core;

namespace RetroIO.Tests.Server;

/// <summary>
/// The one-time move of today's files into the shared layout: the dry run lists every move and changes
/// nothing; the real run makes the moves, never over a file that is there, and leaves the shared Econet
/// USER folder where it is.
/// </summary>
[TestFixture]
[Category("Unit")]
public sealed class StorageLayoutMoveTests
{
    private string _temp = null!;
    private string _root = null!;
    private StorageLayoutSources _sources = null!;
    private readonly LocalFileSystemBackend _storage = new LocalFileSystemBackend();

    [SetUp]
    public void SetUp()
    {
        _temp = Path.Combine(Path.GetTempPath(), "retroio-move-" + Guid.NewGuid().ToString("N"));
        _root = Path.Combine(_temp, "root");
        string tnfs = Path.Combine(_temp, "tnfs-root");
        string econet = Path.Combine(_temp, "econet-root");
        string cosmos = Path.Combine(_temp, "cosmos");
        Write(Path.Combine(tnfs, "home", "BOB", "GAME.ATR"));
        Write(Path.Combine(tnfs, "DEMO.ATR"));
        Write(Path.Combine(econet, "0RetroSrv", "USER", "NOTES"));
        Write(Path.Combine(econet, "0RetroSrv", "Library", "FREE"));
        Write(Path.Combine(econet, "1Other", "THING"));
        Write(Path.Combine(cosmos, "ALICE", "LETTER.SYMB"));
        Directory.CreateDirectory(_root);

        _sources = new StorageLayoutSources
        {
            TnfsRoot = tnfs,
            EconetRoot = econet,
            Folders = new StorageFolderSettings { HomeFolderPattern = "home/{user}" },
        };
        _sources.CosmosFolders.Add(cosmos);
    }

    [TearDown]
    public void TearDown()
    {
        Directory.Delete(_temp, true);
    }

    [Test]
    public void DryRun_ListsTheMoves_AndChangesNothing()
    {
        List<StorageLayoutMoveItem> plan = StorageLayoutMove.Plan(_storage, _root, _sources);

        Assert.That(ToOf(plan, "BOB"), Is.EqualTo(Path.Combine(_root, "users", "BOB", "tnfs")));
        Assert.That(ToOf(plan, "DEMO.ATR"), Is.EqualTo(Path.Combine(_root, "public", "DEMO.ATR")));
        Assert.That(ToOf(plan, "Library"), Is.EqualTo(Path.Combine(_root, "Library")));
        Assert.That(ToOf(plan, "ALICE"), Is.EqualTo(Path.Combine(_root, "users", "ALICE", "cosmos")));
        Assert.That(ReasonOf(plan, "USER"), Does.Contain("every user"));
        Assert.That(Find(plan, "USER")!.To, Is.Empty, "the old shared USER folder is reported, not moved into anyone's home");
        Assert.That(ReasonOf(plan, "1Other"), Does.Contain("Only disc 0"));

        // Nothing moved: every old file is where it was, and the root is still empty.
        Assert.That(File.Exists(Path.Combine(_temp, "tnfs-root", "home", "BOB", "GAME.ATR")), Is.True);
        Assert.That(File.Exists(Path.Combine(_temp, "cosmos", "ALICE", "LETTER.SYMB")), Is.True);
        Assert.That(Directory.GetFileSystemEntries(_root), Is.Empty);
        for (int i = 0; i < plan.Count; i++)
        {
            Assert.That(plan[i].Done, Is.False);
        }
    }

    [Test]
    public void Apply_MakesTheMoves_AndLeavesTheSharedUserFolder()
    {
        List<StorageLayoutMoveItem> plan = StorageLayoutMove.Plan(_storage, _root, _sources);
        StorageLayoutMove.Apply(_storage, plan);
        string failures = Failures(plan);

        Assert.That(File.Exists(Path.Combine(_root, "users", "BOB", "tnfs", "GAME.ATR")), Is.True, failures);
        Assert.That(File.Exists(Path.Combine(_root, "public", "DEMO.ATR")), Is.True, failures);
        Assert.That(File.Exists(Path.Combine(_root, "Library", "FREE")), Is.True, failures);
        Assert.That(File.Exists(Path.Combine(_root, "users", "ALICE", "cosmos", "LETTER.SYMB")), Is.True, failures);
        Assert.That(File.Exists(Path.Combine(_temp, "econet-root", "0RetroSrv", "USER", "NOTES")), Is.True, "the shared USER folder stays");
        Assert.That(File.Exists(Path.Combine(_temp, "econet-root", "1Other", "THING")), Is.True, "other discs stay");
    }

    [Test]
    public void Plan_NeverOverwrites_ATargetThatIsThere()
    {
        Write(Path.Combine(_root, "public", "DEMO.ATR"));

        List<StorageLayoutMoveItem> plan = StorageLayoutMove.Plan(_storage, _root, _sources);

        Assert.That(ReasonOf(plan, "DEMO.ATR"), Does.Contain("nothing is overwritten"));
    }

    // Every move that did not happen, with its reason, so a failed check says why.
    private static string Failures(List<StorageLayoutMoveItem> plan)
    {
        string text = string.Empty;
        for (int i = 0; i < plan.Count; i++)
        {
            if (!plan[i].Done)
            {
                text += plan[i].From + ": " + plan[i].NotMovedBecause + "; ";
            }
        }

        return text;
    }

    private static void Write(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "x");
    }

    private static string? ToOf(List<StorageLayoutMoveItem> plan, string name)
    {
        StorageLayoutMoveItem? item = Find(plan, name);
        Assert.That(item, Is.Not.Null, name + " is not in the plan");
        Assert.That(item!.NotMovedBecause, Is.Null, name + " is not moved: " + item.NotMovedBecause);
        return item.To;
    }

    private static string? ReasonOf(List<StorageLayoutMoveItem> plan, string name)
    {
        StorageLayoutMoveItem? item = Find(plan, name);
        Assert.That(item, Is.Not.Null, name + " is not in the plan");
        return item!.NotMovedBecause;
    }

    private static StorageLayoutMoveItem? Find(List<StorageLayoutMoveItem> plan, string name)
    {
        for (int i = 0; i < plan.Count; i++)
        {
            if (string.Equals(Path.GetFileName(plan[i].From.TrimEnd('/', '\\')), name, StringComparison.OrdinalIgnoreCase))
            {
                return plan[i];
            }
        }

        return null;
    }
}
