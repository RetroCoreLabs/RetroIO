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
/// </remarks>
public sealed class ServedStorages
{
    private readonly object _sync = new object();
    private readonly Dictionary<string, Entry> _byId = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Adds a storage a server serves.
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
            _byId[storageId] = new Entry(rights, root);
        }
    }

    /// <summary>
    /// Finds a storage a server serves.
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
            if (_byId.TryGetValue(storageId, out Entry? entry))
            {
                rights = entry.Rights;
                root = entry.Root;
                return true;
            }
        }

        rights = null;
        root = null;
        return false;
    }

    private sealed record Entry(RightsCheckingFileSystemBackend Rights, string Root);
}
