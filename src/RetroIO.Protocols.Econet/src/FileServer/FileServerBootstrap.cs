//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using RetroIO.Server.Core.FileSystem;
using RetroIO.Storage.Core;

namespace RetroIO.Protocols.Econet.FileServer;

/// <summary>
/// Creates the directory layout a new file server needs.
/// </summary>
public static class FileServerBootstrap
{
    /// <summary>
    /// Creates the top of the storage's shared layout (the root, <c>users</c> and <c>public</c>) when it
    /// is missing, for a server whose root is that layout and is served as one disc.
    /// </summary>
    /// <param name="fileSystem">
    /// The file system used to check which directories exist.
    /// </param>
    /// <param name="rootDirectory">
    /// The root of the shared layout.
    /// </param>
    public static void EnsureSharedLayout(IFileSystemBackend fileSystem, string rootDirectory)
    {
        // No sample files and no USER folder: the root is the storage's shared layout, and each user's
        // home (users/<USER>/econet) is made at the user's first login.
        StorageLayout.EnsureTop(fileSystem, rootDirectory);
    }

    /// <summary>
    /// Creates the root directory, the disc directory and its USER directory when they are missing, then writes the sample files.
    /// </summary>
    /// <param name="fileSystem">
    /// The file system used to check which directories exist.
    /// </param>
    /// <param name="rootDirectory">
    /// The root directory of the file server.
    /// </param>
    /// <param name="discName">
    /// The disc name. The disc directory is named 0 followed by this name.
    /// </param>
    public static void EnsureLayout(IFileSystemBackend fileSystem, string rootDirectory, string discName)
    {
        EnsureLayoutIn(fileSystem, rootDirectory, "0" + discName);
    }

    /// <summary>
    /// Makes the root, the default disc's folder with that name, its USER folder and the sample files, when missing.
    /// </summary>
    /// <param name="fileSystem">
    /// The backend to make them through.
    /// </param>
    /// <param name="rootDirectory">
    /// The Econet root.
    /// </param>
    /// <param name="discDirectoryName">
    /// The disc's folder under the root, number and name ("1GAMES").
    /// </param>
    public static void EnsureLayoutIn(IFileSystemBackend fileSystem, string rootDirectory, string discDirectoryName)
    {
        string discPath = fileSystem.CombinePath(rootDirectory, discDirectoryName);
        string userPath = fileSystem.CombinePath(discPath, "USER");

        // Through the backend, never System.IO: the backend may be the VFS, Azure or a test double, and
        // its paths are not paths on the host disk.
        // The server does this for itself (start-up layout, the list of discs, finding users), not for a user, so it asks as the system.
        if (!fileSystem.DirectoryExists(SystemSecurityContext.Instance, rootDirectory))
            fileSystem.CreateDirectory(SystemSecurityContext.Instance, rootDirectory);

        if (!fileSystem.DirectoryExists(SystemSecurityContext.Instance, discPath))
            fileSystem.CreateDirectory(SystemSecurityContext.Instance, discPath);

        if (!fileSystem.DirectoryExists(SystemSecurityContext.Instance, userPath))
            fileSystem.CreateDirectory(SystemSecurityContext.Instance, userPath);

        EconetSampleCatalog.EnsureUserSamples(fileSystem, userPath);
    }
}
