//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using Microsoft.Extensions.DependencyInjection;
using RetroIO.Protocols.Econet.Server;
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

        // Only touch the shared mount registry (mounts.json) when at least one disc references it by
        // MountRef — a pure inline (Provider/Uri) config never needs the file to exist.
        IReadOnlyList<UnifiedMountEntry>? registryMounts = null;
        if (AnyDiscUsesMountRef(config.Discs))
        {
            UnifiedMountConfig registry = UnifiedMountConfigStore.Load(mountsConfigPath);
            registryMounts = registry.Mounts;
        }

        (CompositeVfsFileSystemBackend composite, ServedSources sources) = BuildComposite(config, tempCacheDir, registryMounts);

        // DI owns the sources so they are closed at shutdown. A factory on purpose: the container
        // disposes only what it creates, never an instance handed to it ready-made.
        services.AddSingleton(_ => sources);
        services.AddSingleton(new EconetFileSystem(composite));

        // Each disc's folder settings, in objects the management API saves into, so a change reaches the
        // next login with no restart.
        StorageFolderRegistry folderRegistry = RegisteredFolderRegistry(services);
        services.AddSingleton(BuildDiscFolders(config, registryMounts, folderRegistry));
        return services;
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

            folders.Add(disc.ResolveDirName(), own, volume);
        }

        return folders;
    }

    // The registry already added to the services, or a new one added now. One object for the whole
    // host, so the management API finds the objects the servers read.
    private static StorageFolderRegistry RegisteredFolderRegistry(IServiceCollection services)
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
    public static (CompositeVfsFileSystemBackend Composite, ServedSources Sources) BuildComposite(
        EconetServerConfiguration config,
        string tempCacheDir,
        IReadOnlyList<UnifiedMountEntry>? registryMounts = null)
    {
        // One set holds every disc's open source, closed together.
        ServedSources sources = new ServedSources();
        try
        {
        List<CompositeVfsFileSystemBackend.DiscMount> mounts = new List<CompositeVfsFileSystemBackend.DiscMount>();
        List<EconetDiscConfiguration> discs = config.Discs!;
        for (int i = 0; i < discs.Count; i++)
        {
            EconetDiscConfiguration disc = discs[i];

            // Resolve the disc's mount definition: either MountRef → the shared registry, or inline
            // Provider/Uri. This yields the (provider, uri, readOnly) triple that the rest of the loop
            // treats uniformly, so a referenced mount and an inline mount go through the same support gate.
            (string provider, string uri, bool readOnly) = ResolveDiscMount(disc, registryMounts);

            string dirName = disc.ResolveDirName();

            // Opening a tnfs disc CONNECTS at once. A dead or unreachable server therefore fails
            // here, and so server start-up, with its reason, rather than a disc silently vanishing.
            IFileSource source = sources.Open(provider, uri, readOnly);

            // Each disc's bridge is rooted at that disc's path under the logical Econet root.
            string hostRoot = config.RootDirectory.Replace('\\', '/').TrimEnd('/') + "/" + dirName;
            FileSourceFileSystemBackend backend = new FileSourceFileSystemBackend(source, hostRoot, tempCacheDir);
            mounts.Add(new CompositeVfsFileSystemBackend.DiscMount(dirName, backend));
        }

        CompositeVfsFileSystemBackend composite =
            new CompositeVfsFileSystemBackend(config.RootDirectory, mounts.ToArray());
        return (composite, sources);
        }
        catch
        {
            sources.Dispose();
            throw;
        }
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
