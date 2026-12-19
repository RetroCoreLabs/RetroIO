//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.IO;
using System.Threading;
using NUnit.Framework;
using RetroIO.Server.Core.FileSystem;
using RetroIO.Storage.Core;

namespace RetroIO.Tests.FileSystem;

/// <summary>
/// A folder move on the local disk while another program holds a file in the folder open for a moment.
/// </summary>
/// <remarks>
/// Caught 2026-12-18: <c>StorageLayoutMoveTests.Apply_MakesTheMoves_AndLeavesTheSharedUserFolder</c> failed on
/// run 6 of 40 with "Access to the path ...\tnfs-root\home\BOB is denied" on the move of a folder whose file the
/// test had just written. On Windows the virus scanner or the search indexer opens a new file for a moment
/// after it is written; while it is open, a move of its folder is refused.
/// </remarks>
[TestFixture]
public sealed class LocalMoveWhileHeldTests
{
    private string _temp = string.Empty;

    /// <summary>
    /// Makes a new, empty folder for the test under the system temp folder.
    /// </summary>
    [SetUp]
    public void SetUp()
    {
        _temp = Path.Combine(Path.GetTempPath(), "retroio-heldmove-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_temp);
    }

    /// <summary>
    /// Deletes the test's folder and everything in it.
    /// </summary>
    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_temp))
        {
            Directory.Delete(_temp, true);
        }
    }

    /// <summary>
    /// A file held open for 300 ms, the way a scanner holds it (read, sharing read and write but not delete),
    /// does not make the folder move fail: the move waits and then goes through.
    /// </summary>
    [Test]
    public void MoveDirectory_WhileAFileInItIsHeldBriefly_WaitsAndMoves()
    {
        string from = Path.Combine(_temp, "BOB");
        string to = Path.Combine(_temp, "moved");
        Directory.CreateDirectory(from);
        string file = Path.Combine(from, "GAME.ATR");
        File.WriteAllBytes(file, new byte[] { 1, 2, 3 });

        FileStream holder = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using Timer release = new Timer(_ => holder.Dispose(), null, 300, Timeout.Infinite);

        LocalFileSystemBackend backend = new LocalFileSystemBackend();
        backend.MoveDirectory(SystemSecurityContext.Instance, from, to);

        Assert.That(File.Exists(Path.Combine(to, "GAME.ATR")), Is.True);
        Assert.That(Directory.Exists(from), Is.False);
    }

    /// <summary>
    /// A file held for longer than the wait still makes the move fail, with the error Windows gave.
    /// </summary>
    [Test]
    public void MoveDirectory_WhileAFileInItIsHeldForLong_FailsWithTheOriginalError()
    {
        string from = Path.Combine(_temp, "BOB");
        string to = Path.Combine(_temp, "moved");
        Directory.CreateDirectory(from);
        string file = Path.Combine(from, "GAME.ATR");
        File.WriteAllBytes(file, new byte[] { 1, 2, 3 });

        using FileStream holder = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        LocalFileSystemBackend backend = new LocalFileSystemBackend();
        IOException error = Assert.Throws<IOException>(() => backend.MoveDirectory(SystemSecurityContext.Instance, from, to))!;
        Assert.That(error.HResult & 0xFFFF, Is.EqualTo(5), "access denied, as Windows gave it");
        Assert.That(File.Exists(file), Is.True, "nothing moved");
    }
}
