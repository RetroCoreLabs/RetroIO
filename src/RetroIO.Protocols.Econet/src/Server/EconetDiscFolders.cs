//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using RetroIO.Storage.Core;

namespace RetroIO.Protocols.Econet.Server;

/// <summary>
/// The folder settings of each Econet disc when the file server serves discs of its own (econet-config.json
/// Discs), found by the disc's folder name under the Econet root.
/// </summary>
/// <remarks>
/// Each disc has its own settings, and a disc made from a mounts.json volume also knows the volume's. The
/// disc's own win when any value in them is set; otherwise the volume's are used when any value in them is
/// set; otherwise the disc has none and a login keeps the home from before. The objects are the ones the
/// management API saves into, so a change reaches the next login with no restart.
/// </remarks>
public sealed class EconetDiscFolders
{
    private readonly object _sync = new();
    private readonly Dictionary<string, Entry> _byFolder = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Adds a disc.
    /// </summary>
    /// <param name="directoryName">
    /// The disc's folder name under the Econet root.
    /// </param>
    /// <param name="own">
    /// The disc's own settings object.
    /// </param>
    /// <param name="volume">
    /// The settings object of the mounts.json volume the disc is made from, or null when it is not made from one.
    /// </param>
    public void Add(string directoryName, StorageFolderSettings own, StorageFolderSettings? volume)
    {
        Add(directoryName, own, volume, false);
    }

    /// <summary>
    /// Adds a disc, saying whether it is a disk image.
    /// </summary>
    /// <param name="directoryName">
    /// The disc's folder name under the Econet root.
    /// </param>
    /// <param name="own">
    /// The disc's own settings object.
    /// </param>
    /// <param name="volume">
    /// The settings object of the mounts.json volume the disc is made from, or null when it is not made from one.
    /// </param>
    /// <param name="isImage">
    /// True when the disc is a disk image, which keeps its own native layout; false when it is a folder
    /// (on this computer, on a TNFS server, over FTP or SFTP), which gets one home per user.
    /// </param>
    public void Add(string directoryName, StorageFolderSettings own, StorageFolderSettings? volume, bool isImage)
    {
        lock (_sync)
        {
            _byFolder[directoryName] = new Entry(own, volume, isImage);
        }
    }

    /// <summary>
    /// Tells whether a disc is a disk image, which keeps its own native layout.
    /// </summary>
    /// <param name="directoryName">
    /// The disc's folder name under the Econet root.
    /// </param>
    /// <returns>
    /// True for a disk image; false for a folder, or a disc that is not known.
    /// </returns>
    public bool IsImage(string directoryName)
    {
        lock (_sync)
        {
            return _byFolder.TryGetValue(directoryName, out Entry? entry) && entry.IsImage;
        }
    }

    /// <summary>
    /// Changes whether a known disc is a disk image, when its storage was moved to another kind while the server
    /// runs. Its folder settings stay as they are.
    /// </summary>
    /// <param name="directoryName">
    /// The disc's folder name under the Econet root.
    /// </param>
    /// <param name="isImage">
    /// True when the disc is a disk image now.
    /// </param>
    /// <returns>
    /// True when the disc is known.
    /// </returns>
    public bool SetIsImage(string directoryName, bool isImage)
    {
        lock (_sync)
        {
            if (!_byFolder.TryGetValue(directoryName, out Entry? entry))
            {
                return false;
            }

            _byFolder[directoryName] = entry with { IsImage = isImage };
            return true;
        }
    }

    /// <summary>
    /// Gives the settings a disc uses now.
    /// </summary>
    /// <param name="directoryName">
    /// The disc's folder name under the Econet root.
    /// </param>
    /// <returns>
    /// The disc's own settings, else its volume's, else null when neither has any value set or the disc is not known.
    /// </returns>
    public StorageFolderSettings? For(string directoryName)
    {
        Entry? entry;
        lock (_sync)
        {
            if (!_byFolder.TryGetValue(directoryName, out entry))
            {
                return null;
            }
        }

        if (StorageFolderRegistry.HasAnySetting(entry.Own))
        {
            return entry.Own;
        }

        return StorageFolderRegistry.HasAnySetting(entry.Volume) ? entry.Volume : null;
    }

    private sealed record Entry(StorageFolderSettings Own, StorageFolderSettings? Volume, bool IsImage);
}
