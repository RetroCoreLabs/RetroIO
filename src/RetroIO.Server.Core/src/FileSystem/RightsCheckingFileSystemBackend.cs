//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using RetroIO.Storage.Core;
using RetroIO.Storage.Ndfs.PropertyBags;
using RetroIO.Storage.Ndfs.Security;

namespace RetroIO.Server.Core.FileSystem;

/// <summary>
/// Sits in front of the storage and is the one place file rights are checked, so every server (TNFS,
/// Econet, COSMOS, the management API) gets the same rules without knowing them. Calls it allows are
/// handed on unchanged to the storage behind it; a refused call throws
/// <see cref="UnauthorizedAccessException"/>, which each server turns into its own error.
/// </summary>
/// <remarks>
/// Checking is on unless the storage's folder settings turn it off (<see cref="StorageFolderSettings.CheckRights"/>,
/// on by default since 2026-12-01); when off, every call goes straight through.
///
/// The rules, when on:
///  - administrators and the server's own work (the system caller) pass every check;
///  - the owner of a file is the user who created it, stored under <see cref="FileRights.OwnerPropertyKey"/>;
///    a file from before has the owner of the home folder it sits in, or no owner when it is in none, and
///    so has every file on a storage with no place for an owner (a disk image of a format that keeps
///    none): nothing is stored there for it (decided by Ronny, 2026-12-02);
///  - the rights word is stored under <see cref="FileRights.PropertyKey"/>; a file without one gets
///    <see cref="FileRights.SintranDefault"/>;
///  - a file with no rights word but an Acorn access byte (set by the Econet server) is checked with the
///    byte mapped onto the word (<see cref="FileRights.FromAcornAccess"/>), and changing that byte counts as
///    changing the rights; a file on a SINTRAN pack is checked with its own access word
///    (<see cref="FileRights.SintranAccessPropertyKey"/>), which has the same layout;
///  - on a SINTRAN pack (the Norsk Data model) the caller is the owner, a friend (on the owner's friend
///    list, which may name the caller or a group it is in), or other, and gets that one level only;
///  - on every other storage the letters are added together (a union): the owner letters when the
///    caller owns the entry, the friend letters when it is on the owner's friend list, the letters of
///    every grant naming the caller or one of its groups (<see cref="FileRightsGrants.PropertyKey"/>,
///    stored beside the rights word; a file without grants has none), and the other letters;
///  - a <see cref="PublicStandingSecurityContext"/> is always other, with no friend and no grants;
///  - read and listing need R; changing bytes needs W; writing at the end needs W or A; replacing a file
///    needs W and no lock; creating needs D on the folder; deleting and renaming need D and no lock;
///    changing the rights needs D.
///
/// Speed: the owner and the word of each path are read once and kept in a cache, which is cleared for a
/// path when its properties change, or it is moved or deleted (the whole cache for a folder). A check
/// that hits the cache is one lookup and one AND, and allocates nothing.
/// </remarks>
public sealed class RightsCheckingFileSystemBackend : IFileSystemBackend
{
    private readonly IFileSystemBackend _inner;
    // The storage's folder settings, read on every call: the management API changes this object in place,
    // so switching the check on or off reaches a running server at once.
    private readonly StorageFolderSettings? _settings;
    private readonly IFileFriendDirectory? _friends;
    private readonly string[]? _homePattern;
    private readonly int _homeUserIndex;
    private readonly ConcurrentDictionary<string, RightsEntry> _cache =
        new ConcurrentDictionary<string, RightsEntry>(PathKeyComparer.Instance);

    /// <summary>
    /// Puts a rights check that checks nothing in front of a storage.
    /// </summary>
    /// <param name="inner">
    /// The storage the calls go to.
    /// </param>
    public RightsCheckingFileSystemBackend(IFileSystemBackend inner)
        : this(inner, null, null)
    {
    }

    /// <summary>
    /// Puts the rights check in front of a storage.
    /// </summary>
    /// <param name="inner">
    /// The storage the allowed calls go to.
    /// </param>
    /// <param name="settings">
    /// The storage's folder settings: whether to check, and the home folder pattern that gives the
    /// owner of a file from before. Null: no checks.
    /// </param>
    /// <param name="friends">
    /// The friend lists. Null: nobody is anybody's friend.
    /// </param>
    public RightsCheckingFileSystemBackend(IFileSystemBackend inner, StorageFolderSettings? settings, IFileFriendDirectory? friends)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _settings = settings;
        _friends = friends;
        _homeUserIndex = -1;

        string? pattern = settings?.HomeFolderPattern;
        if (string.IsNullOrWhiteSpace(pattern) && settings != null && settings.UsesLayout())
        {
            // The shared layout: a file from before belongs to the user whose folder under users/ holds
            // it, whatever area it is in (econet, cosmos, tnfs or shared). Anchored at the root, so a
            // folder called users deeper down names nobody.
            pattern = settings.Root!.Replace('\\', '/').TrimEnd('/') + "/" + StorageLayout.UsersFolder + "/" + StorageFolderSettings.UserToken;
        }

        if (!string.IsNullOrWhiteSpace(pattern))
        {
            string[] parts = pattern!.Replace('\\', '/').Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                if (string.Equals(parts[i], StorageFolderSettings.UserToken, StringComparison.OrdinalIgnoreCase))
                {
                    _homeUserIndex = i;
                    break;
                }
            }

            if (_homeUserIndex >= 0)
            {
                _homePattern = parts;
            }
        }
    }

    /// <summary>
    /// The key in a refusal's <see cref="Exception.Data"/> that holds the <see cref="FileOperation"/> refused,
    /// so a server that answers each kind of refusal with its own number (COSMOS: not read access, not
    /// write access, not directory access) can choose it. The refusal stays a plain
    /// <see cref="UnauthorizedAccessException"/>, which every server already turns into its own error.
    /// </summary>
    public const string RefusedOperationKey = "rights.refusedOperation";

    /// <summary>
    /// Says whether an exception is a refusal by a rights check, and which work it refused.
    /// </summary>
    /// <param name="exception">
    /// The exception caught.
    /// </param>
    /// <param name="operation">
    /// Receives the work refused; <see cref="FileOperation.Read"/> when it is not a rights refusal.
    /// </param>
    /// <returns>
    /// True when the exception came from a rights check.
    /// </returns>
    public static bool TryGetRefusedOperation(Exception exception, out FileOperation operation)
    {
        ArgumentNullException.ThrowIfNull(exception);
        if (exception is UnauthorizedAccessException && exception.Data[RefusedOperationKey] is FileOperation refused)
        {
            operation = refused;
            return true;
        }

        operation = FileOperation.Read;
        return false;
    }

    /// <summary>
    /// The storage behind the check.
    /// </summary>
    public IFileSystemBackend Inner => _inner;

    /// <summary>
    /// True when rights are checked on this storage.
    /// </summary>
    public bool IsChecking => _settings != null && _settings.CheckRights;

    /// <summary>
    /// How many paths are in the cache now.
    /// </summary>
    public int CachedPathCount => _cache.Count;

    /// <summary>
    /// Forgets the rights kept in the cache for one path, so the next check reads them from the storage
    /// again. Used when the rights were changed through another opening of the same storage: the rights
    /// are stored once, on the storage, but every opening keeps its own copy of them in its cache.
    /// </summary>
    /// <param name="path">
    /// The path, as this opening names it.
    /// </param>
    public void Forget(string path)
    {
        _cache.TryRemove(path, out _);
    }

    /// <summary>
    /// Refuses the work unless the caller may do it on the path. This is the check every call below
    /// makes; servers may also call it directly.
    /// </summary>
    /// <param name="caller">
    /// Who is asking.
    /// </param>
    /// <param name="path">
    /// The file or folder the work is done on (for <see cref="FileOperation.Create"/>, the folder the
    /// new entry is made in).
    /// </param>
    /// <param name="operation">
    /// The work asked for.
    /// </param>
    /// <exception cref="UnauthorizedAccessException">
    /// Thrown when the caller may not do it. Its <see cref="Exception.Data"/> names the work refused under
    /// <see cref="RefusedOperationKey"/> (read it with <see cref="TryGetRefusedOperation"/>).
    /// </exception>
    public void Demand(ISecurityContext caller, string path, FileOperation operation)
    {
        if (!IsChecking || caller.IsAdministrator)
        {
            return;
        }

        RightsEntry entry = Lookup(path);
        FileRightBits friendMask = FileRightBits.None;
        FileRightsLevel level = LevelOf(caller, entry.Owner, ref friendMask);
        bool allowed = entry.IsNorskData
            ? entry.Rights.Allows(level, friendMask, operation)
            : entry.Rights.AllowsBits(Combined(caller, entry, level, friendMask), operation);
        if (!allowed)
        {
            UnauthorizedAccessException refused = new UnauthorizedAccessException("Access denied: " + operation.ToString() + " on " + path);
            refused.Data[RefusedOperationKey] = operation;
            throw refused;
        }
    }

    /// <summary>
    /// What a caller has on a storage that is not a Norsk Data storage. The parts are added together (a
    /// union, Ronny 2026-11-30): the owner letters when the caller owns the entry, the friend letters
    /// (cut down to the caller's mask) when the caller is on the owner's friend list, the letters of every
    /// grant that names the caller or a group it is in, and the other letters, which everybody has. So no
    /// part ever takes away what another gives. A caller that reached the entry by a public path (an
    /// Acorn path from $) or is anonymous gets the other letters only. Allocates nothing.
    /// </summary>
    private static FileRightBits Combined(ISecurityContext caller, RightsEntry entry, FileRightsLevel level, FileRightBits friendMask)
    {
        FileRightBits have = entry.Rights.Other;
        if (caller.IsAnonymous || caller is PublicStandingSecurityContext)
        {
            return have;
        }

        if (level == FileRightsLevel.Owner)
        {
            have |= entry.Rights.Owner;
        }
        else if (level == FileRightsLevel.Friend)
        {
            have |= entry.Rights.Friend & friendMask;
        }

        if (entry.Grants.Length > 0)
        {
            have |= FileRightsGrants.For(entry.Grants, caller.UserDisplayName, caller.Groups);
        }

        return have;
    }

    /// <summary>
    /// Reads the owner and rights that apply to a path, as the check sees them.
    /// </summary>
    /// <param name="path">
    /// The file or folder.
    /// </param>
    /// <param name="owner">
    /// The owner's user name, or null when it has none.
    /// </param>
    /// <returns>
    /// The rights word that applies (the stored one, or the SINTRAN defaults).
    /// </returns>
    public FileRights GetEffectiveRights(string path, out string? owner)
    {
        RightsEntry entry = Lookup(path);
        owner = entry.Owner;
        return entry.Rights;
    }

    /// <summary>
    /// Reads the extra grants (users and groups) of a path, as the check sees them.
    /// </summary>
    /// <param name="path">
    /// The file or folder.
    /// </param>
    /// <returns>
    /// The grants; empty when there are none, and always empty on a Norsk Data storage.
    /// </returns>
    public FileRightsGrant[] GetGrants(string path)
    {
        return Lookup(path).Grants;
    }

    /// <summary>
    /// Says which rights model a path is checked with.
    /// </summary>
    /// <param name="path">
    /// The file or folder.
    /// </param>
    /// <returns>
    /// True for the Norsk Data model (a file on a SINTRAN pack: owner, friend or other, one of the
    /// three, and no grants); false for the model of every other storage (owner and other plus grants,
    /// added together).
    /// </returns>
    public bool UsesNorskDataModel(string path)
    {
        return Lookup(path).IsNorskData;
    }

    /// <summary>
    /// True when the storage behind is a Norsk Data storage (a SINTRAN disk image): it keeps the SINTRAN
    /// access word on its files, so its files are checked the Norsk Data way and have no grants.
    /// </summary>
    public bool IsNorskDataStorage => Array.IndexOf(_inner.GetAttributeCapabilities().SupportedPropertyKeys, FileRights.SintranAccessPropertyKey) >= 0;

    /// <inheritdoc/>
    public bool DirectoryExists(ISecurityContext caller, string path)
    {
        return _inner.DirectoryExists(caller, path);
    }

    /// <inheritdoc/>
    public void CreateDirectory(ISecurityContext caller, string path)
    {
        bool made = false;
        if (IsChecking && !caller.IsAdministrator && !_inner.DirectoryExists(SystemSecurityContext.Instance, path))
        {
            Demand(caller, ParentOf(path), FileOperation.Create);
            made = true;
        }

        _inner.CreateDirectory(caller, path);
        if (made)
        {
            RecordOwner(caller, path);
        }
    }

    /// <inheritdoc/>
    public void DeleteFile(ISecurityContext caller, string path)
    {
        Demand(caller, path, FileOperation.Delete);
        _inner.DeleteFile(caller, path);
        _cache.TryRemove(path, out _);
    }

    /// <inheritdoc/>
    public void DeleteDirectory(ISecurityContext caller, string path)
    {
        Demand(caller, path, FileOperation.Delete);
        _inner.DeleteDirectory(caller, path);

        // Everything below the folder went with it.
        _cache.Clear();
    }

    /// <inheritdoc/>
    public void MoveFile(ISecurityContext caller, string sourcePath, string destinationPath)
    {
        DemandMove(caller, sourcePath, destinationPath);
        _inner.MoveFile(caller, sourcePath, destinationPath);
        _cache.TryRemove(sourcePath, out _);
        _cache.TryRemove(destinationPath, out _);
    }

    /// <inheritdoc/>
    public void MoveDirectory(ISecurityContext caller, string sourcePath, string destinationPath)
    {
        DemandMove(caller, sourcePath, destinationPath);
        _inner.MoveDirectory(caller, sourcePath, destinationPath);

        // Everything below the folder moved with it.
        _cache.Clear();
    }

    /// <inheritdoc/>
    public bool FileExists(ISecurityContext caller, string path)
    {
        return _inner.FileExists(caller, path);
    }

    /// <inheritdoc/>
    public IEnumerable<string> EnumerateFileSystemEntries(ISecurityContext caller, string path)
    {
        Demand(caller, path, FileOperation.Read);
        return _inner.EnumerateFileSystemEntries(caller, path);
    }

    /// <inheritdoc/>
    public string GetFileName(string path)
    {
        return _inner.GetFileName(path);
    }

    /// <inheritdoc/>
    public bool IsDirectory(ISecurityContext caller, string path)
    {
        return _inner.IsDirectory(caller, path);
    }

    /// <inheritdoc/>
    public BackendFileInfo? GetFileInfo(ISecurityContext caller, string path)
    {
        return _inner.GetFileInfo(caller, path);
    }

    /// <inheritdoc/>
    public FileStream OpenFile(ISecurityContext caller, string path, FileMode mode, FileAccess access)
    {
        bool made = false;
        if (IsChecking && !caller.IsAdministrator)
        {
            if (!_inner.FileExists(SystemSecurityContext.Instance, path))
            {
                // Opening a file that is not there either makes it (create in the folder) or fails
                // in the storage behind, as before.
                if (mode != FileMode.Open && mode != FileMode.Truncate)
                {
                    Demand(caller, ParentOf(path), FileOperation.Create);
                    made = true;
                }
            }
            else
            {
                if ((access & FileAccess.Read) != 0)
                {
                    Demand(caller, path, FileOperation.Read);
                }

                if ((access & FileAccess.Write) != 0)
                {
                    if (mode == FileMode.Append)
                    {
                        Demand(caller, path, FileOperation.Append);
                    }
                    else if (mode == FileMode.Create || mode == FileMode.Truncate)
                    {
                        Demand(caller, path, FileOperation.Overwrite);
                    }
                    else
                    {
                        // A stream opened for writing at any place: append-only is not enough.
                        Demand(caller, path, FileOperation.Write);
                    }
                }
            }
        }

        FileStream stream = _inner.OpenFile(caller, path, mode, access);
        if (made)
        {
            try
            {
                RecordOwnerOfNewFile(caller, path, stream);
            }
            catch
            {
                // The caller never gets the stream, so nobody else would close it.
                stream.Dispose();
                throw;
            }
        }

        return stream;
    }

    /// <inheritdoc/>
    public string GetFullPath(string path)
    {
        return _inner.GetFullPath(path);
    }

    /// <inheritdoc/>
    public string CombinePath(params string[] paths)
    {
        return _inner.CombinePath(paths);
    }

    /// <inheritdoc/>
    public FileSystemCapabilities GetAttributeCapabilities()
    {
        return _inner.GetAttributeCapabilities();
    }

    /// <inheritdoc/>
    public bool CanHoldProperty(ISecurityContext caller, string path, string propertyKey)
    {
        return _inner.CanHoldProperty(caller, path, propertyKey);
    }

    /// <inheritdoc/>
    public IDictionary<string, object>? GetObjectProperties(ISecurityContext caller, string path)
    {
        return _inner.GetObjectProperties(caller, path);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// A server that does not know about rights writes its bag without the rights and owner keys; they
    /// are carried over from what is stored, so such a write never drops them. Changing either key
    /// needs D; any other change needs W. On a SINTRAN pack the write is turned into what the pack can
    /// hold (see <see cref="ForSintranPack"/>).
    /// </remarks>
    public void SetObjectProperties(ISecurityContext caller, string path, IDictionary<string, object> propertyBag)
    {
        IDictionary<string, object>? stored = _inner.GetObjectProperties(SystemSecurityContext.Instance, path);
        bool changesRights = ChangesKey(propertyBag, stored, FileRights.PropertyKey)
            || ChangesKey(propertyBag, stored, FileRights.AcornAccessPropertyKey)
            || ChangesKey(propertyBag, stored, FileRights.OwnerPropertyKey)
            || ChangesKey(propertyBag, stored, FileRightsGrants.PropertyKey);
        Demand(caller, path, changesRights ? FileOperation.ChangeRights : FileOperation.Write);

        if (stored != null && stored.ContainsKey(FileRights.SintranAccessPropertyKey))
        {
            Dictionary<string, object> packChanges = ForSintranPack(propertyBag, stored);
            if (packChanges.Count > 0)
            {
                _inner.SetObjectProperties(caller, path, packChanges);
            }

            _cache.TryRemove(path, out _);
            return;
        }

        IDictionary<string, object> bag = propertyBag;
        if (stored != null
            && ((!propertyBag.ContainsKey(FileRights.PropertyKey) && stored.ContainsKey(FileRights.PropertyKey))
                || (!propertyBag.ContainsKey(FileRights.OwnerPropertyKey) && stored.ContainsKey(FileRights.OwnerPropertyKey))
                || (!propertyBag.ContainsKey(FileRightsGrants.PropertyKey) && stored.ContainsKey(FileRightsGrants.PropertyKey))))
        {
            bag = new Dictionary<string, object>(propertyBag);
            CarryOver(stored, bag, FileRights.PropertyKey);
            CarryOver(stored, bag, FileRights.OwnerPropertyKey);
            CarryOver(stored, bag, FileRightsGrants.PropertyKey);
        }

        _inner.SetObjectProperties(caller, path, bag);
        _cache.TryRemove(path, out _);
    }

    /// <inheritdoc/>
    public void MoveObjectProperties(ISecurityContext caller, string fromPath, string toPath)
    {
        _inner.MoveObjectProperties(caller, fromPath, toPath);
        _cache.TryRemove(fromPath, out _);
        _cache.TryRemove(toPath, out _);
    }

    /// <inheritdoc/>
    public void DeleteObjectProperties(ISecurityContext caller, string path)
    {
        _inner.DeleteObjectProperties(caller, path);
        _cache.TryRemove(path, out _);
    }

    /// <inheritdoc/>
    public bool TryGetSpace(ISecurityContext caller, string path, out long freeBytes, out long totalBytes)
    {
        return _inner.TryGetSpace(caller, path, out freeBytes, out totalBytes);
    }

    /// <summary>
    /// Says which level a caller is at for a file with the given owner.
    /// </summary>
    private FileRightsLevel LevelOf(ISecurityContext caller, string? owner, ref FileRightBits friendMask)
    {
        // A caller that reached the file by a public path (an Acorn path from $) is other even to its own files.
        if (owner == null || caller.IsAnonymous || caller is PublicStandingSecurityContext)
        {
            return FileRightsLevel.Other;
        }

        string? name = caller.UserDisplayName;
        if (name == null)
        {
            return FileRightsLevel.Other;
        }

        if (string.Equals(name, owner, StringComparison.OrdinalIgnoreCase))
        {
            return FileRightsLevel.Owner;
        }

        if (_friends != null)
        {
            FileRightBits mask = _friends.FriendMask(owner, name);
            if (mask != FileRightBits.None)
            {
                friendMask = mask;
                return FileRightsLevel.Friend;
            }
        }

        return FileRightsLevel.Other;
    }

    /// <summary>
    /// The owner and word of a path, from the cache or read once from the storage.
    /// </summary>
    private RightsEntry Lookup(string path)
    {
        if (_cache.TryGetValue(path, out RightsEntry? cached))
        {
            return cached;
        }

        IDictionary<string, object>? properties = _inner.GetObjectProperties(SystemSecurityContext.Instance, path);
        FileRights rights = FileRights.SintranDefault;
        string? owner = null;
        if (properties != null)
        {
            if (properties.TryGetValue(FileRights.PropertyKey, out object? word) && FileRights.TryReadWord(word, out ushort value))
            {
                rights = new FileRights(value);
            }
            else if (properties.TryGetValue(FileRights.AcornAccessPropertyKey, out object? acorn) && FileRights.TryReadWord(acorn, out ushort acornAccess))
            {
                // No rights word, but the Acorn file server has set an access byte: that byte is the rights.
                rights = FileRights.FromAcornAccess((byte)acornAccess, _inner.DirectoryExists(SystemSecurityContext.Instance, path));
            }
            else if (properties.TryGetValue(FileRights.SintranAccessPropertyKey, out object? sintran) && FileRights.TryReadWord(sintran, out ushort accessWord))
            {
                // A file on a SINTRAN pack: its access word is the rights word.
                rights = FileRights.FromSintranAccess(accessWord);
            }

            if (properties.TryGetValue(FileRights.OwnerPropertyKey, out object? storedOwner)
                && storedOwner is string ownerName
                && ownerName.Length > 0)
            {
                owner = ownerName;
            }
            else if (properties.ContainsKey(FileRights.SintranAccessPropertyKey)
                && properties.TryGetValue(NdfsPropertyBagKeys.UserName, out object? packUser)
                && packUser is string packUserName
                && packUserName.Length > 0)
            {
                // A file on a SINTRAN pack belongs to the user whose folder holds it.
                owner = packUserName;
            }
        }

        if (owner == null)
        {
            owner = HomeOwnerOf(path);
        }

        // A file on a SINTRAN pack is checked the Norsk Data way and has no grants; anywhere else the
        // grants are read from beside the rights word. A line that cannot be read gives no grants, so a
        // damaged line never gives anybody more than the word does.
        bool isNorskData = properties != null && properties.ContainsKey(FileRights.SintranAccessPropertyKey);
        FileRightsGrant[] grants = Array.Empty<FileRightsGrant>();
        if (!isNorskData
            && properties != null
            && properties.TryGetValue(FileRightsGrants.PropertyKey, out object? grantLine)
            && !FileRightsGrants.TryParse(grantLine, out grants))
        {
            grants = Array.Empty<FileRightsGrant>();
        }

        RightsEntry entry = new RightsEntry(owner, rights, grants, isNorskData);
        _cache[path] = entry;
        return entry;
    }

    /// <summary>
    /// The user whose home folder holds the path, found with the home folder pattern, or null.
    /// </summary>
    private string? HomeOwnerOf(string path)
    {
        if (_homePattern == null)
        {
            return null;
        }

        string[] segments = path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        int length = _homePattern.Length;
        for (int start = 0; start + length <= segments.Length; start++)
        {
            bool matches = true;
            for (int i = 0; i < length; i++)
            {
                if (i != _homeUserIndex
                    && !string.Equals(segments[start + i], _homePattern[i], StringComparison.OrdinalIgnoreCase))
                {
                    matches = false;
                    break;
                }
            }

            if (matches)
            {
                return segments[start + _homeUserIndex];
            }
        }

        return null;
    }

    /// <summary>
    /// Turns a property write on a SINTRAN pack into the changes the pack can hold. The pack keeps the
    /// rights in the file's own access word, which has the same layout as the rights word (public bits
    /// 14-10, friend 9-5, own 4-0), and takes it as SINTRAN letters, the one access key it changes in
    /// place. The owner is not stored per file: an NDFS object entry names its owner only as the user
    /// whose object chain holds it (byte 34, the user index), so the owner is the user folder the file
    /// is in, and an owner key naming anybody else is refused. Every other key is passed on only when
    /// it differs from what is stored, so the pack still refuses a real change it cannot make.
    /// </summary>
    /// <param name="bag">
    /// The properties given with the write.
    /// </param>
    /// <param name="stored">
    /// The pack's properties for the file as they are now.
    /// </param>
    /// <returns>
    /// The changes to hand to the pack; empty when nothing changes.
    /// </returns>
    /// <exception cref="NotSupportedException">
    /// Thrown when the owner key names a user other than the one whose folder holds the file.
    /// </exception>
    private static Dictionary<string, object> ForSintranPack(IDictionary<string, object> bag, IDictionary<string, object> stored)
    {
        Dictionary<string, object> changes = new Dictionary<string, object>(StringComparer.Ordinal);
        using IEnumerator<KeyValuePair<string, object>> e = bag.GetEnumerator();
        while (e.MoveNext())
        {
            string key = e.Current.Key;
            if (key == FileRights.PropertyKey)
            {
                if (!FileRights.TryReadWord(e.Current.Value, out ushort word))
                {
                    throw new ArgumentException("The rights word " + e.Current.Value + " is not a number from 0 to 65535.", nameof(bag));
                }

                // Bit 15, the Acorn lock, has no place in a SINTRAN access word.
                ushort access = (ushort)(word & 0x7FFF);
                if (!stored.TryGetValue(FileRights.SintranAccessPropertyKey, out object? old)
                    || !FileRights.TryReadWord(old, out ushort oldAccess)
                    || (ushort)(oldAccess & 0x7FFF) != access)
                {
                    changes[NdfsPropertyBagKeys.AccessPermissionString] = SintranAccessForm.FormatAccessTriple(access);
                }

                continue;
            }

            if (key == FileRightsGrants.PropertyKey)
            {
                // The Norsk Data model has no grants and the image has no place for them; an empty
                // line asks for nothing and is let through.
                if (!FileRightsGrants.TryParse(e.Current.Value, out FileRightsGrant[] grants) || grants.Length > 0)
                {
                    throw new NotSupportedException("A SINTRAN pack keeps owner, friend and other rights only; grants to other users or groups cannot be stored on it.");
                }

                continue;
            }

            if (key == FileRights.OwnerPropertyKey)
            {
                string owner = e.Current.Value as string ?? string.Empty;
                string folderOwner = stored.TryGetValue(NdfsPropertyBagKeys.UserName, out object? user) ? user as string ?? string.Empty : string.Empty;
                if (owner.Length > 0 && !string.Equals(owner, folderOwner, StringComparison.OrdinalIgnoreCase))
                {
                    throw new NotSupportedException("On a SINTRAN pack the owner of a file is the user whose folder holds it (" + folderOwner + "); it cannot be set to " + owner + ".");
                }

                continue;
            }

            if (!stored.TryGetValue(key, out object? storedValue)
                || !string.Equals(AsText(storedValue), AsText(e.Current.Value), StringComparison.Ordinal))
            {
                changes[key] = e.Current.Value;
            }
        }

        return changes;
    }

    /// <summary>
    /// A property value as text, for comparing a given value with a stored one of another type.
    /// </summary>
    private static string AsText(object? value)
    {
        if (value == null)
        {
            return string.Empty;
        }

        return value is IFormattable formattable
            ? formattable.ToString(null, System.Globalization.CultureInfo.InvariantCulture)
            : value.ToString() ?? string.Empty;
    }

    /// <summary>
    /// Stores the creator of a file that was just opened as a new one. A storage that keeps the
    /// properties on the file itself cannot take them before the file is there, so when its stream
    /// stores the file at close, the owner is stored right after that.
    /// </summary>
    private void RecordOwnerOfNewFile(ISecurityContext caller, string path, FileStream stream)
    {
        if (stream is IStoredOnCloseStream storedOnClose && _inner.GetAttributeCapabilities().SupportsExtendedAttributes)
        {
            storedOnClose.AfterStored = () => RecordOwner(caller, path);
            return;
        }

        RecordOwner(caller, path);
    }

    /// <summary>
    /// Stores the creator of a new file or folder as its owner. On a SINTRAN pack nothing is stored:
    /// the owner there is the user folder the file is in (<see cref="ForSintranPack"/>). The same goes
    /// for every storage with no place for an owner: the user whose home folder the file lies in counts
    /// as its owner (<see cref="HomeOwnerOf"/>), and a file in no home folder has none. A storage that
    /// can hold the owner and fails to store it throws.
    /// </summary>
    private void RecordOwner(ISecurityContext caller, string path)
    {
        string? name = caller.UserDisplayName;
        if (caller.IsAnonymous || string.IsNullOrEmpty(name))
        {
            _cache.TryRemove(path, out _);
            return;
        }

        // Asked of the storage's keys, not of the file: on a disk image the new file is written into
        // the image only when its stream closes, so it cannot be read back yet.
        if (!_inner.CanHoldProperty(SystemSecurityContext.Instance, path, FileRights.OwnerPropertyKey))
        {
            _cache.TryRemove(path, out _);
            return;
        }

        // A storage with the properties on the file takes changes, and may refuse a key it decides
        // itself (a block count, a file type), so it is given the owner alone.
        IDictionary<string, object>? stored = _inner.GetAttributeCapabilities().SupportsExtendedAttributes
            ? null
            : _inner.GetObjectProperties(SystemSecurityContext.Instance, path);
        Dictionary<string, object> bag = stored == null
            ? new Dictionary<string, object>()
            : new Dictionary<string, object>(stored);
        bag[FileRights.OwnerPropertyKey] = name!;
        _inner.SetObjectProperties(SystemSecurityContext.Instance, path, bag);
        _cache.TryRemove(path, out _);
    }

    /// <summary>
    /// A move is a rename of the source and a create in the destination's folder.
    /// </summary>
    private void DemandMove(ISecurityContext caller, string sourcePath, string destinationPath)
    {
        if (!IsChecking || caller.IsAdministrator)
        {
            return;
        }

        Demand(caller, sourcePath, FileOperation.Rename);
        Demand(caller, ParentOf(destinationPath), FileOperation.Create);
    }

    /// <summary>
    /// The folder a path is in; the path itself when it has no folder above it.
    /// </summary>
    private static string ParentOf(string path)
    {
        string trimmed = path.TrimEnd('/', '\\');
        int cut = trimmed.LastIndexOfAny(new[] { '/', '\\' });
        if (cut < 0)
        {
            return path;
        }

        if (cut == 0)
        {
            return trimmed.Substring(0, 1);
        }

        return trimmed.Substring(0, cut);
    }

    /// <summary>
    /// True when the new bag sets a key to something other than what is stored.
    /// </summary>
    private static bool ChangesKey(IDictionary<string, object> bag, IDictionary<string, object>? stored, string key)
    {
        if (!bag.TryGetValue(key, out object? value))
        {
            return false;
        }

        object? old = null;
        if (stored != null)
        {
            stored.TryGetValue(key, out old);
        }

        if (key == FileRights.PropertyKey || key == FileRights.AcornAccessPropertyKey)
        {
            bool hasNew = FileRights.TryReadWord(value, out ushort newWord);
            bool hasOld = FileRights.TryReadWord(old, out ushort oldWord);
            return hasNew != hasOld || newWord != oldWord;
        }

        return !string.Equals(value as string, old as string, StringComparison.Ordinal);
    }

    /// <summary>
    /// Copies a key from the stored bag into the new one when the new one lacks it.
    /// </summary>
    private static void CarryOver(IDictionary<string, object> stored, IDictionary<string, object> bag, string key)
    {
        if (!bag.ContainsKey(key) && stored.TryGetValue(key, out object? value))
        {
            bag[key] = value;
        }
    }

    /// <summary>
    /// The owner and rights word of one path, as kept in the cache.
    /// </summary>
    private sealed class RightsEntry
    {
        public RightsEntry(string? owner, FileRights rights, FileRightsGrant[] grants, bool isNorskData)
        {
            Owner = owner;
            Rights = rights;
            Grants = grants;
            IsNorskData = isNorskData;
        }

        public string? Owner { get; }

        public FileRights Rights { get; }

        // The extra grants (users and groups); always empty on a Norsk Data storage.
        public FileRightsGrant[] Grants { get; }

        // True for a file on a SINTRAN pack: owner, friend or other, one of them, as SINTRAN checks.
        public bool IsNorskData { get; }
    }

    /// <summary>
    /// Compares cache keys so that / and \ count as the same, and (on Windows, where file names are
    /// not case sensitive) upper and lower case too. Allocates nothing.
    /// </summary>
    private sealed class PathKeyComparer : IEqualityComparer<string>
    {
        public static readonly PathKeyComparer Instance = new PathKeyComparer();

        private static readonly bool IgnoreCase = OperatingSystem.IsWindows();

        public bool Equals(string? x, string? y)
        {
            if (ReferenceEquals(x, y))
            {
                return true;
            }

            if (x == null || y == null || x.Length != y.Length)
            {
                return false;
            }

            for (int i = 0; i < x.Length; i++)
            {
                char a = Fold(x[i]);
                char b = Fold(y[i]);
                if (a != b)
                {
                    return false;
                }
            }

            return true;
        }

        public int GetHashCode(string obj)
        {
            int hash = 17;
            for (int i = 0; i < obj.Length; i++)
            {
                hash = unchecked((hash * 31) + Fold(obj[i]));
            }

            return hash;
        }

        private static char Fold(char c)
        {
            if (c == '\\')
            {
                return '/';
            }

            return IgnoreCase ? char.ToUpperInvariant(c) : c;
        }
    }
}
