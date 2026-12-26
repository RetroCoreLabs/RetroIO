//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using RetroIO.Server.Core.FileSystem;

namespace RetroIO.Server.Hosting;

/// <summary>
/// The storages a running server has open, each with the rights check in front of it, found by the
/// storage id the management API uses (econet-disc: and the disc number).
/// </summary>
/// <remarks>
/// The management API reads and changes rights through these, not through a second opening of the same
/// folder or disk image. A second opening has its own rights check with its own cache, so a change made
/// through it is not seen by the server, which keeps checking with the rights it read before.
/// <para>
/// One storage can be served by several servers at once (the XMSG file server and an Econet disc made from
/// the same <c>mounts.json</c> volume). Each server has its own opening, because each sees the storage at
/// its own path and may check it with its own folder settings, so one id can hold several openings. The
/// rights are stored once, on the storage itself; only the caches are per opening. After a change,
/// <see cref="Forget"/> clears the changed path from every opening's cache, so every server reads the new
/// rights at its next call.
/// </para>
/// </remarks>
public sealed class ServedStorages
{
    private readonly object _sync = new object();
    private readonly Dictionary<string, List<Entry>> _byId = new Dictionary<string, List<Entry>>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Adds a storage a server serves. A second server serving the same storage adds its own opening
    /// beside the first; adding the same opening twice keeps one.
    /// </summary>
    /// <param name="storageId">
    /// The storage id, as the management API names it.
    /// </param>
    /// <param name="rights">
    /// The storage as the server uses it, with the rights check in front.
    /// </param>
    /// <param name="root">
    /// The path the server sees the top of the storage at.
    /// </param>
    public void Add(string storageId, RightsCheckingFileSystemBackend rights, string root)
    {
        if (rights == null)
        {
            throw new ArgumentNullException(nameof(rights));
        }

        lock (_sync)
        {
            if (!_byId.TryGetValue(storageId, out List<Entry>? list))
            {
                list = new List<Entry>();
                _byId[storageId] = list;
            }

            for (int i = 0; i < list.Count; i++)
            {
                if (ReferenceEquals(list[i].Rights, rights))
                {
                    list[i] = new Entry(rights, root);
                    return;
                }
            }

            list.Add(new Entry(rights, root));
        }
    }

    /// <summary>
    /// Finds a storage a server serves: the first opening added for it.
    /// </summary>
    /// <param name="storageId">
    /// The storage id.
    /// </param>
    /// <param name="rights">
    /// The storage as the server uses it, or null when no server serves it.
    /// </param>
    /// <param name="root">
    /// The path the server sees the top of the storage at, or null.
    /// </param>
    /// <returns>
    /// True when a running server serves the storage.
    /// </returns>
    public bool TryGet(string storageId, out RightsCheckingFileSystemBackend? rights, out string? root)
    {
        lock (_sync)
        {
            if (_byId.TryGetValue(storageId, out List<Entry>? list) && list.Count > 0)
            {
                rights = list[0].Rights;
                root = list[0].Root;
                return true;
            }
        }

        rights = null;
        root = null;
        return false;
    }

    /// <summary>
    /// Makes every server that serves a storage forget the rights it keeps for one entry, after the rights
    /// of that entry were changed through one of the openings. Each opening then reads the stored rights
    /// again at its next call.
    /// </summary>
    /// <param name="storageId">
    /// The storage id.
    /// </param>
    /// <param name="relativePath">
    /// The entry, from the top of the storage, with / between names; empty for the top itself.
    /// </param>
    /// <returns>
    /// How many openings were told.
    /// </returns>
    public int Forget(string storageId, string relativePath)
    {
        Entry[] entries;
        lock (_sync)
        {
            if (!_byId.TryGetValue(storageId, out List<Entry>? list))
            {
                return 0;
            }

            entries = list.ToArray();
        }

        for (int i = 0; i < entries.Length; i++)
        {
            RightsCheckingFileSystemBackend rights = entries[i].Rights;
            string full = relativePath.Length == 0 ? entries[i].Root : rights.CombinePath(entries[i].Root, relativePath);
            rights.Forget(full);
        }

        return entries.Length;
    }

    /// <summary>
    /// Takes one opening of a storage out, when the server that held it moved to other storage while it runs.
    /// </summary>
    /// <param name="storageId">
    /// The storage id.
    /// </param>
    /// <param name="rights">
    /// The opening to take out.
    /// </param>
    /// <returns>
    /// True when it was there.
    /// </returns>
    public bool Remove(string storageId, RightsCheckingFileSystemBackend rights)
    {
        lock (_sync)
        {
            if (!_byId.TryGetValue(storageId, out List<Entry>? list))
            {
                return false;
            }

            for (int i = 0; i < list.Count; i++)
            {
                if (ReferenceEquals(list[i].Rights, rights))
                {
                    list.RemoveAt(i);
                    if (list.Count == 0)
                    {
                        _byId.Remove(storageId);
                    }

                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Gets every opening of a storage now, so a caller can tell afterwards which openings it added.
    /// </summary>
    /// <param name="storageId">
    /// The storage id.
    /// </param>
    /// <returns>
    /// The openings; empty when no server serves the storage.
    /// </returns>
    public RightsCheckingFileSystemBackend[] Openings(string storageId)
    {
        lock (_sync)
        {
            if (!_byId.TryGetValue(storageId, out List<Entry>? list))
            {
                return Array.Empty<RightsCheckingFileSystemBackend>();
            }

            RightsCheckingFileSystemBackend[] result = new RightsCheckingFileSystemBackend[list.Count];
            for (int i = 0; i < list.Count; i++)
            {
                result[i] = list[i].Rights;
            }

            return result;
        }
    }

    private sealed record Entry(RightsCheckingFileSystemBackend Rights, string Root);
}
