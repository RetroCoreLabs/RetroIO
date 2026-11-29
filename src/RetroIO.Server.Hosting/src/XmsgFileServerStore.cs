//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;

using RetroIO.Protocols.Xmsg.Ndfs;
using RetroIO.Server.Hosting.Configuration;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;
using RetroIO.Storage.Providers;
using RetroIO.Storage.Providers.FileSources;

namespace RetroIO.Server.Hosting;

/// <summary>
/// Builds the store the XMSG node's file server (<c>*FA-SERVER</c>) serves, from the node settings: a
/// local folder, a TNFS server, or a <c>mounts.json</c> volume (plan, Phase 6).
/// </summary>
/// <remarks>
/// <para>
/// A plain local folder is served straight from disk (<see cref="FaUserFolders(string)"/>), so it keeps
/// the file sharing rules of an open <c>FileStream</c>; the storage layer has no share mode. Everything
/// else - TNFS, a read-only folder, a referenced mount - is opened as a file source and served through
/// <see cref="FileSourceFileSystemBackend"/>.
/// </para>
/// <para>
/// A TNFS mount connects at once, so an unreachable server fails here, at start-up, with its reason.
/// </para>
/// </remarks>
public static class XmsgFileServerStore
{
    /// <summary>
    /// The path the mount is seen at by the store; any fixed path works, the store is rooted there.
    /// </summary>
    private const string MountPath = "/fa-server";

    /// <summary>
    /// Builds the store, or returns null when the file server is switched off.
    /// </summary>
    /// <param name="config">
    /// The node settings.
    /// </param>
    /// <param name="tempCacheDir">
    /// The folder for the storage layer's temporary copies of open files.
    /// </param>
    /// <param name="registryMounts">
    /// The entries of <c>mounts.json</c>; needed only when <see cref="XmsgNodeServerConfiguration.FileServerMountRef"/>
    /// is set.
    /// </param>
    /// <param name="keepOpen">
    /// Receives the file source the store reads through, which the caller must dispose at shutdown;
    /// null for a plain local folder.
    /// </param>
    /// <returns>
    /// The store, or null when <see cref="XmsgNodeServerConfiguration.FileServerEnabled"/> is false.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the setting is incomplete or names a mount that does not exist.
    /// </exception>
    /// <exception cref="NotSupportedException">
    /// Thrown for a kind of storage other than <c>native</c> and <c>tnfs</c>.
    /// </exception>
    public static FaUserFolders? Build(
        XmsgNodeServerConfiguration config,
        string tempCacheDir,
        IReadOnlyList<UnifiedMountEntry>? registryMounts,
        out IDisposable? keepOpen)
    {
        if (config == null)
        {
            throw new ArgumentNullException(nameof(config));
        }

        keepOpen = null;
        if (!config.FileServerEnabled)
        {
            return null;
        }

        (string provider, string uri, bool readOnly) = StorageMountResolver.Resolve(
            "The XMSG file server", config.FileServerProvider, config.FileServerUri, config.FileServerMountRef, false, registryMounts);

        if (provider != "native" && provider != "tnfs")
        {
            throw new NotSupportedException(
                $"The XMSG file server's storage '{provider}' is not wired yet (native and tnfs are).");
        }

        if (provider == "native" && !readOnly)
        {
            return new FaUserFolders(uri);
        }

        // Every other case is served through a file source: a read-only folder, or a TNFS server.
        ServedSources sources = new ServedSources();
        try
        {
            IFileSource source = sources.Open(provider, uri, readOnly);
            FileSourceFileSystemBackend backend = new FileSourceFileSystemBackend(source, MountPath, tempCacheDir);
            FaUserFolders store = new FaUserFolders(backend, MountPath, provider + ":" + uri);
            keepOpen = sources;
            return store;
        }
        catch
        {
            sources.Dispose();
            throw;
        }
    }
}
