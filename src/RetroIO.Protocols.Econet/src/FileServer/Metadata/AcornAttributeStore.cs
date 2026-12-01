//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Globalization;
using RetroIO.Protocols.Econet.Protocol.FileServer;
using RetroIO.Server.Core.FileSystem;
using RetroIO.Storage.Core;

namespace RetroIO.Protocols.Econet.FileServer.Metadata;

/// <summary>
/// Reads and writes the Acorn attributes of a file or directory: load address, execution address, access byte, owner and home owner.
/// </summary>
/// <remarks>
/// <para>
/// The attributes are kept in the property bag of the object (see <see cref="AcornProperties"/>), through the shared extended-attribute mechanism of
/// IFileSystemBackend, the one NDFS uses. Where the backend cannot store attributes on the object, the bag lives in the .xat file of the object.
/// The attributes go in an extended
/// attribute, and a side file is used only where extended attributes are not available.
/// </para>
/// <para>
/// Defaults: owner, load, exec and home owner start at 0, and only what the store holds replaces them.
/// The access byte defaults to 0x33 here, as it always has in this server.
/// </para>
/// <para>
/// The length is not an attribute: it is taken from the file. It is always the size of the file.
/// </para>
/// <para>
/// A damaged .xat file reads as no property bag (the defaults apply) and is moved aside to a .xat.bad file by XatSidecar.Read, so the next write
/// starts a fresh .xat file.
/// </para>
/// </remarks>
public static class AcornAttributeStore
{
    /// <summary>
    /// The owner of an object that has no stored owner. The value is 0, which is SYST.
    /// </summary>
    public const ushort DefaultOwner = 0;

    /// <summary>
    /// The access byte of an object that has no stored access byte.
    /// </summary>
    public const byte DefaultAccess = 0x33;

    /// <summary>
    /// The access byte of a folder that has no stored access byte: locked only, as Level 3 MAKDIR
    /// (Uade0E) stores TYPDIR+LOCKED for every folder. A file keeps <see cref="DefaultAccess"/>.
    /// </summary>
    public const byte DefaultFolderAccess = (byte)EconetAccess.Locked;

    /// <summary>
    /// Reads the access byte of a folder, or <see cref="DefaultFolderAccess"/> when none is stored.
    /// </summary>
    /// <param name="fileSystem">
    /// The file system the folder is stored on.
    /// </param>
    /// <param name="caller">
    /// Who is asking.
    /// </param>
    /// <param name="unixPath">
    /// The host path of the folder.
    /// </param>
    /// <returns>
    /// The stored access byte.
    /// </returns>
    public static byte ReadFolderAccess(IFileSystemBackend fileSystem, ISecurityContext caller, string unixPath)
    {
        IDictionary<string, object>? bag = LoadBag(fileSystem, caller, unixPath);
        if (bag != null && TryGetNumber(bag, AcornProperties.Access, out long stored))
            return (byte)(stored & 0xFF);

        return DefaultFolderAccess;
    }

    /// <summary>
    /// Reads the access byte of a folder, or, when none is stored, the configured folder access when an
    /// administrator has set it, else <see cref="DefaultFolderAccess"/>.
    /// </summary>
    /// <param name="fileSystem">
    /// The file system the folder is stored on.
    /// </param>
    /// <param name="caller">
    /// Who is asking.
    /// </param>
    /// <param name="unixPath">
    /// The host path of the folder.
    /// </param>
    /// <param name="configuration">
    /// The file server settings.
    /// </param>
    /// <returns>
    /// The access byte in the stored layout.
    /// </returns>
    public static byte ReadFolderAccess(IFileSystemBackend fileSystem, ISecurityContext caller, string unixPath, Configuration.FileServerConfiguration configuration)
    {
        IDictionary<string, object>? bag = LoadBag(fileSystem, caller, unixPath);
        if (bag != null && TryGetNumber(bag, AcornProperties.Access, out long stored))
            return (byte)(stored & 0xFF);

        return configuration.DefaultDirPermIsSet ? configuration.DefaultDirPerm : DefaultFolderAccess;
    }

    /// <summary>
    /// Reads the load address, execution address, length and access byte of an object. The length is the size of the file.
    /// </summary>
    /// <param name="fileSystem">
    /// The file system the files are stored on.
    /// </param>
    /// <param name="unixPath">
    /// The host path of the object.
    /// </param>
    /// <param name="load">
    /// Receives the load address, 0 when not stored.
    /// </param>
    /// <param name="exec">
    /// Receives the execution address, 0 when not stored.
    /// </param>
    /// <param name="length">
    /// Receives the real file size, 0 when the object is not a file.
    /// </param>
    /// <param name="access">
    /// Receives the access byte, 0x33 when not stored.
    /// </param>
    /// <returns>
    /// True when the object has attributes or the file itself exists, otherwise false.
    /// </returns>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    public static bool TryReadAttributes(IFileSystemBackend fileSystem, ISecurityContext caller, string unixPath, out uint load, out uint exec, out int length, out byte access)
    {
        load = 0;
        exec = 0;
        length = 0;
        access = DefaultAccess;

        if (fileSystem.FileExists(caller, unixPath))
        {
            BackendFileInfo? info = fileSystem.GetFileInfo(caller, unixPath);
            length = (int)(info?.Length ?? 0);
        }

        IDictionary<string, object>? bag = LoadBag(fileSystem, caller, unixPath);
        if (bag == null)
            return fileSystem.FileExists(caller, unixPath);

        if (TryGetNumber(bag, AcornProperties.Load, out long storedLoad))
            load = (uint)storedLoad;
        if (TryGetNumber(bag, AcornProperties.Exec, out long storedExec))
            exec = (uint)storedExec;
        if (TryGetNumber(bag, AcornProperties.Access, out long storedAccess))
            access = (byte)(storedAccess & 0xFF);

        return true;
    }

    /// <summary>
    /// Tells whether an object carries the lock (<c>*ACCESS</c> letter L).
    /// </summary>
    /// <remarks>
    /// Level 3 refuses to delete, rename or save over a locked entry with 0xC3 "Entry locked"
    /// (DELCHK in Uade0DA, RNAMLK in Uade18 of the 1.33 source). An object with no stored access is
    /// not locked.
    /// </remarks>
    /// <param name="fileSystem">
    /// The file system the object is stored on.
    /// </param>
    /// <param name="caller">
    /// Who is asking.
    /// </param>
    /// <param name="unixPath">
    /// The host path of the object.
    /// </param>
    /// <returns>
    /// True when the stored access byte has the lock bit.
    /// </returns>
    public static bool IsLocked(IFileSystemBackend fileSystem, ISecurityContext caller, string unixPath)
    {
        IDictionary<string, object>? bag = LoadBag(fileSystem, caller, unixPath);
        if (bag == null || !TryGetNumber(bag, AcornProperties.Access, out long storedAccess))
            return false;

        return (storedAccess & (long)EconetAccess.Locked) != 0;
    }

    /// <summary>
    /// Writes the load address, execution address and access byte of an object. The owner and the home owner are kept.
    /// </summary>
    /// <param name="fileSystem">
    /// The file system the files are stored on.
    /// </param>
    /// <param name="unixPath">
    /// The host path of the object.
    /// </param>
    /// <param name="load">
    /// The load address.
    /// </param>
    /// <param name="exec">
    /// The execution address.
    /// </param>
    /// <param name="access">
    /// The access byte.
    /// </param>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    public static void WriteAttributes(IFileSystemBackend fileSystem, ISecurityContext caller, string unixPath, uint load, uint exec, byte access)
    {
        IDictionary<string, object> bag = LoadBag(fileSystem, caller, unixPath) ?? new Dictionary<string, object>();
        SetAttributeKeys(bag, load, exec, access);
        fileSystem.SetObjectProperties(caller, unixPath, bag);
    }

    /// <summary>
    /// Writes the attributes of an object with a new owner. The home owner is kept.
    /// </summary>
    /// <param name="fileSystem">
    /// The file system the files are stored on.
    /// </param>
    /// <param name="unixPath">
    /// The host path of the object.
    /// </param>
    /// <param name="load">
    /// The load address.
    /// </param>
    /// <param name="exec">
    /// The execution address.
    /// </param>
    /// <param name="access">
    /// The access byte.
    /// </param>
    /// <param name="owner">
    /// The user number of the new owner.
    /// </param>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    public static void WriteAttributes(IFileSystemBackend fileSystem, ISecurityContext caller, string unixPath, uint load, uint exec, byte access, ushort owner)
    {
        IDictionary<string, object> bag = LoadBag(fileSystem, caller, unixPath) ?? new Dictionary<string, object>();
        SetAttributeKeys(bag, load, exec, access);
        bag[AcornProperties.Owner] = (int)owner;
        fileSystem.SetObjectProperties(caller, unixPath, bag);
    }

    /// <summary>
    /// Reads the owner and the home owner of a file or directory.
    /// </summary>
    /// <param name="fileSystem">
    /// The file system the files are stored on.
    /// </param>
    /// <param name="unixPath">
    /// The host path of the file or directory.
    /// </param>
    /// <param name="owner">
    /// Receives the owner, DefaultOwner when none is stored.
    /// </param>
    /// <param name="homeOf">
    /// Receives the user number whose home directory this is, 0 when none is stored.
    /// </param>
    /// <remarks>
    /// Owner and homeof start at 0 and are replaced only by what the attribute store holds.
    /// </remarks>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    public static void ReadOwnership(IFileSystemBackend fileSystem, ISecurityContext caller, string unixPath, out ushort owner, out ushort homeOf)
    {
        owner = DefaultOwner;
        homeOf = 0;

        IDictionary<string, object>? bag = LoadBag(fileSystem, caller, unixPath);
        if (bag == null)
            return;

        if (TryGetNumber(bag, AcornProperties.Owner, out long storedOwner) && storedOwner >= 0 && storedOwner <= ushort.MaxValue)
            owner = (ushort)storedOwner;
        if (TryGetNumber(bag, AcornProperties.HomeOf, out long storedHomeOf) && storedHomeOf >= 0 && storedHomeOf <= ushort.MaxValue)
            homeOf = (ushort)storedHomeOf;
    }

    /// <summary>
    /// Sets the owner and the home owner of a file or directory. The other properties of an existing bag are kept. A bag is made when there is none.
    /// </summary>
    /// <param name="fileSystem">
    /// The file system the files are stored on.
    /// </param>
    /// <param name="unixPath">
    /// The host path of the file or directory.
    /// </param>
    /// <param name="owner">
    /// The user number of the owner.
    /// </param>
    /// <param name="homeOf">
    /// The user number whose home directory this is, 0 for none.
    /// </param>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    public static void WriteOwnership(IFileSystemBackend fileSystem, ISecurityContext caller, string unixPath, ushort owner, ushort homeOf)
    {
        IDictionary<string, object> bag = LoadBag(fileSystem, caller, unixPath) ?? new Dictionary<string, object>();
        bag[AcornProperties.Owner] = (int)owner;
        bag[AcornProperties.HomeOf] = (int)homeOf;
        fileSystem.SetObjectProperties(caller, unixPath, bag);
    }

    /// <summary>
    /// Records the bytes a new folder took of its maker's space (<see cref="AcornProperties.FolderSize"/>).
    /// </summary>
    /// <param name="fileSystem">
    /// The file system the folder is stored on.
    /// </param>
    /// <param name="caller">
    /// Who is asking.
    /// </param>
    /// <param name="unixPath">
    /// The host path of the folder.
    /// </param>
    /// <param name="size">
    /// The size in bytes.
    /// </param>
    public static void WriteFolderSize(IFileSystemBackend fileSystem, ISecurityContext caller, string unixPath, int size)
    {
        IDictionary<string, object> bag = LoadBag(fileSystem, caller, unixPath) ?? new Dictionary<string, object>();
        bag[AcornProperties.FolderSize] = size;
        fileSystem.SetObjectProperties(caller, unixPath, bag);
    }

    /// <summary>
    /// Reads the bytes a folder took of its maker's space.
    /// </summary>
    /// <param name="fileSystem">
    /// The file system the folder is stored on.
    /// </param>
    /// <param name="caller">
    /// Who is asking.
    /// </param>
    /// <param name="unixPath">
    /// The host path of the folder.
    /// </param>
    /// <returns>
    /// The size in bytes, 0 when none is stored.
    /// </returns>
    public static int ReadFolderSize(IFileSystemBackend fileSystem, ISecurityContext caller, string unixPath)
    {
        IDictionary<string, object>? bag = LoadBag(fileSystem, caller, unixPath);
        if (bag == null || !TryGetNumber(bag, AcornProperties.FolderSize, out long size) || size < 0 || size > int.MaxValue)
            return 0;

        return (int)size;
    }

    /// <summary>
    /// Moves the attributes of an object to the new name of the object.
    /// </summary>
    /// <param name="fileSystem">
    /// The file system the files are stored on.
    /// </param>
    /// <param name="fromPath">
    /// The host path the object had.
    /// </param>
    /// <param name="toPath">
    /// The host path the object has now.
    /// </param>
    /// <remarks>
    /// The attribute file is renamed with the object.
    /// </remarks>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    public static void MoveAttributes(IFileSystemBackend fileSystem, ISecurityContext caller, string fromPath, string toPath)
    {
        fileSystem.MoveObjectProperties(caller, fromPath, toPath);
    }

    /// <summary>
    /// Removes the attributes of an object that was deleted.
    /// </summary>
    /// <param name="fileSystem">
    /// The file system the files are stored on.
    /// </param>
    /// <param name="unixPath">
    /// The host path of the object that was deleted.
    /// </param>
    /// <remarks>
    /// The attribute file is removed with the object.
    /// </remarks>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    public static void DeleteAttributes(IFileSystemBackend fileSystem, ISecurityContext caller, string unixPath)
    {
        fileSystem.DeleteObjectProperties(caller, unixPath);
    }

    /// <summary>
    /// Tells whether a directory entry is the file that keeps the property bag of another entry, and so is not an entry of the Acorn tree.
    /// </summary>
    /// <param name="name">
    /// The name of the directory entry.
    /// </param>
    /// <returns>
    /// True when the name ends in <c>.xat</c>, <c>.xat.bad</c> (a damaged .xat file that was moved aside) or <c>.xat.tmp</c> (the new content of a .xat file while it is written).
    /// </returns>
    /// <remarks>
    /// The side file is kept out of sight because an Acorn name cannot hold a dot (the dot is a directory
    /// separator in the Acorn world). The suffix <c>.xat</c> has a dot, so no Acorn name can be the name of a .xat file, and hiding it cannot hide an Acorn object.
    /// </remarks>
    public static bool IsStoreName(string name)
    {
        return XatSidecar.IsHiddenName(name);
    }

    // Returns the bag of the object, or null when it has none.
    private static IDictionary<string, object>? LoadBag(IFileSystemBackend fileSystem, ISecurityContext caller, string unixPath)
    {
        return fileSystem.GetObjectProperties(caller, unixPath);
    }

    private static void SetAttributeKeys(IDictionary<string, object> bag, uint load, uint exec, byte access)
    {
        bag[AcornProperties.Load] = load;
        bag[AcornProperties.Exec] = exec;
        bag[AcornProperties.Access] = (int)access;

        // A file that already has a rights word (set by another server or the management API) is
        // checked by that word, so the access byte goes into it too; its friend level and its common
        // and directory rights stay. A file without one is checked by the access byte itself.
        if (TryGetNumber(bag, FileRights.PropertyKey, out long word) && word >= 0 && word <= ushort.MaxValue)
            bag[FileRights.PropertyKey] = (int)new FileRights((ushort)word).WithAcornAccess(access).Word;
    }

    // The serializer returns a JSON number as int, long or double, so the value is read back as a long whatever the type.
    private static bool TryGetNumber(IDictionary<string, object> bag, string key, out long value)
    {
        value = 0;
        if (!bag.TryGetValue(key, out object? raw) || raw == null)
            return false;

        switch (raw)
        {
            case int i:
                value = i;
                return true;
            case long l:
                value = l;
                return true;
            case uint u:
                value = u;
                return true;
            case ulong ul when ul <= long.MaxValue:
                value = (long)ul;
                return true;
            case double d when d >= long.MinValue && d <= long.MaxValue:
                value = (long)d;
                return true;
            case string s:
                return long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
            default:
                return false;
        }
    }
}
