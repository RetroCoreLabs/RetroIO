//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using RetroIO.Protocols.Econet.Server;
using RetroIO.Server.Core.FileSystem;
using RetroIO.Server.Hosting.Configuration;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;
using RetroIO.Storage.Providers;

namespace RetroIO.Server.Hosting;

/// <summary>
/// One Econet disc as it was opened: its settings, where the server sees it, and what serves it now.
/// </summary>
public sealed class OpenedDisc
{
    /// <summary>
    /// Creates the record.
    /// </summary>
    /// <param name="disc">
    /// The disc's settings.
    /// </param>
    /// <param name="dirName">
    /// The disc's folder name under the Econet root.
    /// </param>
    /// <param name="hostRoot">
    /// The path the server sees the top of the disc at.
    /// </param>
    /// <param name="source">
    /// The open file source the disc is served from.
    /// </param>
    /// <param name="rights">
    /// The disc's storage with the rights check in front, as the server uses it.
    /// </param>
    /// <param name="rightsSettings">
    /// The settings object the rights check reads.
    /// </param>
    public OpenedDisc(
        EconetDiscConfiguration disc,
        string dirName,
        string hostRoot,
        IFileSource source,
        RightsCheckingFileSystemBackend rights,
        StorageFolderSettings rightsSettings)
    {
        Disc = disc;
        DirName = dirName;
        HostRoot = hostRoot;
        Source = source;
        Rights = rights;
        RightsSettings = rightsSettings;
    }

    /// <summary>
    /// Gets the disc's settings.
    /// </summary>
    public EconetDiscConfiguration Disc { get; }

    /// <summary>
    /// Gets the disc's folder name under the Econet root.
    /// </summary>
    public string DirName { get; }

    /// <summary>
    /// Gets the path the server sees the top of the disc at.
    /// </summary>
    public string HostRoot { get; }

    /// <summary>
    /// Gets or sets the open file source the disc is served from now.
    /// </summary>
    public IFileSource Source { get; set; }

    /// <summary>
    /// Gets or sets the storage with the rights check in front, as the server uses it now.
    /// </summary>
    public RightsCheckingFileSystemBackend Rights { get; set; }

    /// <summary>
    /// Gets the settings object the rights check reads; it stays the same when the storage changes.
    /// </summary>
    public StorageFolderSettings RightsSettings { get; }
}

/// <summary>
/// Moves the Econet discs made from a <c>mounts.json</c> volume to the volume's new storage while the Econet server
/// runs (Ronny, 2026-12-26: no restart).
/// </summary>
/// <remarks>
/// The new storage is opened first. When it cannot be opened (a folder that is not there, a TNFS server that does not
/// answer, a volume with a user name, which a disc cannot pass on yet) the change is refused and the disc keeps its old
/// storage. Made, the disc's next call goes to the new storage, the management API's rights pages find the new opening,
/// and the old source is closed.
/// </remarks>
public sealed class EconetDiscMountUser : IMountUser
{
    private readonly object _gate = new object();
    private readonly CompositeVfsFileSystemBackend _composite;
    private readonly ServedSources _sources;
    private readonly List<OpenedDisc> _discs;
    private readonly EconetDiscFolders _folders;
    private readonly ServedStorages _served;
    private readonly IFileFriendDirectory? _friends;
    private readonly string _tempCacheDir;

    /// <summary>
    /// Creates the re-pointer over the discs one Econet server opened.
    /// </summary>
    /// <param name="composite">
    /// The storage the Econet server serves, one disc per folder.
    /// </param>
    /// <param name="sources">
    /// The set the discs' file sources are kept in, closed at shutdown.
    /// </param>
    /// <param name="discs">
    /// Each disc as it was opened.
    /// </param>
    /// <param name="folders">
    /// The discs' folder settings, which also say whether a disc is a disk image.
    /// </param>
    /// <param name="served">
    /// The storages the running servers serve, for the management API's rights pages.
    /// </param>
    /// <param name="friends">
    /// The friend lists for the rights check, or null.
    /// </param>
    /// <param name="tempCacheDir">
    /// The folder for the discs' temporary files.
    /// </param>
    public EconetDiscMountUser(
        CompositeVfsFileSystemBackend composite,
        ServedSources sources,
        List<OpenedDisc> discs,
        EconetDiscFolders folders,
        ServedStorages served,
        IFileFriendDirectory? friends,
        string tempCacheDir)
    {
        _composite = composite ?? throw new ArgumentNullException(nameof(composite));
        _sources = sources ?? throw new ArgumentNullException(nameof(sources));
        _discs = discs ?? throw new ArgumentNullException(nameof(discs));
        _folders = folders ?? throw new ArgumentNullException(nameof(folders));
        _served = served ?? throw new ArgumentNullException(nameof(served));
        _friends = friends;
        _tempCacheDir = tempCacheDir;
    }

    /// <inheritdoc/>
    public void ServedFrom(string volumeId, List<string> into)
    {
        for (int i = 0; i < _discs.Count; i++)
        {
            if (string.Equals(_discs[i].Disc.MountRef, volumeId, StringComparison.OrdinalIgnoreCase))
            {
                into.Add(MountRegistry.EconetDiscName(_discs[i].Disc));
            }
        }
    }

    /// <inheritdoc/>
    public IMountChange? Prepare(UnifiedMountEntry entry, out string? problem)
    {
        ArgumentNullException.ThrowIfNull(entry);
        problem = null;
        List<Opened> made = new List<Opened>();
        for (int i = 0; i < _discs.Count; i++)
        {
            OpenedDisc disc = _discs[i];
            if (!string.Equals(disc.Disc.MountRef, entry.VolumeId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            try
            {
                // The same rules as at start: the disc can add read-only, never take it away.
                (string provider, string uri, bool readOnly) = StorageMountResolver.Resolve(
                    "Econet disc '" + disc.Disc.AcornName + "'", null, null, disc.Disc.MountRef, disc.Disc.ReadOnly,
                    new[] { entry });
                IFileSource source = _sources.Open(provider, uri, readOnly);
                FileSourceFileSystemBackend backend = new FileSourceFileSystemBackend(source, disc.HostRoot, _tempCacheDir);
                RightsCheckingFileSystemBackend rights = new RightsCheckingFileSystemBackend(backend, disc.RightsSettings, _friends);
                made.Add(new Opened(disc, source, rights, EconetVfsDiscs.IsImageProvider(provider)));
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is NotSupportedException
                || ex is System.IO.IOException || ex is UnauthorizedAccessException || ex is System.Net.Sockets.SocketException)
            {
                for (int m = 0; m < made.Count; m++)
                {
                    _sources.Close(made[m].Source);
                }

                problem = MountRegistry.EconetDiscName(disc.Disc) + " cannot use the new storage: " + ex.Message;
                return null;
            }
        }

        return made.Count == 0 ? null : new Change(this, made);
    }

    private void Commit(List<Opened> made)
    {
        lock (_gate)
        {
            for (int i = 0; i < made.Count; i++)
            {
                Opened next = made[i];
                OpenedDisc disc = next.Disc;
                IFileSource oldSource = disc.Source;
                RightsCheckingFileSystemBackend oldRights = disc.Rights;

                // A folder gets one home per user and a disk image keeps its own layout, so the disc's kind follows
                // the new storage.
                _folders.SetIsImage(disc.DirName, next.IsImage);
                _composite.ReplaceDisc(disc.DirName, next.Rights);

                string discId = StorageFolderRegistry.EconetDiscId(disc.Disc.Index);
                string mountId = StorageFolderRegistry.MountId(disc.Disc.MountRef!);
                _served.Remove(discId, oldRights);
                _served.Remove(mountId, oldRights);
                _served.Add(discId, next.Rights, disc.HostRoot);
                _served.Add(mountId, next.Rights, disc.HostRoot);

                disc.Source = next.Source;
                disc.Rights = next.Rights;

                // The old storage is closed last, once nothing new can reach it.
                _sources.Close(oldSource);
            }
        }
    }

    private void Abandon(List<Opened> made)
    {
        for (int i = 0; i < made.Count; i++)
        {
            _sources.Close(made[i].Source);
        }
    }

    private sealed record Opened(OpenedDisc Disc, IFileSource Source, RightsCheckingFileSystemBackend Rights, bool IsImage);

    private sealed class Change : IMountChange
    {
        private readonly EconetDiscMountUser _owner;
        private readonly List<Opened> _made;

        public Change(EconetDiscMountUser owner, List<Opened> made)
        {
            _owner = owner;
            _made = made;
        }

        public void Commit()
        {
            _owner.Commit(_made);
        }

        public void Abandon()
        {
            _owner.Abandon(_made);
        }
    }
}
