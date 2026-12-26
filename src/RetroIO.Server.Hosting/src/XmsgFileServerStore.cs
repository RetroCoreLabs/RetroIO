//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;

using RetroIO.Protocols.Xmsg.Ndfs;
using RetroIO.Server.Core.FileSystem;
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
/// Every pack is served through the storage layer with <see cref="RightsCheckingFileSystemBackend"/> in
/// front, so the logged-in user's rights decide what another user's files allow. A plain local folder
/// goes through <see cref="LocalFileSystemBackend"/> made to share open files as the file server always
/// did (a file being written can still be read). Everything else - TNFS, a read-only folder, a disk image,
/// a referenced mount - is opened as a file source and served through
/// <see cref="FileSourceFileSystemBackend"/>.
/// </para>
/// <para>
/// A pack's own rights check is on exactly when the pack's security is on (<see cref="FaPack"/>); the
/// single store made from a mounts.json volume reads the volume's settings instead. The owner of a file
/// is the user who created it; for an older file, the user whose folder holds it.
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
        return Build(config, tempCacheDir, registryMounts, null, null, out keepOpen);
    }

    /// <summary>
    /// Builds the store, with the rights check in front of it when it is a <c>mounts.json</c> volume.
    /// Returns null when the file server is switched off.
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
    /// <param name="folderRegistry">
    /// The folder settings objects the management API saves into; null to read the volume's settings
    /// straight from <paramref name="registryMounts"/>.
    /// </param>
    /// <param name="friends">
    /// The friend lists for the rights check; null when there is no user store.
    /// </param>
    /// <param name="keepOpen">
    /// Receives the file source the store reads through, which the caller must dispose at shutdown;
    /// null for a plain local folder.
    /// </param>
    /// <returns>
    /// The store, or null when <see cref="XmsgNodeServerConfiguration.FileServerEnabled"/> is false.
    /// </returns>
    /// <remarks>
    /// A store made from a <c>mounts.json</c> volume always goes through the storage layer with
    /// <see cref="RightsCheckingFileSystemBackend"/> in front of it, like an Econet disc made from a
    /// volume. The check reads the volume's <see cref="StorageFolderSettings.CheckRights"/> on every
    /// call, so switching it in the management tool reaches the running server. A local folder named
    /// straight in the node settings (no volume) is still served from disk, as before.
    /// </remarks>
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
        StorageFolderRegistry? folderRegistry,
        IFileFriendDirectory? friends,
        out IDisposable? keepOpen)
    {
        return Build(config, tempCacheDir, registryMounts, folderRegistry, friends, null, out keepOpen);
    }

    /// <summary>
    /// Builds the store, with the rights check in front of it when it is a <c>mounts.json</c> volume, and
    /// records that opening as the one the management API must use for the volume.
    /// Returns null when the file server is switched off.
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
    /// <param name="folderRegistry">
    /// The folder settings objects the management API saves into; null to read the volume's settings
    /// straight from <paramref name="registryMounts"/>.
    /// </param>
    /// <param name="friends">
    /// The friend lists for the rights check; null when there is no user store.
    /// </param>
    /// <param name="served">
    /// Receives the volume's storage, with its rights check, under <c>mount:</c> and the volume id, so the
    /// management API changes rights through the file server's own opening (and its rights cache) and
    /// the next file open sees the change with no restart. Null when nothing needs it.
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
        StorageFolderRegistry? folderRegistry,
        IFileFriendDirectory? friends,
        ServedStorages? served,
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

        StorageFolderSettings? volume = VolumeSettings(config.FileServerMountRef, registryMounts, folderRegistry);
        if (provider == "native" && !readOnly && volume == null)
        {
            return OverLocalFolder(uri, friends);
        }

        // Every other case is served through a file source: a volume, a read-only folder, or a TNFS server.
        ServedSources sources = new ServedSources();
        try
        {
            IFileSource source = sources.Open(provider, uri, readOnly);
            FileSourceFileSystemBackend backend = new FileSourceFileSystemBackend(source, MountPath, tempCacheDir);
            FaUserFolders store;
            if (volume == null)
            {
                store = Checked(backend, MountPath, provider + ":" + uri, friends);
            }
            else
            {
                RightsCheckingFileSystemBackend rights = new RightsCheckingFileSystemBackend(backend, volume, friends);
                store = new FaUserFolders(rights, MountPath, provider + ":" + uri);

                // The management API names this storage mount: and the volume id. Without this entry it
                // opened the volume a second time, with its own rights cache, and the file server went on
                // judging with the rights it had read before the change until it was restarted.
                served?.Add(StorageFolderRegistry.MountId(config.FileServerMountRef!), rights, MountPath);
            }

            keepOpen = sources;
            return store;
        }
        catch
        {
            sources.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Gets the folder settings of the <c>mounts.json</c> volume the single store is made from: the
    /// registry's object when there is a registry (the one the management API saves into), else the
    /// volume's own; null when the store is not made from a volume.
    /// </summary>
    /// <param name="mountRef">
    /// The volume id from the node settings, or null.
    /// </param>
    /// <param name="registryMounts">
    /// The entries of <c>mounts.json</c>.
    /// </param>
    /// <param name="folderRegistry">
    /// The settings objects the management API saves into, or null.
    /// </param>
    /// <returns>
    /// The settings the rights check reads, or null.
    /// </returns>
    private static StorageFolderSettings? VolumeSettings(
        string? mountRef,
        IReadOnlyList<UnifiedMountEntry>? registryMounts,
        StorageFolderRegistry? folderRegistry)
    {
        if (string.IsNullOrEmpty(mountRef) || registryMounts == null)
        {
            return null;
        }

        for (int i = 0; i < registryMounts.Count; i++)
        {
            if (string.Equals(registryMounts[i].VolumeId, mountRef, StringComparison.OrdinalIgnoreCase))
            {
                StorageFolderSettings? own = registryMounts[i].Folders;
                return folderRegistry != null
                    ? folderRegistry.GetOrAdd(StorageFolderRegistry.MountId(registryMounts[i].VolumeId), own)
                    : own ?? new StorageFolderSettings();
            }
        }

        return null;
    }

    /// <summary>
    /// Says whether the settings give the file server no storage of any kind: no mount, no kind or place, and no packs.
    /// </summary>
    /// <param name="config">
    /// The node settings.
    /// </param>
    /// <returns>
    /// True when nothing is set, so the file server uses its default folder
    /// (<see cref="XmsgNodeServerConfiguration.DefaultFileServerFolder"/>) unless the shared folder layout is used.
    /// </returns>
    public static bool HasNoStorage(XmsgNodeServerConfiguration config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return string.IsNullOrWhiteSpace(config.FileServerMountRef)
            && string.IsNullOrWhiteSpace(config.FileServerProvider)
            && string.IsNullOrWhiteSpace(config.FileServerUri)
            && (config.Packs == null || config.Packs.Count == 0);
    }

    /// <summary>
    /// Builds every pack the file server offers: the single store above as PACK-ONE (when it is set),
    /// then each entry of <see cref="XmsgNodeServerConfiguration.Packs"/>. Returns null when the file
    /// server is switched off.
    /// </summary>
    /// <param name="config">
    /// The node settings.
    /// </param>
    /// <param name="tempCacheDir">
    /// The folder for the storage layer's temporary copies of open files.
    /// </param>
    /// <param name="registryMounts">
    /// The entries of <c>mounts.json</c>; needed only for the single store's mount reference.
    /// </param>
    /// <param name="userExists">
    /// Answers whether the shared user store knows a user, for packs with security on; null when there
    /// is no user store.
    /// </param>
    /// <param name="keepOpen">
    /// Receives everything the packs read through, which the caller must dispose at shutdown; null when
    /// nothing needs closing.
    /// </param>
    /// <returns>
    /// The packs, or null when the file server is off.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when a setting is incomplete, or two packs end up with the same name (the message tells
    /// the user to set a name override).
    /// </exception>
    public static FaPackSet? BuildPacks(
        XmsgNodeServerConfiguration config,
        string tempCacheDir,
        IReadOnlyList<UnifiedMountEntry>? registryMounts,
        Func<string, bool>? userExists,
        out IDisposable? keepOpen)
    {
        return BuildPacks(config, tempCacheDir, registryMounts, userExists, null, out keepOpen);
    }

    /// <summary>
    /// Builds every pack the file server offers, with an archive client for packs set by
    /// <see cref="XmsgPackSetting.ArchiveMd5"/>.
    /// </summary>
    /// <param name="config">
    /// The node settings.
    /// </param>
    /// <param name="tempCacheDir">
    /// The folder for the storage layer's temporary copies of open files.
    /// </param>
    /// <param name="registryMounts">
    /// The entries of <c>mounts.json</c>; needed only for the single store's mount reference.
    /// </param>
    /// <param name="userExists">
    /// Answers whether the shared user store knows a user; null when there is no user store.
    /// </param>
    /// <param name="archive">
    /// The Norsk Data archive client; null when no pack comes from the archive.
    /// </param>
    /// <param name="keepOpen">
    /// Receives everything the packs read through, to dispose at shutdown.
    /// </param>
    /// <returns>
    /// The packs, or null when the file server is off.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when a setting is incomplete or two packs end up with the same name.
    /// </exception>
    public static FaPackSet? BuildPacks(
        XmsgNodeServerConfiguration config,
        string tempCacheDir,
        IReadOnlyList<UnifiedMountEntry>? registryMounts,
        Func<string, bool>? userExists,
        NdArchiveClient? archive,
        out IDisposable? keepOpen)
    {
        return BuildPacks(config, tempCacheDir, registryMounts, userExists, archive, null, out keepOpen);
    }

    /// <summary>
    /// Builds every pack the file server offers, and records where each came from so the management
    /// tool can change and close them one at a time (<see cref="CosmosPackHost"/>).
    /// </summary>
    /// <param name="config">
    /// The node settings.
    /// </param>
    /// <param name="tempCacheDir">
    /// The folder for the storage layer's temporary copies of open files.
    /// </param>
    /// <param name="registryMounts">
    /// The entries of <c>mounts.json</c>; needed only for the single store's mount reference.
    /// </param>
    /// <param name="userExists">
    /// Answers whether the shared user store knows a user; null when there is no user store.
    /// </param>
    /// <param name="archive">
    /// The Norsk Data archive client; null when no pack comes from the archive.
    /// </param>
    /// <param name="origins">
    /// Receives one entry per pack, in list order: its setting (null for the old single setting) and
    /// what it reads through. Null when the caller does not need them.
    /// </param>
    /// <param name="keepOpen">
    /// Receives everything the packs read through, to dispose at shutdown.
    /// </param>
    /// <returns>
    /// The packs, or null when the file server is off.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when a setting is incomplete or two packs end up with the same name.
    /// </exception>
    public static FaPackSet? BuildPacks(
        XmsgNodeServerConfiguration config,
        string tempCacheDir,
        IReadOnlyList<UnifiedMountEntry>? registryMounts,
        Func<string, bool>? userExists,
        NdArchiveClient? archive,
        List<CosmosPackOrigin>? origins,
        out IDisposable? keepOpen)
    {
        return BuildPacks(config, tempCacheDir, registryMounts, userExists, archive, origins, null, null, out keepOpen);
    }

    /// <summary>
    /// Builds every pack the file server offers, records where each came from, and puts the rights check
    /// in front of the single store when it is made from a <c>mounts.json</c> volume.
    /// </summary>
    /// <param name="config">
    /// The node settings.
    /// </param>
    /// <param name="tempCacheDir">
    /// The folder for the storage layer's temporary copies of open files.
    /// </param>
    /// <param name="registryMounts">
    /// The entries of <c>mounts.json</c>; needed only for the single store's mount reference.
    /// </param>
    /// <param name="userExists">
    /// Answers whether the shared user store knows a user; null when there is no user store.
    /// </param>
    /// <param name="archive">
    /// The Norsk Data archive client; null when no pack comes from the archive.
    /// </param>
    /// <param name="origins">
    /// Receives one entry per pack, in list order; null when the caller does not need them.
    /// </param>
    /// <param name="folderRegistry">
    /// The folder settings objects the management API saves into, or null.
    /// </param>
    /// <param name="friends">
    /// The friend lists for the rights check; null when there is no user store.
    /// </param>
    /// <param name="keepOpen">
    /// Receives everything the packs read through, to dispose at shutdown.
    /// </param>
    /// <returns>
    /// The packs, or null when the file server is off.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when a setting is incomplete or two packs end up with the same name.
    /// </exception>
    public static FaPackSet? BuildPacks(
        XmsgNodeServerConfiguration config,
        string tempCacheDir,
        IReadOnlyList<UnifiedMountEntry>? registryMounts,
        Func<string, bool>? userExists,
        NdArchiveClient? archive,
        List<CosmosPackOrigin>? origins,
        StorageFolderRegistry? folderRegistry,
        IFileFriendDirectory? friends,
        out IDisposable? keepOpen)
    {
        return BuildPacks(config, tempCacheDir, registryMounts, userExists, archive, origins, folderRegistry, friends, null, out keepOpen);
    }

    /// <summary>
    /// Builds every pack the file server offers, records where each came from, puts the rights check in
    /// front of the single store when it is made from a <c>mounts.json</c> volume, and records that
    /// opening as the one the management API must use for the volume.
    /// </summary>
    /// <param name="config">
    /// The node settings.
    /// </param>
    /// <param name="tempCacheDir">
    /// The folder for the storage layer's temporary copies of open files.
    /// </param>
    /// <param name="registryMounts">
    /// The entries of <c>mounts.json</c>; needed only for the single store's mount reference.
    /// </param>
    /// <param name="userExists">
    /// Answers whether the shared user store knows a user; null when there is no user store.
    /// </param>
    /// <param name="archive">
    /// The Norsk Data archive client; null when no pack comes from the archive.
    /// </param>
    /// <param name="origins">
    /// Receives one entry per pack, in list order; null when the caller does not need them.
    /// </param>
    /// <param name="folderRegistry">
    /// The folder settings objects the management API saves into, or null.
    /// </param>
    /// <param name="friends">
    /// The friend lists for the rights check; null when there is no user store.
    /// </param>
    /// <param name="served">
    /// Receives the single store's volume under <c>mount:</c> and the volume id, so a rights change made
    /// through the management API reaches the running file server; null when nothing needs it.
    /// </param>
    /// <param name="keepOpen">
    /// Receives everything the packs read through, to dispose at shutdown.
    /// </param>
    /// <returns>
    /// The packs, or null when the file server is off.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when a setting is incomplete or two packs end up with the same name.
    /// </exception>
    public static FaPackSet? BuildPacks(
        XmsgNodeServerConfiguration config,
        string tempCacheDir,
        IReadOnlyList<UnifiedMountEntry>? registryMounts,
        Func<string, bool>? userExists,
        NdArchiveClient? archive,
        List<CosmosPackOrigin>? origins,
        StorageFolderRegistry? folderRegistry,
        IFileFriendDirectory? friends,
        ServedStorages? served,
        out IDisposable? keepOpen)
    {
        return BuildPacks(config, tempCacheDir, registryMounts, userExists, archive, origins, folderRegistry, friends, served, null, null, out keepOpen);
    }

    /// <summary>
    /// Builds every pack the file server offers. With the storage's one root set, PACK-ONE is the shared
    /// layout on the shared storage: user BOB's files are <c>&lt;root&gt;/users/BOB/cosmos</c>, reached
    /// through the shared storage and its rights check like every other server, unless the node's own
    /// single store is set, which then wins as before.
    /// </summary>
    /// <param name="config">
    /// The node settings.
    /// </param>
    /// <param name="tempCacheDir">
    /// The folder for the storage layer's temporary copies of open files.
    /// </param>
    /// <param name="registryMounts">
    /// The entries of <c>mounts.json</c>; needed only for the single store's mount reference.
    /// </param>
    /// <param name="userExists">
    /// Answers whether the shared user store knows a user; null when there is no user store.
    /// </param>
    /// <param name="archive">
    /// The Norsk Data archive client; null when no pack comes from the archive.
    /// </param>
    /// <param name="origins">
    /// Receives one entry per pack, in list order; null when the caller does not need them.
    /// </param>
    /// <param name="folderRegistry">
    /// The folder settings objects the management API saves into, or null.
    /// </param>
    /// <param name="friends">
    /// The friend lists for the rights check; null when there is no user store.
    /// </param>
    /// <param name="served">
    /// Receives the single store's volume under <c>mount:</c> and the volume id; null when nothing needs it.
    /// </param>
    /// <param name="sharedStorage">
    /// The shared storage with its rights check (it may be a <see cref="FileSystemBackendSlot"/> filled at
    /// start-up); null when the layout is not used.
    /// </param>
    /// <param name="layoutRoot">
    /// The storage's one root (<see cref="StorageFolderSettings.Root"/>); null or empty when the layout is
    /// not used.
    /// </param>
    /// <param name="keepOpen">
    /// Receives everything the packs read through, to dispose at shutdown.
    /// </param>
    /// <returns>
    /// The packs, or null when the file server is off.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when a setting is incomplete or two packs end up with the same name.
    /// </exception>
    public static FaPackSet? BuildPacks(
        XmsgNodeServerConfiguration config,
        string tempCacheDir,
        IReadOnlyList<UnifiedMountEntry>? registryMounts,
        Func<string, bool>? userExists,
        NdArchiveClient? archive,
        List<CosmosPackOrigin>? origins,
        StorageFolderRegistry? folderRegistry,
        IFileFriendDirectory? friends,
        ServedStorages? served,
        IFileSystemBackend? sharedStorage,
        string? layoutRoot,
        out IDisposable? keepOpen)
    {
        ArgumentNullException.ThrowIfNull(config);
        keepOpen = null;
        if (!config.FileServerEnabled)
        {
            return null;
        }

        FaPackSet packs = new FaPackSet(userExists);
        DisposeAll owned = new DisposeAll();
        ImageCache cache = new ImageCache(ImageCacheFolder(config, tempCacheDir));
        try
        {
            // The old single setting is PACK-ONE, writable, security off: exactly what it served before.
            bool single = !string.IsNullOrEmpty(config.FileServerProvider)
                || !string.IsNullOrEmpty(config.FileServerUri)
                || !string.IsNullOrEmpty(config.FileServerMountRef);
            if (!single && sharedStorage != null && !string.IsNullOrWhiteSpace(layoutRoot))
            {
                // The shared layout: PACK-ONE is every user's cosmos area on the shared storage. Security
                // is on, because its users are the shared user store's users (with their passwords); the
                // rights are checked by the shared storage's own rights check, as for every other server.
                FaUserFolders layout = OverSharedLayout(sharedStorage, layoutRoot!, userExists);
                packs.Add(new FaPack(FaPackSet.DefaultPackName, layout, false, true));
                origins?.Add(new CosmosPackOrigin(FaPackSet.DefaultPackName, null, null));
            }
            else if (single || config.Packs.Count == 0)
            {
                FaUserFolders? first = Build(config, tempCacheDir, registryMounts, folderRegistry, friends, served, out IDisposable? firstOpen);
                // Its own list of things to close, so the store can be moved to a volume's new storage while the
                // server runs and the old one closed alone (CosmosPackHost.ReplaceSingleStore).
                DisposeAll firstOwn = new DisposeAll();
                firstOwn.Add(firstOpen);
                owned.Add(firstOwn);
                packs.Add(new FaPack(FaPackSet.DefaultPackName, first!, false, false));
                origins?.Add(new CosmosPackOrigin(FaPackSet.DefaultPackName, null, firstOwn));
            }

            for (int i = 0; i < config.Packs.Count; i++)
            {
                // Each pack gets its own list of things to close, so one pack can be closed alone.
                DisposeAll own = new DisposeAll();
                owned.Add(own);
                FaPack pack = OpenPack(config.Packs[i], i, tempCacheDir, cache, archive, packs, own, friends);
                packs.Add(pack);
                origins?.Add(new CosmosPackOrigin(pack.Name, config.Packs[i], own));
            }

            keepOpen = owned;
            return packs;
        }
        catch
        {
            owned.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Gets the folder packed images are unpacked into: the setting, or <c>image-cache</c> beside the
    /// temporary folder when it is empty.
    /// </summary>
    /// <param name="config">
    /// The node settings.
    /// </param>
    /// <param name="tempCacheDir">
    /// The folder for temporary copies of open files.
    /// </param>
    /// <returns>
    /// The image cache folder.
    /// </returns>
    public static string ImageCacheFolder(XmsgNodeServerConfiguration config, string tempCacheDir)
    {
        ArgumentNullException.ThrowIfNull(config);
        return string.IsNullOrWhiteSpace(config.ImageCacheFolder)
            ? System.IO.Path.Combine(tempCacheDir, "..", "image-cache")
            : config.ImageCacheFolder;
    }

    /// <summary>
    /// Opens one pack from its setting.
    /// </summary>
    /// <param name="setting">
    /// The pack setting.
    /// </param>
    /// <param name="index">
    /// Its place in the list, for messages.
    /// </param>
    /// <param name="tempCacheDir">
    /// The folder for temporary copies of open files.
    /// </param>
    /// <param name="cache">
    /// Where a packed image (<c>.img.gz</c>) is unpacked before it is served.
    /// </param>
    /// <param name="archive">
    /// The Norsk Data archive client, for a pack set by MD5; null when there is none.
    /// </param>
    /// <param name="existing">
    /// The packs already there, so an archive pack whose catalogue name is taken uses its override.
    /// </param>
    /// <param name="owned">
    /// Collects what must be closed at shutdown.
    /// </param>
    /// <returns>
    /// The pack.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the setting names neither or both of a folder and an image, or the pack has no name.
    /// </exception>
    public static FaPack OpenPack(
        XmsgPackSetting setting, int index, string tempCacheDir, ImageCache cache, NdArchiveClient? archive, FaPackSet? existing, DisposeAll owned)
    {
        return OpenPack(setting, index, tempCacheDir, cache, archive, existing, owned, null);
    }

    /// <summary>
    /// Opens one pack from its setting, with the rights check in front of its storage.
    /// </summary>
    /// <param name="setting">
    /// The pack setting.
    /// </param>
    /// <param name="index">
    /// Its place in the list, for messages.
    /// </param>
    /// <param name="tempCacheDir">
    /// The folder for temporary copies of open files.
    /// </param>
    /// <param name="cache">
    /// Where a packed image (<c>.img.gz</c>) is unpacked before it is served.
    /// </param>
    /// <param name="archive">
    /// The Norsk Data archive client, for a pack set by MD5; null when there is none.
    /// </param>
    /// <param name="existing">
    /// The packs already there, so an archive pack whose catalogue name is taken uses its override.
    /// </param>
    /// <param name="owned">
    /// Collects what must be closed at shutdown.
    /// </param>
    /// <param name="friends">
    /// The friend lists from the shared user store; null when there is none, so nobody is anybody's
    /// friend.
    /// </param>
    /// <returns>
    /// The pack. Its rights check is on exactly when its security is on.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the setting names neither or both of a folder and an image, or the pack has no name.
    /// </exception>
    public static FaPack OpenPack(
        XmsgPackSetting setting, int index, string tempCacheDir, ImageCache cache, NdArchiveClient? archive, FaPackSet? existing, DisposeAll owned, IFileFriendDirectory? friends)
    {
        ArgumentNullException.ThrowIfNull(setting);
        ArgumentNullException.ThrowIfNull(owned);
        bool hasFolder = !string.IsNullOrWhiteSpace(setting.Folder);
        bool hasImage = !string.IsNullOrWhiteSpace(setting.Image);
        bool hasArchive = !string.IsNullOrWhiteSpace(setting.ArchiveMd5);
        int kinds = (hasFolder ? 1 : 0) + (hasImage ? 1 : 0) + (hasArchive ? 1 : 0);
        if (kinds != 1)
        {
            throw new InvalidOperationException(
                "The file server's pack number " + (index + 1) + " must name exactly one of a folder, an image or an archive MD5.");
        }

        if (hasArchive)
        {
            return OpenArchivePack(setting, index, tempCacheDir, archive, existing, owned, friends);
        }

        if (hasFolder)
        {
            if (string.IsNullOrWhiteSpace(setting.NameOverride))
            {
                throw new InvalidOperationException(
                    "The file server's pack number " + (index + 1) + " is a folder, which has no pack name of its own. Set a name override.");
            }

            bool folderReadOnly = setting.ReadOnly ?? false;
            FaUserFolders folders;
            if (!folderReadOnly)
            {
                folders = OverLocalFolder(setting.Folder!, friends);
            }
            else
            {
                ServedSources folderSources = new ServedSources();
                owned.Add(folderSources);
                folders = OverSource(folderSources.Open("native", setting.Folder!, true), tempCacheDir, "native:" + setting.Folder, friends);
            }

            return new FaPack(setting.NameOverride!, folders, folderReadOnly, setting.Security);
        }

        // An image: read-only unless the setting says otherwise. A writable image is changed in place.
        bool readOnly = setting.ReadOnly ?? true;
        string imagePath = setting.Image!;
        if (ImageCache.IsPacked(imagePath))
        {
            // A packed image is unpacked once into the cache and always served read-only: the cached
            // copy is not the user's file, and a change to it would be lost.
            ArgumentNullException.ThrowIfNull(cache);
            imagePath = cache.Unpack(imagePath);
            readOnly = true;
        }

        ServedSources sources = new ServedSources();
        owned.Add(sources);
        IFileSource source = sources.Open("ndfs", imagePath, readOnly);
        string name = setting.NameOverride ?? string.Empty;
        if (string.IsNullOrWhiteSpace(name) && source is DriverFileSource driverSource)
        {
            // The pack name is written in the image itself.
            name = driverSource.Driver.VolumeLabel;
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            throw new InvalidOperationException(
                "The image " + setting.Image + " has no pack name of its own. Set a name override.");
        }

        return new FaPack(name, OverSource(source, tempCacheDir, "ndfs:" + setting.Image, friends), readOnly, setting.Security);
    }

    private static FaPack OpenArchivePack(
        XmsgPackSetting setting, int index, string tempCacheDir, NdArchiveClient? archive, FaPackSet? existing, DisposeAll owned, IFileFriendDirectory? friends)
    {
        if (archive == null)
        {
            throw new InvalidOperationException(
                "The file server's pack number " + (index + 1) + " comes from the Norsk Data archive, but no archive client was given.");
        }

        string md5 = setting.ArchiveMd5!.Trim();
        NdArchiveImage image = archive.FindAsync(md5).GetAwaiter().GetResult()
            ?? throw new InvalidOperationException("The Norsk Data archive has no image with MD5 " + md5 + ".");
        string path = archive.FetchAsync(image).GetAwaiter().GetResult();

        // The catalogue's pack name, unless another pack already has it; then the override.
        string name = image.PackName;
        if (string.IsNullOrWhiteSpace(name) || (existing != null && existing.Find(name) != null))
        {
            name = setting.NameOverride ?? string.Empty;
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            throw new InvalidOperationException(
                "The archive image " + md5 + " is named '" + image.PackName + "', which is taken or empty. Set a name override.");
        }

        // An archive image is a cached copy, so it is always read-only.
        ServedSources sources = new ServedSources();
        owned.Add(sources);
        IFileSource source = sources.Open("ndfs", path, true);
        return new FaPack(name, OverSource(source, tempCacheDir, "archive:" + md5, friends), true, setting.Security);
    }

    /// <summary>
    /// Serves every user's cosmos area of the shared layout: <c>(BOB)FILE</c> is
    /// <c>&lt;root&gt;/users/BOB/cosmos/FILE</c> on the shared storage, through its rights check.
    /// </summary>
    /// <param name="sharedStorage">
    /// The shared storage, with its rights check.
    /// </param>
    /// <param name="layoutRoot">
    /// The storage's one root.
    /// </param>
    /// <param name="userExists">
    /// Answers whether the shared user store knows a user, whose area is then made on first use; null
    /// makes none.
    /// </param>
    /// <returns>
    /// The user folders.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="sharedStorage"/> is null.
    /// </exception>
    public static FaUserFolders OverSharedLayout(IFileSystemBackend sharedStorage, string layoutRoot, Func<string, bool>? userExists)
    {
        ArgumentNullException.ThrowIfNull(sharedStorage);

        // Joined by hand with a forward slash: the storage may be a slot not filled yet, so its own
        // CombinePath cannot be asked here. Every storage takes a forward slash.
        string users = layoutRoot.TrimEnd('/', '\\') + "/" + StorageLayout.UsersFolder;
        return new FaUserFolders(sharedStorage, users, "layout:" + users, StorageLayout.CosmosArea, userExists);
    }

    private static FaUserFolders OverSource(IFileSource source, string tempCacheDir, string location, IFileFriendDirectory? friends)
    {
        FileSourceFileSystemBackend backend = new FileSourceFileSystemBackend(source, MountPath, tempCacheDir);
        return Checked(backend, MountPath, location, friends);
    }

    /// <summary>
    /// Serves a local folder of user folders through the storage layer, sharing open files as the file
    /// server always did, with the pack's rights check in front.
    /// </summary>
    /// <param name="folder">
    /// The folder that holds one folder per user.
    /// </param>
    /// <param name="friends">
    /// The friend lists, or null.
    /// </param>
    /// <returns>
    /// The user folders.
    /// </returns>
    private static FaUserFolders OverLocalFolder(string folder, IFileFriendDirectory? friends)
    {
        string full = System.IO.Path.GetFullPath(folder);
        return Checked(new LocalFileSystemBackend(true), full, full, friends);
    }

    /// <summary>
    /// Puts a pack's own rights check in front of a storage and serves its user folders through it. The
    /// check is off until the pack is made (<see cref="FaPack"/> switches it with the pack's security).
    /// A file's owner is the user who created it, kept with the file; for an older file it is the user
    /// whose folder holds it, found with the home folder pattern <c>&lt;root&gt;/{user}</c> (on a SINTRAN
    /// disk image the image itself names the user).
    /// </summary>
    /// <param name="backend">
    /// The storage.
    /// </param>
    /// <param name="root">
    /// The folder on the storage that holds one folder per user.
    /// </param>
    /// <param name="location">
    /// How the storage is named in logs.
    /// </param>
    /// <param name="friends">
    /// The friend lists, or null.
    /// </param>
    /// <returns>
    /// The user folders, with <see cref="FaUserFolders.PackRights"/> set.
    /// </returns>
    private static FaUserFolders Checked(IFileSystemBackend backend, string root, string location, IFileFriendDirectory? friends)
    {
        string top = backend.GetFullPath(root).Replace('\\', '/').Trim('/');
        StorageFolderSettings rights = new StorageFolderSettings
        {
            HomeFolderPattern = top + "/" + StorageFolderSettings.UserToken,
        };
        FaUserFolders folders = new FaUserFolders(new RightsCheckingFileSystemBackend(backend, rights, friends), root, location);
        folders.PackRights = rights;
        return folders;
    }

    /// <summary>
    /// Closes a list of things together, in the order they were added.
    /// </summary>
    public sealed class DisposeAll : IDisposable
    {
        private readonly List<IDisposable> _items = new List<IDisposable>();

        /// <summary>
        /// Adds something to close; null is ignored.
        /// </summary>
        /// <param name="item">
        /// The thing to close.
        /// </param>
        public void Add(IDisposable? item)
        {
            if (item != null)
            {
                lock (_items)
                {
                    _items.Add(item);
                }
            }
        }

        /// <summary>
        /// Closes everything added.
        /// </summary>
        public void Dispose()
        {
            lock (_items)
            {
                for (int i = 0; i < _items.Count; i++)
                {
                    _items[i].Dispose();
                }

                _items.Clear();
            }
        }
    }
}
