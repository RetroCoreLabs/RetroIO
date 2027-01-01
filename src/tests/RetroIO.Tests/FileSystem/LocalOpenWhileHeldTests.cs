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
/// A file on the local disk is opened while another program has it open for a moment, as a virus scanner has a new file.
/// </summary>
[TestFixture]
[Platform("Win")] // Only Windows refuses to open a file that another program has open.
public sealed class LocalOpenWhileHeldTests
{
    private string _file = string.Empty;

    /// <summary>
    /// Makes a file in a new folder.
    /// </summary>
    [SetUp]
    public void SetUp()
    {
        _file = Path.Combine(Directory.CreateTempSubdirectory("retroio-heldopen-").FullName, "GAME.ATR");
        File.WriteAllBytes(_file, new byte[] { 1, 2, 3 });
    }

    /// <summary>
    /// Deletes the folder.
    /// </summary>
    [TearDown]
    public void TearDown() => Directory.Delete(Path.GetDirectoryName(_file)!, true);

    /// <summary>
    /// The open waits until the other program is done. That one reads the file and lets others read and write; the plain
    /// way of opening shares with nobody, and the shared way cannot share with a program that allows no other.
    /// </summary>
    /// <param name="shareOpenFiles">
    /// Which of the two ways of opening is used.
    /// </param>
    [TestCase(false)]
    [TestCase(true)]
    public void OpenFile_WhileItIsHeldBriefly_WaitsAndOpens(bool shareOpenFiles)
    {
        FileStream holder = new FileStream(_file, FileMode.Open, FileAccess.Read, shareOpenFiles ? FileShare.None : FileShare.ReadWrite);
        using Timer release = new Timer(_ => holder.Dispose(), null, 300, Timeout.Infinite);

        using FileStream opened = new LocalFileSystemBackend(shareOpenFiles).OpenFile(SystemSecurityContext.Instance, _file, FileMode.Open, FileAccess.Read);

        Assert.That(opened.Length, Is.EqualTo(3));
    }

    /// <summary>
    /// A file that stays open gives the error of Windows, and is not emptied.
    /// </summary>
    [Test]
    public void OpenFile_WhileItIsHeldForLong_FailsWithTheOriginalError()
    {
        using (new FileStream(_file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            IOException error = Assert.Throws<IOException>(() => new LocalFileSystemBackend().OpenFile(SystemSecurityContext.Instance, _file, FileMode.Create, FileAccess.Write))!;
            Assert.That(error.HResult & 0xFFFF, Is.EqualTo(32), "a sharing violation, as Windows gave it");
        }

        Assert.That(new FileInfo(_file).Length, Is.EqualTo(3));
    }
}
