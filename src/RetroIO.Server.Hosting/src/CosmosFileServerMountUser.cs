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

namespace RetroIO.Server.Hosting;

/// <summary>
/// Moves the COSMOS file server's own store (the pack from its single storage setting) to a <c>mounts.json</c>
/// volume's new storage while RetroServer runs (Ronny, 2026-12-26: no restart).
/// </summary>
/// <remarks>
/// Only the store made from a volume (FileServerMountRef) is moved. The packs added on the "ND disk packs" page are
/// folders and images of their own and never come from <c>mounts.json</c>. Nothing is done before the packs are made:
/// when they are made later they read the volumes as they are then.
/// </remarks>
public sealed class CosmosFileServerMountUser : IMountUser
{
    private readonly object _gate = new object();
    private readonly CosmosPackHostSlot _slot;
    private readonly Func<XmsgNodeServerConfiguration> _settings;
    private readonly string _tempCacheDir;
    private readonly StorageFolderRegistry _folderRegistry;
    private readonly IFileFriendDirectory? _friends;
    private readonly ServedStorages _served;
    private string? _builtFrom;
    private RightsCheckingFileSystemBackend[] _openings = Array.Empty<RightsCheckingFileSystemBackend>();

    /// <summary>
    /// Creates the re-pointer.
    /// </summary>
    /// <param name="slot">
    /// The slot the packs are made in.
    /// </param>
    /// <param name="settings">
    /// Reads the XMSG node settings as they are now.
    /// </param>
    /// <param name="tempCacheDir">
    /// The file server's folder for temporary files.
    /// </param>
    /// <param name="folderRegistry">
    /// The settings objects of the storage folders, which the rights check reads.
    /// </param>
    /// <param name="friends">
    /// The friend lists for the rights check, or null.
    /// </param>
    /// <param name="served">
    /// The storages the running servers serve, for the management API's rights pages.
    /// </param>
    public CosmosFileServerMountUser(
        CosmosPackHostSlot slot,
        Func<XmsgNodeServerConfiguration> settings,
        string tempCacheDir,
        StorageFolderRegistry folderRegistry,
        IFileFriendDirectory? friends,
        ServedStorages served)
    {
        _slot = slot ?? throw new ArgumentNullException(nameof(slot));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _tempCacheDir = tempCacheDir;
        _folderRegistry = folderRegistry ?? throw new ArgumentNullException(nameof(folderRegistry));
        _friends = friends;
        _served = served ?? throw new ArgumentNullException(nameof(served));
    }

    /// <summary>
    /// Records which volume the packs were made from, and the openings that store put in the served storages, when
    /// the packs are made.
    /// </summary>
    /// <param name="volumeId">
    /// The volume the single store was made from, or null when it was not made from a volume.
    /// </param>
    /// <param name="openings">
    /// The openings the store added to the served storages.
    /// </param>
    public void Built(string? volumeId, RightsCheckingFileSystemBackend[] openings)
    {
        lock (_gate)
        {
            _builtFrom = string.IsNullOrWhiteSpace(volumeId) ? null : volumeId.Trim();
            _openings = openings ?? Array.Empty<RightsCheckingFileSystemBackend>();
        }
    }

    /// <inheritdoc/>
    public void ServedFrom(string volumeId, List<string> into)
    {
        if (_slot.Existing != null && IsBuiltFrom(volumeId) && _slot.Current != null)
        {
            into.Add(MountRegistry.CosmosFileServerName);
        }
    }

    /// <inheritdoc/>
    public IMountChange? Prepare(UnifiedMountEntry entry, out string? problem)
    {
        ArgumentNullException.ThrowIfNull(entry);
        problem = null;
        CosmosPackHost? host = _slot.Existing;
        if (host == null || !IsBuiltFrom(entry.VolumeId))
        {
            return null;
        }

        XmsgNodeServerConfiguration settings = _settings();
        settings.FileServerEnabled = true;
        settings.FileServerMountRef = entry.VolumeId;
        settings.FileServerProvider = null;
        settings.FileServerUri = null;

        string mountId = StorageFolderRegistry.MountId(entry.VolumeId);
        RightsCheckingFileSystemBackend[] before = _served.Openings(mountId);
        FaUserFolders? folders;
        IDisposable? keepOpen;
        try
        {
            folders = XmsgFileServerStore.Build(settings, _tempCacheDir, new[] { entry }, _folderRegistry, _friends, _served, out keepOpen);
        }
        catch (Exception ex) when (ex is InvalidOperationException || ex is NotSupportedException
            || ex is System.IO.IOException || ex is UnauthorizedAccessException || ex is System.Net.Sockets.SocketException)
        {
            problem = MountRegistry.CosmosFileServerName + " cannot use the new storage: " + ex.Message;
            return null;
        }

        if (folders == null)
        {
            keepOpen?.Dispose();
            problem = MountRegistry.CosmosFileServerName + " could not open the new storage.";
            return null;
        }

        RightsCheckingFileSystemBackend[] added = NewOpenings(before, _served.Openings(mountId));
        return new Change(this, host, mountId, folders, keepOpen, added);
    }

    private bool IsBuiltFrom(string volumeId)
    {
        lock (_gate)
        {
            return _builtFrom != null && string.Equals(_builtFrom, volumeId, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static RightsCheckingFileSystemBackend[] NewOpenings(RightsCheckingFileSystemBackend[] before, RightsCheckingFileSystemBackend[] after)
    {
        List<RightsCheckingFileSystemBackend> added = new List<RightsCheckingFileSystemBackend>();
        for (int i = 0; i < after.Length; i++)
        {
            if (Array.IndexOf(before, after[i]) < 0)
            {
                added.Add(after[i]);
            }
        }

        return added.ToArray();
    }

    private void Commit(CosmosPackHost host, string mountId, FaUserFolders folders, IDisposable? keepOpen, RightsCheckingFileSystemBackend[] added)
    {
        if (!host.ReplaceSingleStore(folders, keepOpen))
        {
            // The pack was removed on the "ND disk packs" page since: nothing serves the volume, so nothing moves.
            Abandon(mountId, keepOpen, added);
            return;
        }

        lock (_gate)
        {
            for (int i = 0; i < _openings.Length; i++)
            {
                _served.Remove(mountId, _openings[i]);
            }

            _openings = added;
        }
    }

    private void Abandon(string mountId, IDisposable? keepOpen, RightsCheckingFileSystemBackend[] added)
    {
        for (int i = 0; i < added.Length; i++)
        {
            _served.Remove(mountId, added[i]);
        }

        keepOpen?.Dispose();
    }

    private sealed class Change : IMountChange
    {
        private readonly CosmosFileServerMountUser _owner;
        private readonly CosmosPackHost _host;
        private readonly string _mountId;
        private readonly FaUserFolders _folders;
        private readonly IDisposable? _keepOpen;
        private readonly RightsCheckingFileSystemBackend[] _added;

        public Change(
            CosmosFileServerMountUser owner, CosmosPackHost host, string mountId, FaUserFolders folders, IDisposable? keepOpen,
            RightsCheckingFileSystemBackend[] added)
        {
            _owner = owner;
            _host = host;
            _mountId = mountId;
            _folders = folders;
            _keepOpen = keepOpen;
            _added = added;
        }

        public void Commit()
        {
            _owner.Commit(_host, _mountId, _folders, _keepOpen, _added);
        }

        public void Abandon()
        {
            _owner.Abandon(_mountId, _keepOpen, _added);
        }
    }
}
