//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;

using RetroIO.Protocols.Xmsg.Ndfs;
using RetroIO.Server.Core.FileSystem;
using RetroIO.Server.Hosting.Configuration;
using RetroIO.Storage.Core;

namespace RetroIO.Server.Hosting;

/// <summary>
/// Where one COSMOS pack came from: its setting and what it reads through.
/// </summary>
public sealed class CosmosPackOrigin
{
    /// <summary>
    /// Initialises the record.
    /// </summary>
    /// <param name="name">
    /// The pack name.
    /// </param>
    /// <param name="setting">
    /// The pack setting, or null for the pack made from the old single file-server setting.
    /// </param>
    /// <param name="owned">
    /// What the pack reads through, closed when the pack is removed; null when it cannot be closed alone.
    /// </param>
    public CosmosPackOrigin(string name, XmsgPackSetting? setting, XmsgFileServerStore.DisposeAll? owned)
    {
        Name = name;
        Setting = setting;
        Owned = owned;
    }

    /// <summary>
    /// Gets or sets the pack name.
    /// </summary>
    public string Name { get; set; }

    /// <summary>
    /// Gets or sets the pack setting, or null for the pack made from the old single setting.
    /// </summary>
    public XmsgPackSetting? Setting { get; set; }

    /// <summary>
    /// Gets or sets what the pack reads through; null when it cannot be closed alone.
    /// </summary>
    public XmsgFileServerStore.DisposeAll? Owned { get; set; }
}

/// <summary>
/// One pack as the management tool shows it.
/// </summary>
public sealed class CosmosPackInfo
{
    /// <summary>
    /// Gets or sets the pack name.
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the kind: <c>single</c> (the old single file-server setting), <c>folder</c>,
    /// <c>image</c> or <c>archive</c>.
    /// </summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the folder, the image path or the archive MD5; for <c>single</c> where it reads from.
    /// </summary>
    public string Source { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets a value indicating whether every change to the pack is refused.
    /// </summary>
    public bool ReadOnly { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the pack can only ever be read (a packed image or an
    /// archive image, which is a cached copy).
    /// </summary>
    public bool AlwaysReadOnly { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether only users the shared user store knows are let in.
    /// </summary>
    public bool Security { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether this pack is used when a client names none.
    /// </summary>
    public bool IsDefault { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the pack is kept in the settings file (every pack but
    /// <c>single</c>, which comes from the file-server setting itself).
    /// </summary>
    public bool Saved { get; set; }
}

/// <summary>
/// How a change to the packs went.
/// </summary>
public enum CosmosPackResult
{
    /// <summary>
    /// The change was made.
    /// </summary>
    Done,

    /// <summary>
    /// There is no pack of that name, or no archive image with that MD5.
    /// </summary>
    NotFound,

    /// <summary>
    /// Another pack already has the name.
    /// </summary>
    Clash,

    /// <summary>
    /// The change cannot be made; the message says why.
    /// </summary>
    Refused,
}

/// <summary>
/// Changes the COSMOS file server's packs while it runs: add, remove, rename, read-only and security.
/// The management tool's controllers use it; the file server sees each change on its next request.
/// </summary>
/// <remarks>
/// <para>
/// Each pack has its own things to close, so removing one closes its folder or image. The pack made
/// from the old single file-server setting cannot be closed alone; it stays open until shutdown.
/// </para>
/// <para>
/// Making a pack read-only, or writable again, opens it again with the new setting, because an image
/// or folder opened read-only cannot be written through. A packed image and an archive image are
/// always read-only (they are cached copies; a change would be lost).
/// </para>
/// <para>
/// Changes are made one at a time under one lock.
/// </para>
/// </remarks>
public sealed class CosmosPackHost : IDisposable
{
    private readonly object _gate = new object();
    private readonly FaPackSet _packs;
    private readonly List<CosmosPackOrigin> _origins;
    private readonly string _tempCacheDir;
    private readonly ImageCache _cache;
    private readonly NdArchiveClient? _archive;
    private readonly IFileFriendDirectory? _friends;

    /// <summary>
    /// Initialises the host.
    /// </summary>
    /// <param name="packs">
    /// The live pack list the file server serves.
    /// </param>
    /// <param name="origins">
    /// Where each pack came from, from the BuildPacks overload of <see cref="XmsgFileServerStore"/> that records them.
    /// </param>
    /// <param name="tempCacheDir">
    /// The folder for temporary copies of open files.
    /// </param>
    /// <param name="cache">
    /// Where packed images are unpacked.
    /// </param>
    /// <param name="archive">
    /// The Norsk Data archive client, or null when the archive is not used.
    /// </param>
    public CosmosPackHost(FaPackSet packs, List<CosmosPackOrigin> origins, string tempCacheDir, ImageCache cache, NdArchiveClient? archive)
        : this(packs, origins, tempCacheDir, cache, archive, null)
    {
    }

    /// <summary>
    /// Initialises the host, with the friend lists the rights check of each pack added later reads.
    /// </summary>
    /// <param name="packs">
    /// The live pack list the file server serves.
    /// </param>
    /// <param name="origins">
    /// Where each pack came from, from the BuildPacks overload of <see cref="XmsgFileServerStore"/> that records them.
    /// </param>
    /// <param name="tempCacheDir">
    /// The folder for temporary copies of open files.
    /// </param>
    /// <param name="cache">
    /// Where packed images are unpacked.
    /// </param>
    /// <param name="archive">
    /// The Norsk Data archive client, or null when the archive is not used.
    /// </param>
    /// <param name="friends">
    /// The friend lists from the shared user store; null when there is no user store, so nobody is
    /// anybody's friend.
    /// </param>
    public CosmosPackHost(FaPackSet packs, List<CosmosPackOrigin> origins, string tempCacheDir, ImageCache cache, NdArchiveClient? archive, IFileFriendDirectory? friends)
    {
        _friends = friends;
        _packs = packs ?? throw new ArgumentNullException(nameof(packs));
        _origins = origins ?? throw new ArgumentNullException(nameof(origins));
        _tempCacheDir = tempCacheDir ?? throw new ArgumentNullException(nameof(tempCacheDir));
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _archive = archive;
    }

    /// <summary>
    /// Gets the live pack list the file server serves.
    /// </summary>
    public FaPackSet Packs
    {
        get { return _packs; }
    }

    /// <summary>
    /// Gets the Norsk Data archive client, or null when the archive is not used.
    /// </summary>
    public NdArchiveClient? Archive
    {
        get { return _archive; }
    }

    /// <summary>
    /// Gets the folder for temporary copies of open files.
    /// </summary>
    public string TempCacheFolder
    {
        get { return _tempCacheDir; }
    }

    /// <summary>
    /// The start of a COSMOS pack's storage id in the management API's rights calls, for example
    /// <c>cosmos-pack:PACK-ONE</c>. The bare pack name is taken too.
    /// </summary>
    public const string StorageIdPrefix = "cosmos-pack:";

    /// <summary>
    /// Finds the storage of a pack as the file server uses it, with the rights check in front, so the
    /// management API reads and changes rights through the same check (and the same cache) the server
    /// judges with.
    /// </summary>
    /// <param name="storageId">
    /// <c>cosmos-pack:</c> and the pack name, or the bare pack name.
    /// </param>
    /// <param name="rights">
    /// Receives the pack's storage behind its rights check, or null.
    /// </param>
    /// <param name="root">
    /// Receives the folder on that storage that holds one folder per user, or null.
    /// </param>
    /// <returns>
    /// True when a pack of that name is served and has a rights check in front.
    /// </returns>
    public bool TryGetRights(string storageId, out RightsCheckingFileSystemBackend? rights, out string? root)
    {
        rights = null;
        root = null;
        string id = PackNameOf(storageId);
        if (id.Length == 0)
        {
            return false;
        }

        lock (_gate)
        {
            FaPack? pack = _packs.Find(id);
            if (pack == null || pack.Folders.Backend is not RightsCheckingFileSystemBackend found)
            {
                return false;
            }

            rights = found;
            root = pack.Folders.Root;
            return true;
        }
    }

    /// <summary>
    /// Finds the folder settings a pack's rights check uses: the home folder pattern (one folder per
    /// user) and whether rights are checked, which is the pack's security setting.
    /// </summary>
    /// <param name="storageId">
    /// <c>cosmos-pack:</c> and the pack name, or the bare pack name.
    /// </param>
    /// <returns>
    /// The live settings object, or null when no pack of that name is served or it has no rights check.
    /// </returns>
    public StorageFolderSettings? FolderSettings(string storageId)
    {
        string id = PackNameOf(storageId);
        if (id.Length == 0)
        {
            return null;
        }

        lock (_gate)
        {
            FaPack? pack = _packs.Find(id);
            return pack?.Folders.PackRights;
        }
    }

    /// <summary>
    /// Takes the pack name out of a storage id: <c>cosmos-pack:</c> and the name, or the bare name.
    /// </summary>
    /// <param name="storageId">
    /// The storage id.
    /// </param>
    /// <returns>
    /// The pack name, trimmed; empty when there is none.
    /// </returns>
    public static string PackNameOf(string? storageId)
    {
        string id = (storageId ?? string.Empty).Trim();
        if (id.StartsWith(StorageIdPrefix, StringComparison.OrdinalIgnoreCase))
        {
            id = id.Substring(StorageIdPrefix.Length).Trim();
        }

        return id;
    }

    /// <summary>
    /// Lists every file of a pack, under the lock, so the pack is not closed while it is read.
    /// </summary>
    /// <param name="name">
    /// The pack name.
    /// </param>
    /// <returns>
    /// The files, or null when there is no pack of that name.
    /// </returns>
    public List<CosmosPackFile>? ListFiles(string name)
    {
        lock (_gate)
        {
            FaPack? pack = string.IsNullOrWhiteSpace(name) ? null : _packs.Find(name);
            return pack == null ? null : CosmosPackFiles.List(pack.Folders);
        }
    }

    /// <summary>
    /// Reads one whole file of a pack, under the lock, so the pack is not closed while it is read.
    /// </summary>
    /// <param name="name">
    /// The pack name.
    /// </param>
    /// <param name="user">
    /// The user folder.
    /// </param>
    /// <param name="file">
    /// The file name with its type.
    /// </param>
    /// <param name="maxBytes">
    /// The largest file that is read.
    /// </param>
    /// <param name="bytes">
    /// Receives the bytes when it worked.
    /// </param>
    /// <param name="message">
    /// Receives what went wrong, in plain words.
    /// </param>
    /// <returns>
    /// How it went; <see cref="CosmosFileReadResult.NotFound"/> also for an unknown pack.
    /// </returns>
    public CosmosFileReadResult ReadFile(string name, string user, string file, long maxBytes, out byte[]? bytes, out string message)
    {
        lock (_gate)
        {
            FaPack? pack = string.IsNullOrWhiteSpace(name) ? null : _packs.Find(name);
            if (pack == null)
            {
                bytes = null;
                message = "There is no pack named " + name + ".";
                return CosmosFileReadResult.NotFound;
            }

            return CosmosPackFiles.Read(pack.Folders, user, file, maxBytes, out bytes, out message);
        }
    }

    /// <summary>
    /// Lists the packs in the order the file server holds them.
    /// </summary>
    /// <returns>
    /// One entry per pack.
    /// </returns>
    public List<CosmosPackInfo> List()
    {
        lock (_gate)
        {
            IReadOnlyList<FaPack> packs = _packs.List();
            string defaultName = _packs.DefaultName;
            List<CosmosPackInfo> list = new List<CosmosPackInfo>(packs.Count);
            for (int i = 0; i < packs.Count; i++)
            {
                FaPack pack = packs[i];
                CosmosPackOrigin? origin = FindOrigin(pack.Name);
                XmsgPackSetting? setting = origin?.Setting;
                CosmosPackInfo info = new CosmosPackInfo
                {
                    Name = pack.Name,
                    ReadOnly = pack.ReadOnly,
                    Security = pack.Security,
                    IsDefault = string.Equals(pack.Name, defaultName, StringComparison.OrdinalIgnoreCase),
                    Saved = setting != null,
                    AlwaysReadOnly = setting != null && AlwaysReadOnly(setting),
                };
                if (setting == null)
                {
                    info.Kind = "single";
                    info.Source = pack.Folders.Location;
                }
                else if (!string.IsNullOrWhiteSpace(setting.ArchiveMd5))
                {
                    info.Kind = "archive";
                    info.Source = setting.ArchiveMd5!.Trim();
                }
                else if (!string.IsNullOrWhiteSpace(setting.Image))
                {
                    info.Kind = "image";
                    info.Source = setting.Image!;
                }
                else
                {
                    info.Kind = "folder";
                    info.Source = setting.Folder ?? string.Empty;
                }

                list.Add(info);
            }

            return list;
        }
    }

    /// <summary>
    /// Gets the settings of every pack kept in the settings file, in list order, as copies.
    /// </summary>
    /// <returns>
    /// The pack settings to save as <see cref="XmsgNodeServerConfiguration.Packs"/>.
    /// </returns>
    public List<XmsgPackSetting> Settings()
    {
        lock (_gate)
        {
            IReadOnlyList<FaPack> packs = _packs.List();
            List<XmsgPackSetting> list = new List<XmsgPackSetting>(packs.Count);
            for (int i = 0; i < packs.Count; i++)
            {
                CosmosPackOrigin? origin = FindOrigin(packs[i].Name);
                if (origin?.Setting != null)
                {
                    list.Add(Copy(origin.Setting));
                }
            }

            return list;
        }
    }

    /// <summary>
    /// Opens a pack from a setting and adds it to the file server.
    /// </summary>
    /// <param name="setting">
    /// The pack setting: exactly one of a folder, an image or an archive MD5.
    /// </param>
    /// <param name="message">
    /// Receives what went wrong, in plain words; empty when it worked.
    /// </param>
    /// <returns>
    /// <see cref="CosmosPackResult.Done"/>; <see cref="CosmosPackResult.Clash"/> when the name is taken;
    /// <see cref="CosmosPackResult.NotFound"/> when the archive has no image with that MD5;
    /// <see cref="CosmosPackResult.Refused"/> when the setting cannot be opened.
    /// </returns>
    public CosmosPackResult Add(XmsgPackSetting setting, out string message)
    {
        ArgumentNullException.ThrowIfNull(setting);
        XmsgPackSetting own = Copy(setting);
        lock (_gate)
        {
            if (!string.IsNullOrWhiteSpace(own.NameOverride) && _packs.Find(own.NameOverride) != null)
            {
                message = "A pack named " + own.NameOverride.Trim().ToUpperInvariant() + " is already there. Give this one another name.";
                return CosmosPackResult.Clash;
            }

            if (!string.IsNullOrWhiteSpace(own.ArchiveMd5))
            {
                CosmosPackResult checkedArchive = CheckArchive(own, out message);
                if (checkedArchive != CosmosPackResult.Done)
                {
                    return checkedArchive;
                }
            }

            XmsgFileServerStore.DisposeAll owned = new XmsgFileServerStore.DisposeAll();
            FaPack pack;
            try
            {
                pack = XmsgFileServerStore.OpenPack(own, 0, _tempCacheDir, _cache, _archive, _packs, owned, _friends);
            }
            catch (Exception e) when (IsOpenFailure(e))
            {
                owned.Dispose();
                message = e.Message;
                return CosmosPackResult.Refused;
            }

            if (_packs.Find(pack.Name) != null)
            {
                owned.Dispose();
                message = "A pack named " + pack.Name + " is already there. Give this one a name override.";
                return CosmosPackResult.Clash;
            }

            _packs.Add(pack);
            _origins.Add(new CosmosPackOrigin(pack.Name, own, owned));
            message = string.Empty;
            return CosmosPackResult.Done;
        }
    }

    /// <summary>
    /// Removes a pack from the file server and closes its folder or image.
    /// </summary>
    /// <param name="name">
    /// The pack name.
    /// </param>
    /// <returns>
    /// <see cref="CosmosPackResult.Done"/>, or <see cref="CosmosPackResult.NotFound"/>.
    /// </returns>
    public CosmosPackResult Remove(string name)
    {
        lock (_gate)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return CosmosPackResult.NotFound;
            }

            FaPack? removed = _packs.Remove(name);
            if (removed == null)
            {
                return CosmosPackResult.NotFound;
            }

            CosmosPackOrigin? origin = FindOrigin(removed.Name);
            if (origin != null)
            {
                _origins.Remove(origin);
                origin.Owned?.Dispose();
            }

            return CosmosPackResult.Done;
        }
    }

    /// <summary>
    /// Changes a pack's name, read-only setting or security setting; a null value keeps it.
    /// </summary>
    /// <param name="name">
    /// The pack's current name.
    /// </param>
    /// <param name="newName">
    /// The new name (stored as the name override), or null to keep it.
    /// </param>
    /// <param name="readOnly">
    /// The new read-only setting, or null to keep it.
    /// </param>
    /// <param name="security">
    /// The new security setting, or null to keep it.
    /// </param>
    /// <param name="message">
    /// Receives what went wrong, in plain words; empty when it worked.
    /// </param>
    /// <returns>
    /// <see cref="CosmosPackResult.Done"/>, <see cref="CosmosPackResult.NotFound"/>,
    /// <see cref="CosmosPackResult.Clash"/> when the new name is taken, or
    /// <see cref="CosmosPackResult.Refused"/>.
    /// </returns>
    public CosmosPackResult Change(string name, string? newName, bool? readOnly, bool? security, out string message)
    {
        lock (_gate)
        {
            message = string.Empty;
            FaPack? pack = string.IsNullOrWhiteSpace(name) ? null : _packs.Find(name);
            if (pack == null)
            {
                message = "There is no pack named " + name + ".";
                return CosmosPackResult.NotFound;
            }

            string target = string.IsNullOrWhiteSpace(newName) ? pack.Name : newName.Trim().ToUpperInvariant();
            bool wantReadOnly = readOnly ?? pack.ReadOnly;
            bool wantSecurity = security ?? pack.Security;
            FaPack? other = _packs.Find(target);
            if (other != null && !ReferenceEquals(other, pack))
            {
                message = "A pack named " + target + " is already there.";
                return CosmosPackResult.Clash;
            }

            CosmosPackOrigin? origin = FindOrigin(pack.Name);
            XmsgPackSetting? setting = origin?.Setting;
            if (setting == null)
            {
                // The pack from the old single setting: its storage was opened writable, so read-only
                // is a refusal in front of it, and the flags can change in place. Not saved.
                _packs.Change(pack.Name, target, wantReadOnly, wantSecurity);
                if (origin != null)
                {
                    origin.Name = target;
                }

                return CosmosPackResult.Done;
            }

            XmsgPackSetting changed = Copy(setting);
            if (!string.Equals(target, pack.Name, StringComparison.Ordinal))
            {
                changed.NameOverride = target;
            }

            changed.ReadOnly = wantReadOnly;
            changed.Security = wantSecurity;
            if (!wantReadOnly && AlwaysReadOnly(setting))
            {
                message = "Pack " + pack.Name + " is a packed image or an archive image, a cached copy, so it can only be read.";
                return CosmosPackResult.Refused;
            }

            if (wantReadOnly == pack.ReadOnly)
            {
                _packs.Change(pack.Name, target, wantReadOnly, wantSecurity);
                origin!.Name = target;
                origin.Setting = changed;
                return CosmosPackResult.Done;
            }

            // Read-only changes: open it again, because storage opened read-only cannot be written
            // through. The old one is closed first, so a writable image is not open twice.
            origin!.Owned?.Dispose();
            XmsgFileServerStore.DisposeAll owned = new XmsgFileServerStore.DisposeAll();
            FaPack reopened;
            try
            {
                reopened = XmsgFileServerStore.OpenPack(changed, 0, _tempCacheDir, _cache, _archive, null, owned, _friends);
            }
            catch (Exception e) when (IsOpenFailure(e))
            {
                owned.Dispose();
                _packs.Remove(pack.Name);
                _origins.Remove(origin);
                message = "Pack " + pack.Name + " could not be opened again and was taken off: " + e.Message;
                return CosmosPackResult.Refused;
            }

            _packs.Replace(pack.Name, reopened);
            origin.Name = reopened.Name;
            origin.Setting = changed;
            origin.Owned = owned;
            return CosmosPackResult.Done;
        }
    }

    /// <summary>
    /// Serves the pack from the file server's single storage setting (PACK-ONE, or the name it was given) from other
    /// storage while the server runs, when the <c>mounts.json</c> volume it is made from moved. The pack keeps its
    /// name, read-only and security settings; the old storage is closed.
    /// </summary>
    /// <param name="folders">
    /// The store made from the new storage.
    /// </param>
    /// <param name="keepOpen">
    /// What the new store needs kept open, closed with the pack; or null.
    /// </param>
    /// <returns>
    /// True when the pack was there and now serves the new store; false when there is no such pack (it was
    /// removed), and nothing changed.
    /// </returns>
    public bool ReplaceSingleStore(FaUserFolders folders, IDisposable? keepOpen)
    {
        ArgumentNullException.ThrowIfNull(folders);
        lock (_gate)
        {
            for (int i = 0; i < _origins.Count; i++)
            {
                CosmosPackOrigin origin = _origins[i];
                if (origin.Setting != null)
                {
                    continue;
                }

                FaPack? pack = _packs.Find(origin.Name);
                if (pack == null)
                {
                    return false;
                }

                XmsgFileServerStore.DisposeAll owned = new XmsgFileServerStore.DisposeAll();
                owned.Add(keepOpen);
                _packs.Replace(pack.Name, new FaPack(pack.Name, folders, pack.ReadOnly, pack.Security));
                XmsgFileServerStore.DisposeAll? old = origin.Owned;
                origin.Owned = owned;

                // Closed last, once the pack set hands out the new store only.
                old?.Dispose();
                return true;
            }

            return false;
        }
    }

    /// <summary>
    /// Closes every pack this host knows how to close, at shutdown.
    /// </summary>
    public void Dispose()
    {
        lock (_gate)
        {
            for (int i = 0; i < _origins.Count; i++)
            {
                _origins[i].Owned?.Dispose();
            }
        }
    }

    private CosmosPackResult CheckArchive(XmsgPackSetting setting, out string message)
    {
        message = string.Empty;
        if (_archive == null)
        {
            message = "The Norsk Data archive is not set up on this server.";
            return CosmosPackResult.Refused;
        }

        string md5 = setting.ArchiveMd5!.Trim();
        NdArchiveImage? image;
        try
        {
            image = _archive.FindAsync(md5).GetAwaiter().GetResult();
        }
        catch (Exception e) when (e is HttpRequestException || e is InvalidDataException || e is IOException)
        {
            message = "The Norsk Data archive could not be read: " + e.Message;
            return CosmosPackResult.Refused;
        }

        if (image == null)
        {
            message = "The Norsk Data archive has no image with MD5 " + md5 + ".";
            return CosmosPackResult.NotFound;
        }

        if (string.IsNullOrWhiteSpace(setting.NameOverride) && _packs.Find(image.PackName) != null)
        {
            message = "The archive image is named " + image.PackName + ", which another pack has. Give it a name override.";
            return CosmosPackResult.Clash;
        }

        return CosmosPackResult.Done;
    }

    private CosmosPackOrigin? FindOrigin(string name)
    {
        for (int i = 0; i < _origins.Count; i++)
        {
            if (string.Equals(_origins[i].Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return _origins[i];
            }
        }

        return null;
    }

    private static bool AlwaysReadOnly(XmsgPackSetting setting)
    {
        return !string.IsNullOrWhiteSpace(setting.ArchiveMd5)
            || (!string.IsNullOrWhiteSpace(setting.Image) && ImageCache.IsPacked(setting.Image!));
    }

    private static bool IsOpenFailure(Exception e)
    {
        return e is InvalidOperationException || e is NotSupportedException || e is IOException
            || e is UnauthorizedAccessException || e is HttpRequestException || e is ArgumentException
            || e is InvalidDataException;
    }

    private static XmsgPackSetting Copy(XmsgPackSetting s)
    {
        return new XmsgPackSetting
        {
            Folder = s.Folder,
            Image = s.Image,
            ArchiveMd5 = s.ArchiveMd5,
            ReadOnly = s.ReadOnly,
            NameOverride = s.NameOverride,
            Security = s.Security,
        };
    }
}
