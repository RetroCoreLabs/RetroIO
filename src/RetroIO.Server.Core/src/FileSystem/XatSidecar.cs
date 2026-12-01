//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Text;
using RetroIO.Storage.Ndfs.PropertyBags;
using RetroIO.Storage.Core;

namespace RetroIO.Server.Core.FileSystem;

/// <summary>
/// The .xat file: the declared fallback that keeps the property bag of an object when the host cannot store attributes on the object itself.
/// </summary>
/// <remarks>
/// <para>
/// This is the same mechanism NDFS uses. The file holds the JSON that <see cref="NdfsXatSerializer"/> writes and reads, and its name is made with
/// <see cref="NdfsXatSerializer.GetXatFileName(string, string)"/>. No new format is defined here.
/// </para>
/// <para>
/// The .xat file lies in the same directory as the object it describes. For the object <c>HELLO</c> it is <c>HELLO.xat</c>.
/// </para>
/// <para>
/// Why a listing may hide it: an Acorn name cannot hold a dot, since the dot is the directory separator in the Acorn world.
/// The suffix of a .xat file starts with a dot, so no Acorn name can be
/// the name of a .xat file. <see cref="IsXatName"/> is the test for that.
/// </para>
/// <para>
/// A .xat file that is empty or does not hold a property bag is damaged. <see cref="Read"/> then returns null, as if the object had no bag, and moves the
/// damaged file to its name followed by <c>.bad</c> (FOO.xat becomes FOO.xat.bad), so the next write makes a fresh .xat file. The .bad file is kept for
/// a person to look at. <see cref="IsDamagedXatName"/> is the test for that name.
/// </para>
/// </remarks>
public static class XatSidecar
{
    /// <summary>
    /// The suffix of a .xat file.
    /// </summary>
    public const string Extension = RetroIO.Storage.Core.FileSources.SideFile.Extension;

    /// <summary>
    /// The suffix that is added to the name of a damaged .xat file when it is moved aside.
    /// </summary>
    public const string DamagedSuffix = RetroIO.Storage.Core.FileSources.SideFile.DamagedSuffix;

    /// <summary>
    /// Tells whether a directory entry name is a .xat file.
    /// </summary>
    /// <param name="name">
    /// The name of the directory entry.
    /// </param>
    /// <returns>
    /// True when the name ends in <c>.xat</c>.
    /// </returns>
    public static bool IsXatName(string name)
    {
        return !string.IsNullOrEmpty(name) && name.EndsWith(Extension, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Tells whether a directory entry name is a damaged .xat file that was moved aside by <see cref="Read"/>.
    /// </summary>
    /// <param name="name">
    /// The name of the directory entry.
    /// </param>
    /// <returns>
    /// True when the name ends in <c>.xat.bad</c>.
    /// </returns>
    public static bool IsDamagedXatName(string name)
    {
        return RetroIO.Storage.Core.FileSources.SideFile.IsDamaged(name);
    }

    /// <summary>
    /// Tells whether a directory entry name is the new content of a .xat file while it is being written
    /// (FOO.xat.tmp), before <see cref="IFileSystemBackend.WriteWholeFile"/> renames it over FOO.xat.
    /// </summary>
    /// <param name="name">
    /// The name of the directory entry.
    /// </param>
    /// <returns>
    /// True when the name ends in <c>.xat.tmp</c>.
    /// </returns>
    public static bool IsTemporaryXatName(string name)
    {
        return RetroIO.Storage.Core.FileSources.SideFile.IsTemporary(name);
    }

    /// <summary>
    /// Tells whether a directory entry name is one of the metadata files a listing never shows: a .xat file,
    /// a damaged one moved aside (.xat.bad), or the new content of one still being written (.xat.tmp).
    /// </summary>
    /// <param name="name">
    /// The name of the directory entry.
    /// </param>
    /// <returns>
    /// True when the name ends in <c>.xat</c>, <c>.xat.bad</c> or <c>.xat.tmp</c>.
    /// </returns>
    public static bool IsHiddenName(string name)
    {
        return IsXatName(name) || IsDamagedXatName(name) || IsTemporaryXatName(name);
    }

    /// <summary>
    /// Gets the path of the .xat file of an object.
    /// </summary>
    /// <param name="objectPath">
    /// The path of the file or directory.
    /// </param>
    /// <returns>
    /// The path of the .xat file, in the same directory as the object.
    /// </returns>
    /// <remarks>
    /// The suffix is added to the whole name, the same rule as <see cref="NdfsXatSerializer.GetXatFileName(string, string)"/>, so a name with a dot
    /// never shares a .xat file with the name before the dot. (That method cut at the last dot until November 2026; this code never relied on it
    /// for a name with a dot.)
    /// </remarks>
    public static string GetXatPath(string objectPath)
    {
        string trimmed = objectPath.TrimEnd('/', '\\');
        int cut = trimmed.LastIndexOfAny(['/', '\\']);
        string directoryPart = cut < 0 ? string.Empty : trimmed.Substring(0, cut + 1);
        string name = trimmed.Substring(cut + 1);
        string xatName = RetroIO.Storage.Core.FileSources.SideFile.NameFor(name);
        return directoryPart + xatName;
    }

    /// <summary>
    /// Reads the property bag of an object from its .xat file.
    /// </summary>
    /// <param name="fileSystem">
    /// The backend the object is stored on.
    /// </param>
    /// <param name="objectPath">
    /// The path of the file or directory.
    /// </param>
    /// <returns>
    /// The property bag, or null when the object has no .xat file or its .xat file is damaged.
    /// </returns>
    /// <remarks>
    /// A .xat file that is empty or is not valid JSON for a property bag is moved to its name followed by <c>.bad</c>. An older .bad file of the same name is
    /// replaced. Only the damage is handled here: a failure to read the file or to move it is not caught and reaches the caller.
    /// </remarks>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    public static IDictionary<string, object>? Read(IFileSystemBackend fileSystem, ISecurityContext caller, string objectPath)
    {
        string xatPath = GetXatPath(objectPath);
        if (!fileSystem.FileExists(caller, xatPath))
            return null;

        byte[] buffer;
        using (FileStream stream = fileSystem.OpenFile(caller, xatPath, FileMode.Open, FileAccess.Read))
        {
            buffer = new byte[stream.Length];
            int total = 0;
            while (total < buffer.Length)
            {
                int read = stream.Read(buffer, total, buffer.Length - total);
                if (read <= 0)
                    break;

                total += read;
            }

            if (total < buffer.Length)
                Array.Resize(ref buffer, total);
        }

        string json = Encoding.UTF8.GetString(buffer);
        if (json.Length > 0)
        {
            try
            {
                return NdfsXatSerializer.DeserializeFromJson(json);
            }
            catch (System.Text.Json.JsonException)
            {
                // Damaged: handled below, the same way as an empty file.
            }
        }

        // The file is empty or does not hold a bag. It reads as no bag, and the damaged file is kept aside under a .bad name so that
        // it can be looked at and so that the next write makes a fresh .xat file.
        string badPath = xatPath + DamagedSuffix;
        if (fileSystem.FileExists(caller, badPath))
            fileSystem.DeleteFile(caller, badPath);

        fileSystem.MoveFile(caller, xatPath, badPath);
        return null;
    }

    /// <summary>
    /// Writes the property bag of an object to its .xat file. An empty bag removes the file.
    /// </summary>
    /// <remarks>
    /// The file is written with <see cref="IFileSystemBackend.WriteWholeFile"/>; on the local disk that is a
    /// temporary file in the same folder renamed over the old one.
    /// </remarks>
    /// <param name="fileSystem">
    /// The backend the object is stored on.
    /// </param>
    /// <param name="objectPath">
    /// The path of the file or directory.
    /// </param>
    /// <param name="propertyBag">
    /// The properties to store. They replace the properties that were stored.
    /// </param>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    public static void Write(IFileSystemBackend fileSystem, ISecurityContext caller, string objectPath, IDictionary<string, object> propertyBag)
    {
        if (propertyBag.Count == 0)
        {
            Delete(fileSystem, caller, objectPath);
            return;
        }

        string json = NdfsXatSerializer.SerializeToJson(propertyBag);
        byte[] bytes = new UTF8Encoding(false).GetBytes(json);

        // In one step where the backend can do it (a temporary file renamed over the old one), so that a
        // reader - this process, or another program sharing the folder such as the ndmonlib shells - never
        // finds the .xat file empty or half written. Before December 2026 this opened the file with
        // FileMode.Create and wrote it, which empties the file first.
        fileSystem.WriteWholeFile(caller, GetXatPath(objectPath), bytes);
    }

    /// <summary>
    /// Moves the .xat file of an object to the new name of the object, when it has one.
    /// </summary>
    /// <param name="fileSystem">
    /// The backend the object is stored on.
    /// </param>
    /// <param name="fromPath">
    /// The path the object had.
    /// </param>
    /// <param name="toPath">
    /// The path the object has now.
    /// </param>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    public static void Move(IFileSystemBackend fileSystem, ISecurityContext caller, string fromPath, string toPath)
    {
        string from = GetXatPath(fromPath);
        string to = GetXatPath(toPath);
        if (!fileSystem.FileExists(caller, from))
            return;

        if (fileSystem.FileExists(caller, to))
            fileSystem.DeleteFile(caller, to);

        fileSystem.MoveFile(caller, from, to);
    }

    /// <summary>
    /// Removes the .xat file of an object, when it has one.
    /// </summary>
    /// <param name="fileSystem">
    /// The backend the object is stored on.
    /// </param>
    /// <param name="objectPath">
    /// The path of the object that was deleted.
    /// </param>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    public static void Delete(IFileSystemBackend fileSystem, ISecurityContext caller, string objectPath)
    {
        string xatPath = GetXatPath(objectPath);
        if (fileSystem.FileExists(caller, xatPath))
            fileSystem.DeleteFile(caller, xatPath);
    }
}
