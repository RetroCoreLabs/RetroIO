//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Diagnostics;
using System.IO;
using NUnit.Framework;

namespace RetroIO.Tests.Security;

/// <summary>
/// The two kinds of folder link a test can make.
/// </summary>
public enum FolderLinkKind
{
    /// <summary>
    /// A symbolic link. On Windows it needs developer mode or admin rights.
    /// </summary>
    Symlink,

    /// <summary>
    /// A directory junction. Windows only; it needs no special rights.
    /// </summary>
    Junction,
}

/// <summary>
/// Makes folder links for the escape tests, and skips the test with a reason when the link cannot be made.
/// </summary>
public static class LinkMaker
{
    /// <summary>
    /// Makes a folder link, or ends the test as skipped with the reason.
    /// </summary>
    /// <param name="kind">
    /// Which kind of link to make.
    /// </param>
    /// <param name="link">
    /// Where the link goes. It must not exist.
    /// </param>
    /// <param name="target">
    /// The folder the link points at.
    /// </param>
    public static void MakeFolderLinkOrSkip(FolderLinkKind kind, string link, string target)
    {
        if (kind == FolderLinkKind.Symlink)
        {
            try
            {
                Directory.CreateSymbolicLink(link, target);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Assert.Ignore("A symbolic link cannot be made here (on Windows it needs developer mode or admin rights): " + e.Message);
            }

            return;
        }

        if (!OperatingSystem.IsWindows())
        {
            Assert.Ignore("Directory junctions exist only on Windows.");
        }

        ProcessStartInfo start = new ProcessStartInfo("cmd.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.ArgumentList.Add("/c");
        start.ArgumentList.Add("mklink");
        start.ArgumentList.Add("/J");
        start.ArgumentList.Add(link);
        start.ArgumentList.Add(target);
        using Process? process = Process.Start(start);
        if (process == null)
        {
            Assert.Ignore("cmd.exe could not be started to make a junction.");
            return;
        }

        string error = process.StandardError.ReadToEnd();
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0 || !Directory.Exists(link))
        {
            Assert.Ignore("A directory junction cannot be made here: " + error);
        }
    }

    /// <summary>
    /// Makes a file symbolic link, or ends the test as skipped with the reason. A file cannot be
    /// a junction, so there is no other kind to try.
    /// </summary>
    /// <param name="link">
    /// Where the link goes. It must not exist.
    /// </param>
    /// <param name="target">
    /// The file the link points at.
    /// </param>
    public static void MakeFileLinkOrSkip(string link, string target)
    {
        try
        {
            File.CreateSymbolicLink(link, target);
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            Assert.Ignore("A file symbolic link cannot be made here (on Windows it needs developer mode or admin rights): " + e.Message);
        }
    }

    /// <summary>
    /// Removes a folder link without touching what it points at, then removes a test folder.
    /// </summary>
    /// <param name="link">
    /// The link, which may not exist.
    /// </param>
    /// <param name="folder">
    /// The test folder to remove after the link.
    /// </param>
    public static void RemoveLinkThenFolder(string link, string folder)
    {
        if (new FileInfo(link).LinkTarget != null)
        {
            // Deleting a link folder removes only the link.
            Directory.Delete(link);
        }

        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
