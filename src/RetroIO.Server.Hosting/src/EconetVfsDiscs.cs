//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using RetroIO.Protocols.Econet.Server;
using RetroIO.Server.Core.FileSystem;
using RetroIO.Server.Hosting.Configuration;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;
using RetroIO.Storage.Providers;

namespace RetroIO.Server.Hosting;

/// <summary>
/// Composes the Econet file server's backend from <c>econet-config.json</c> <c>Discs[]</c>: one VFS mount
/// per disc, wrapped in a <see cref="CompositeVfsFileSystemBackend"/> so a single server can mix discs
/// on different mounts. When no discs are configured this is a no-op and the Econet server keeps the
/// shared single-root backend (back-compat).
/// </summary>
public static class EconetVfsDiscs
{
    /// <summary>
    /// Registers a VFS-disc-composite <see cref="EconetFileSystem"/> when the config declares
    /// <c>Discs[]</c>; otherwise does nothing. MUST be called BEFORE <c>AddEconetFileServer</c> so its
    /// back-compat default does not clobber this override.
    /// </summary>
    /// <param name="services">
    /// The DI services.
    /// </param>
    /// <param name="config">
    /// The loaded Econet configuration.
    /// </param>
    /// <param name="tempCacheDir">
    /// Directory for the adapters' materialized temp files.
    /// </param>
    /// <param name="mountsConfigPath">
    /// Path to the shared unified <c>mounts.json</c> registry (null = the default RetroFS location).
    /// Only read when a disc uses <c>MountRef</c>; ignored otherwise.
    /// </param>
    public static IServiceCollection AddEconetVfsDiscs(
        this IServiceCollection services,
        EconetServerConfiguration config,
        string tempCacheDir,
        string? mountsConfigPath = null)
    {
        if (config.Discs == null || config.Discs.Count == 0)
            return services; // back-compat: no VFS discs, keep the shared single-root backend

        // The one list of mounted volumes while RetroServer runs (mounts.json). A disc made from a volume is
        // told through it when the volume's storage changes, and moves to the new storage at once.
        MountRegistry mountRegistry = MountRegistry.Registered(
            services, mountsConfigPath ?? UnifiedMountConfigStore.GetDefaultConfigPath());

        // Only touch the shared mount registry (mounts.json) when at least one disc references it by
        // MountRef — a pure inline (Provider/Uri) config never needs the file to exist.
        IReadOnlyList<UnifiedMountEntry>? registryMounts = null;
        if (AnyDiscUsesMountRef(config.Discs))
        {
            registryMounts = mountRegistry.Load().Mounts;
        }

        // Each disc's folder settings, in objects the management API saves into, so a change reaches the
        // next login with no restart.
        StorageFolderRegistry folderRegistry = RegisteredFolderRegistry(services);
        EconetDiscFolders discFolders = BuildDiscFolders(config, registryMounts, folderRegistry);
        services.AddSingleton(discFolders);

        // The discs are opened when the server is made, at start-up, because the rights check in front
        // of each disc needs the user store's friend lists from the services. Every holder of a disc
        // (the server, and the management API through ServedStorages) gets this one opening.
        ServedStorages served = RegisteredServedStorages(services);
        services.TryAddSingleton<EconetDiscStates>();
        services.AddSingleton(sp =>
        {
            // The volumes as they are when the discs are opened, not as they were when the services were added.
            IReadOnlyList<UnifiedMountEntry>? mountsNow = registryMounts == null ? null : mountRegistry.Load().Mounts;
            IFileFriendDirectory? friends = RetroServerHostingExtensions.FriendsOf(sp);
            List<OpenedDisc> opened = new List<OpenedDisc>();
            EconetDiscStates states = sp.GetRequiredService<EconetDiscStates>();
            (CompositeVfsFileSystemBackend composite, ServedSources sources) = BuildComposite(
                config, tempCacheDir, mountsNow, folderRegistry, friends, served, opened, states);

            // Every disc problem is logged in plain words, and shown on the disc's row in the settings window.
            ILogger logger = sp.GetRequiredService<ILoggerFactory>().CreateLogger("RetroIO.Protocols.Econet.Discs");
            EconetDiscState[] stateList = states.Discs();
            for (int i = 0; i < stateList.Length; i++)
            {
                if (stateList[i].Problem.Length != 0)
                {
                    logger.LogError("Econet disc {Disc} ({Source}) cannot be opened: {Problem}", stateList[i].Name, stateList[i].Source, stateList[i].Problem);
                }
            }

            if (states.Problem.Length != 0)
            {
                logger.LogError("Econet does not start: {Problem}", states.Problem);
            }
            mountRegistry.AddUser(new EconetDiscMountUser(composite, sources, opened, discFolders, served, friends, tempCacheDir));
            return new OpenedDiscs(composite, sources);
        });

        // DI owns the sources so they are closed at shutdown. A factory on purpose: the container
        // disposes only what it creates, never an instance handed to it ready-made.
        services.AddSingleton(sp => sp.GetRequiredService<OpenedDiscs>().Sources);
        services.AddSingleton(sp => new EconetFileSystem(sp.GetRequiredService<OpenedDiscs>().Composite));

        return services;
    }

    /// <summary>
    /// Opens the discs of econet-config.json <c>Discs</c> for one run of the Econet file server, from the settings as
    /// read at that start: the volumes as saved now, each disc's state into <paramref name="states"/>, the openings put
    /// on the served storages list and the run put on the volume list, so a volume change reaches it. Disposing the
    /// result undoes all of that and closes the discs' storages (the common module structure, 2026-12-26).
    /// </summary>
    /// <param name="config">
    /// The settings as read at this start; must list discs.
    /// </param>
    /// <param name="tempCacheDir">
    /// Directory for the adapters' materialized temp files.
    /// </param>
    /// <param name="mountRegistry">
    /// The list of mounted volumes.
    /// </param>
    /// <param name="folderRegistry">
    /// The registry of the folder settings objects the running servers hold.
    /// </param>
    /// <param name="served">
    /// The list of storages the running servers have open.
    /// </param>
    /// <param name="friends">
    /// The friend lists for the rights check, or null.
    /// </param>
    /// <param name="states">
    /// Receives how each disc fared.
    /// </param>
    /// <param name="logger">
    /// Where each disc problem is logged.
    /// </param>
    /// <returns>
    /// What the run serves.
    /// </returns>
    public static EconetFileServerBackend OpenForRun(
        EconetServerConfiguration config,
        string tempCacheDir,
        MountRegistry mountRegistry,
        StorageFolderRegistry folderRegistry,
        ServedStorages served,
        IFileFriendDirectory? friends,
        EconetDiscStates states,
        ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(mountRegistry);
        ArgumentNullException.ThrowIfNull(states);
        ArgumentNullException.ThrowIfNull(logger);
        IReadOnlyList<UnifiedMountEntry>? mountsNow = AnyDiscUsesMountRef(config.Discs!) ? mountRegistry.Load().Mounts : null;
        EconetDiscFolders discFolders = BuildDiscFolders(config, mountsNow, folderRegistry);
        List<OpenedDisc> opened = new List<OpenedDisc>();
        (CompositeVfsFileSystemBackend composite, ServedSources sources) = BuildComposite(
            config, tempCacheDir, mountsNow, folderRegistry, friends, served, opened, states);
        LogProblems(states, logger);
        EconetDiscMountUser user = new EconetDiscMountUser(composite, sources, opened, discFolders, served, friends, tempCacheDir);
        mountRegistry.AddUser(user);
        return new EconetFileServerBackend(composite, discFolders, () =>
        {
            mountRegistry.RemoveUser(user);
            for (int i = 0; i < opened.Count; i++)
            {
                served.Remove(StorageFolderRegistry.EconetDiscId(opened[i].Disc.Index), opened[i].Rights);
                if (!string.IsNullOrEmpty(opened[i].Disc.MountRef))
                {
                    served.Remove(StorageFolderRegistry.MountId(opened[i].Disc.MountRef!), opened[i].Rights);
                }
            }

            sources.Dispose();
        });
    }

    // Every disc problem in plain words, and the problem of the set as a whole.
    private static void LogProblems(EconetDiscStates states, ILogger logger)
    {
        EconetDiscState[] stateList = states.Discs();
        for (int i = 0; i < stateList.Length; i++)
        {
            if (stateList[i].Problem.Length != 0)
            {
                logger.LogError("Econet disc {Disc} ({Source}) cannot be opened: {Problem}", stateList[i].Name, stateList[i].Source, stateList[i].Problem);
            }
        }

        if (states.Problem.Length != 0)
        {
            logger.LogError("Econet does not start: {Problem}", states.Problem);
        }
    }

    /// <summary>
    /// Gets the list of storages the running servers have open, already added to the services, or adds
    /// one now. One list for the whole host: the Econet discs and the XMSG file server both put their
    /// openings in it, and the management API changes rights through them, so a change reaches the
    /// running server at its next file open with no restart.
    /// </summary>
    /// <param name="services">
    /// The host's services.
    /// </param>
    /// <returns>
    /// The list.
    /// </returns>
    public static ServedStorages RegisteredServedStorages(IServiceCollection services)
    {
        for (int i = 0; i < services.Count; i++)
        {
            if (services[i].ServiceType == typeof(ServedStoragesSlot) && services[i].ImplementationInstance is ServedStoragesSlot found)
            {
                return found.Served;
            }
        }

        ServedStorages made = new ServedStorages();
        services.AddSingleton(new ServedStoragesSlot(made));

        // Asking for the served storages opens the Econet discs first (when there are any), so the
        // management API never finds the list empty and opens a disc a second time.
        services.AddSingleton(sp =>
        {
            sp.GetService<OpenedDiscs>();
            return made;
        });
        return made;
    }

    /// <summary>
    /// Holds the one list of served storages, so a second caller finds the list the first one added.
    /// </summary>
    private sealed class ServedStoragesSlot
    {
        public ServedStoragesSlot(ServedStorages served)
        {
            Served = served;
        }

        public ServedStorages Served { get; }
    }

    /// <summary>
    /// The discs as opened once for the Econet server: the composite it serves and the sources to close.
    /// </summary>
    private sealed class OpenedDiscs : IDisposable
    {
        public OpenedDiscs(CompositeVfsFileSystemBackend composite, ServedSources sources)
        {
            Composite = composite;
            Sources = sources;
        }

        public CompositeVfsFileSystemBackend Composite { get; }

        public ServedSources Sources { get; }

        // Closing twice is harmless: the set is empty after the first close.
        public void Dispose()
        {
            Sources.Dispose();
        }
    }

    /// <summary>
    /// Picks the settings object the rights check of a disc reads: the disc's own when any value in it is
    /// set (the rights switch counts), else the volume's when it is made from a volume with any value set,
    /// else the disc's own. The same object stays in use while the server runs, so switching the check on
    /// or off in it reaches the server at once; a disc that starts using the other object needs a restart.
    /// </summary>
    /// <param name="own">
    /// The disc's own settings.
    /// </param>
    /// <param name="volume">
    /// The settings of the volume the disc is made from, or null.
    /// </param>
    /// <returns>
    /// The settings object the rights check reads.
    /// </returns>
    public static StorageFolderSettings RightsSettingsOf(StorageFolderSettings own, StorageFolderSettings? volume)
    {
        if (StorageFolderRegistry.HasAnySetting(own) || !own.CheckRights)
        {
            return own;
        }

        if (volume != null && (StorageFolderRegistry.HasAnySetting(volume) || !volume.CheckRights))
        {
            return volume;
        }

        return own;
    }

    /// <summary>
    /// Builds the folder settings of each configured disc: its own from econet-config.json, and those of
    /// the mounts.json volume it is made from. The objects are kept in the registry under the disc's id
    /// and the volume's id, so a save through the management API changes the objects the server reads.
    /// </summary>
    /// <param name="config">
    /// The loaded Econet configuration.
    /// </param>
    /// <param name="registryMounts">
    /// The entries of mounts.json; may be null when no disc uses a <c>MountRef</c>.
    /// </param>
    /// <param name="folderRegistry">
    /// The registry of the objects the running servers hold.
    /// </param>
    /// <returns>
    /// The settings of each disc, by its folder name under the Econet root.
    /// </returns>
    public static EconetDiscFolders BuildDiscFolders(
        EconetServerConfiguration config,
        IReadOnlyList<UnifiedMountEntry>? registryMounts,
        StorageFolderRegistry folderRegistry)
    {
        EconetDiscFolders folders = new EconetDiscFolders();
        List<EconetDiscConfiguration>? discs = config.Discs;
        if (discs == null)
        {
            return folders;
        }

        for (int i = 0; i < discs.Count; i++)
        {
            EconetDiscConfiguration disc = discs[i];
            StorageFolderSettings own = folderRegistry.GetOrAdd(StorageFolderRegistry.EconetDiscId(disc.Index), disc.Folders);

            StorageFolderSettings? volume = null;
            if (!string.IsNullOrEmpty(disc.MountRef) && registryMounts != null)
            {
                for (int j = 0; j < registryMounts.Count; j++)
                {
                    if (string.Equals(registryMounts[j].VolumeId, disc.MountRef, StringComparison.OrdinalIgnoreCase))
                    {
                        volume = folderRegistry.GetOrAdd(StorageFolderRegistry.MountId(registryMounts[j].VolumeId), registryMounts[j].Folders);
                        break;
                    }
                }
            }

            // A disk image (provider ndfs, see ServedSources.Open) keeps its own native layout; a folder (native,
            // tnfs, ftp, sftp) gets one home per user, users/USER/econet, as the storage layout does.
            (string provider, _, _) = ResolveDiscMount(disc, registryMounts);
            folders.Add(disc.ResolveDirName(), own, volume, IsImageProvider(provider));
        }

        return folders;
    }

    /// <summary>
    /// Tells whether a disc provider opens a disk image rather than a folder.
    /// </summary>
    /// <param name="provider">
    /// The disc's provider, as <see cref="ServedSources.Open"/> takes it.
    /// </param>
    /// <returns>
    /// True for ndfs (a SINTRAN disk image); false for native, tnfs, ftp and sftp, which are folders.
    /// </returns>
    public static bool IsImageProvider(string provider)
    {
        return string.Equals(provider, "ndfs", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Gets the folder settings registry already added to the services, or adds a new one now. One object
    /// for the whole host, so the management API finds the objects the servers read.
    /// </summary>
    /// <param name="services">
    /// The host's services.
    /// </param>
    /// <returns>
    /// The registry.
    /// </returns>
    public static StorageFolderRegistry RegisteredFolderRegistry(IServiceCollection services)
    {
        for (int i = 0; i < services.Count; i++)
        {
            if (services[i].ServiceType == typeof(StorageFolderRegistry) && services[i].ImplementationInstance is StorageFolderRegistry found)
            {
                return found;
            }
        }

        StorageFolderRegistry made = new StorageFolderRegistry();
        services.AddSingleton(made);
        return made;
    }

    /// <summary>
    /// Returns true when any disc defines a <c>MountRef</c> (so the registry must be loaded).
    /// </summary>
    private static bool AnyDiscUsesMountRef(List<EconetDiscConfiguration> discs)
    {
        for (int i = 0; i < discs.Count; i++)
        {
            if (!string.IsNullOrEmpty(discs[i].MountRef))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Builds the composite backend and the file sources it serves from the configured discs.
    /// Pure (no DI) so it can be unit-tested directly. The caller closes the returned <see cref="ServedSources"/>.
    /// </summary>
    /// <param name="config">
    /// The loaded Econet configuration (its <c>Discs[]</c> drive the composite).
    /// </param>
    /// <param name="tempCacheDir">
    /// Directory for the adapters' materialized temp files.
    /// </param>
    /// <param name="registryMounts">
    /// The shared mount registry (the entries from <c>mounts.json</c>), used to resolve a disc's
    /// <c>MountRef</c> into a concrete provider/uri/read-only definition. May be null when no disc uses a
    /// <c>MountRef</c>; a <c>MountRef</c> with a null or non-matching registry throws.
    /// </param>
    /// <param name="folderRegistry">
    /// The registry of the settings objects the running servers hold, so the rights check of each disc
    /// reads the object the management API saves into. Null: each disc's settings from the configuration.
    /// </param>
    /// <param name="friends">
    /// The friend lists for the rights check. Null: nobody is anybody's friend.
    /// </param>
    /// <param name="served">
    /// Receives each disc, as the server uses it, under its storage id; null when nobody needs them.
    /// </param>
    /// <remarks>
    /// Every disc gets the rights check in front of it. It checks only when the disc's settings (or the
    /// settings of the volume it is made from) switch it on with CheckRights; otherwise every call passes
    /// as before.
    /// </remarks>
    /// <param name="opened">
    /// Receives each disc as it was opened, so a disc made from a volume can be moved to the volume's new storage
    /// while the server runs; null when nobody needs them.
    /// </param>
    /// <param name="states">
    /// Receives how each disc fared and whether the default disc is one of them. With a list, a disc that cannot be
    /// opened is left out and its problem kept in the list; null: such a disc throws, as before.
    /// </param>
    public static (CompositeVfsFileSystemBackend Composite, ServedSources Sources) BuildComposite(
        EconetServerConfiguration config,
        string tempCacheDir,
        IReadOnlyList<UnifiedMountEntry>? registryMounts = null,
        StorageFolderRegistry? folderRegistry = null,
        IFileFriendDirectory? friends = null,
        ServedStorages? served = null,
        List<OpenedDisc>? opened = null,
        EconetDiscStates? states = null)
    {
        // One set holds every disc's open source, closed together.
        ServedSources sources = new ServedSources();
        try
        {
        List<CompositeVfsFileSystemBackend.DiscMount> mounts = new List<CompositeVfsFileSystemBackend.DiscMount>();
        List<EconetDiscConfiguration> discs = config.Discs!;
        EconetDiscState[] stateList = new EconetDiscState[discs.Count];
        for (int i = 0; i < discs.Count; i++)
        {
            EconetDiscConfiguration disc = discs[i];
            string from = !string.IsNullOrEmpty(disc.MountRef) ? "volume " + disc.MountRef : (disc.Provider ?? string.Empty) + " " + (disc.Uri ?? string.Empty);

            // Resolve the disc's mount definition: either MountRef → the shared registry, or inline
            // Provider/Uri. This yields the (provider, uri, readOnly) triple that the rest of the loop
            // treats uniformly, so a referenced mount and an inline mount go through the same support gate.
            string provider;
            string uri;
            bool readOnly;
            IFileSource source;
            try
            {
                (provider, uri, readOnly) = ResolveDiscMount(disc, registryMounts);

                // Opening a tnfs disc CONNECTS at once. A dead or unreachable server therefore fails
                // here, with its reason, rather than a disc silently vanishing.
                source = sources.Open(provider, uri, readOnly);
            }
            catch (Exception ex) when (states != null && ex is not OutOfMemoryException)
            {
                // With a list to report into, one bad disc does not close the others: it is left out, and its row
                // in the Econet settings window says why (Ronny, 2026-12-26). The default-disc check below fails the
                // Econet start when it is the default disc.
                stateList[i] = new EconetDiscState(disc.Index, disc.AcornName, from.Trim(), ex.Message);
                continue;
            }

            stateList[i] = new EconetDiscState(disc.Index, disc.AcornName, from.Trim(), string.Empty);
            string dirName = disc.ResolveDirName();

            // Each disc's bridge is rooted at that disc's path under the logical Econet root.
            string hostRoot = config.RootDirectory.Replace('\\', '/').TrimEnd('/') + "/" + dirName;
            FileSourceFileSystemBackend backend = new FileSourceFileSystemBackend(source, hostRoot, tempCacheDir);

            // The rights check sits in front of each disc, as in front of the shared storage, so it is the
            // one place rights are checked.
            StorageFolderSettings rightsSettings = DiscRightsSettings(disc, registryMounts, folderRegistry);
            RightsCheckingFileSystemBackend rights = new RightsCheckingFileSystemBackend(backend, rightsSettings, friends);
            served?.Add(StorageFolderRegistry.EconetDiscId(disc.Index), rights, hostRoot);

            // A disc made from a mounts.json volume is also that volume to the management API (mount: and
            // the volume id). Without this the API opened the volume a second time, with its own rights
            // cache, and the server judged with the rights from before the change until a restart.
            if (!string.IsNullOrEmpty(disc.MountRef))
            {
                served?.Add(StorageFolderRegistry.MountId(disc.MountRef), rights, hostRoot);
            }
            opened?.Add(new OpenedDisc(disc, dirName, hostRoot, source, rights, rightsSettings));
            mounts.Add(new CompositeVfsFileSystemBackend.DiscMount(dirName, rights));
        }

        CompositeVfsFileSystemBackend composite =
            new CompositeVfsFileSystemBackend(config.RootDirectory, mounts.ToArray());
        states?.Set(stateList, EconetDiscStates.DefaultDiscProblem(stateList, config.DiscName));
        return (composite, sources);
        }
        catch
        {
            sources.Dispose();
            throw;
        }
    }

    // The settings object the rights check of one disc reads: from the registry when there is one (the
    // objects the management API saves into), else straight from the configuration.
    private static StorageFolderSettings DiscRightsSettings(
        EconetDiscConfiguration disc,
        IReadOnlyList<UnifiedMountEntry>? registryMounts,
        StorageFolderRegistry? folderRegistry)
    {
        StorageFolderSettings own = folderRegistry != null
            ? folderRegistry.GetOrAdd(StorageFolderRegistry.EconetDiscId(disc.Index), disc.Folders)
            : disc.Folders ?? new StorageFolderSettings();

        StorageFolderSettings? volume = null;
        if (!string.IsNullOrEmpty(disc.MountRef) && registryMounts != null)
        {
            for (int j = 0; j < registryMounts.Count; j++)
            {
                if (string.Equals(registryMounts[j].VolumeId, disc.MountRef, StringComparison.OrdinalIgnoreCase))
                {
                    volume = folderRegistry != null
                        ? folderRegistry.GetOrAdd(StorageFolderRegistry.MountId(registryMounts[j].VolumeId), registryMounts[j].Folders)
                        : registryMounts[j].Folders;
                    break;
                }
            }
        }

        return RightsSettingsOf(own, volume);
    }

    /// <summary>
    /// Resolves a disc's effective mount definition. A <c>MountRef</c> disc looks its provider/uri/read-only
    /// up in the shared registry (and may NOT also carry inline Provider/Uri); an inline disc uses its own
    /// Provider/Uri. A referenced read-only mount stays read-only even if the disc doesn't ask for it — the
    /// disc can only ADD restriction, never remove it.
    /// </summary>
    private static (string Provider, string Uri, bool ReadOnly) ResolveDiscMount(
        EconetDiscConfiguration disc,
        IReadOnlyList<UnifiedMountEntry>? registryMounts)
    {
        // The rules (and the messages) now live in StorageMountResolver, shared with the XMSG file server.
        return StorageMountResolver.Resolve(
            $"Econet disc '{disc.AcornName}'", disc.Provider, disc.Uri, disc.MountRef, disc.ReadOnly, registryMounts);
    }

}
