//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;

namespace RetroIO.Storage.Core
{
    /// <summary>
    /// The folder settings objects the running servers hold, one per storage, found by the storage id.
    /// </summary>
    /// <remarks>
    /// The servers read the object they were given at every new connection, and the management API
    /// copies a save into the same object, so a change reaches new connections with no restart. A storage
    /// no running server uses has no entry; its settings are only in its file until the next start.
    /// The ids: <c>mount:</c> and the volume id for a mounts.json volume, <c>econet-disc:</c> and the
    /// disc number for an Econet disc from econet-config.json Discs.
    /// </remarks>
    public sealed class StorageFolderRegistry
    {
        /// <summary>
        /// The start of the id of a mounts.json volume.
        /// </summary>
        public const string MountPrefix = "mount:";

        /// <summary>
        /// The start of the id of an Econet disc.
        /// </summary>
        public const string EconetDiscPrefix = "econet-disc:";

        private readonly object _sync = new object();
        private readonly Dictionary<string, StorageFolderSettings> _byId =
            new Dictionary<string, StorageFolderSettings>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Gives the id of a mounts.json volume.
        /// </summary>
        /// <param name="volumeId">
        /// The volume id.
        /// </param>
        /// <returns>
        /// The storage id.
        /// </returns>
        public static string MountId(string volumeId)
        {
            return MountPrefix + volumeId;
        }

        /// <summary>
        /// Gives the id of an Econet disc.
        /// </summary>
        /// <param name="index">
        /// The disc number.
        /// </param>
        /// <returns>
        /// The storage id.
        /// </returns>
        public static string EconetDiscId(int index)
        {
            return EconetDiscPrefix + index.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Gets the object held for a storage, or keeps the one given when there is none yet.
        /// </summary>
        /// <param name="id">
        /// The storage id.
        /// </param>
        /// <param name="initial">
        /// The settings to keep when the storage has no object yet; null keeps an empty one.
        /// </param>
        /// <returns>
        /// The object the servers hold for the storage.
        /// </returns>
        public StorageFolderSettings GetOrAdd(string id, StorageFolderSettings? initial)
        {
            lock (_sync)
            {
                if (_byId.TryGetValue(id, out StorageFolderSettings? existing))
                {
                    return existing;
                }

                StorageFolderSettings kept = initial ?? new StorageFolderSettings();
                _byId[id] = kept;
                return kept;
            }
        }

        /// <summary>
        /// Finds the object held for a storage.
        /// </summary>
        /// <param name="id">
        /// The storage id.
        /// </param>
        /// <returns>
        /// The object, or null when no running server uses the storage.
        /// </returns>
        public StorageFolderSettings? Find(string id)
        {
            lock (_sync)
            {
                return _byId.TryGetValue(id, out StorageFolderSettings? existing) ? existing : null;
            }
        }

        /// <summary>
        /// Tells whether any setting is set: a folder, the default user or a default user group.
        /// </summary>
        /// <param name="settings">
        /// The settings, or null.
        /// </param>
        /// <returns>
        /// True when at least one value is set.
        /// </returns>
        public static bool HasAnySetting(StorageFolderSettings? settings)
        {
            return settings != null
                && (settings.HasFolders()
                    || !string.IsNullOrWhiteSpace(settings.DefaultUser)
                    || (settings.DefaultUserGroups != null && settings.DefaultUserGroups.Count > 0));
        }

        /// <summary>
        /// Copies every value from one settings object into another, each value replaced whole, so a server
        /// reading at the same time sees the old value or the new one, never half of one.
        /// </summary>
        /// <param name="target">
        /// The object the servers hold.
        /// </param>
        /// <param name="source">
        /// The new values; null clears every value and puts the rights check back to its default, on.
        /// </param>
        public static void CopyInto(StorageFolderSettings target, StorageFolderSettings? source)
        {
            target.HomeFolderPattern = source?.HomeFolderPattern;
            target.PublicFolder = source?.PublicFolder;
            target.MappedFolders = source?.MappedFolders;
            target.DefaultUserGroups = source?.DefaultUserGroups;
            target.DefaultUser = source?.DefaultUser;
            target.CheckRights = source == null || source.CheckRights;
            target.CheckRightsChosen = source != null && source.CheckRightsChosen;
        }
    }
}
