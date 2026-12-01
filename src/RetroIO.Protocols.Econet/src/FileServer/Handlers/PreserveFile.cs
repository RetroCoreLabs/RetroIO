//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using RetroIO.Protocols.Econet.FileServer.Metadata;
using RetroIO.Protocols.Econet.FileServer.Users;
using RetroIO.Storage.Core;

namespace RetroIO.Protocols.Econet.FileServer.Handlers;

/// <summary>
/// Puts a file whose data is complete into its folder under its name, as Level 3 DIRMAN.PRESERVE
/// (RETAIN in Uade0EA) and OBJCLR (Uade20A) do at the end of a save (SAVE in Uade16).
/// </summary>
/// <remarks>
/// Until then the data is kept under a work name beside the file, the name plus
/// <see cref="WorkSuffix"/>. An Acorn name cannot hold a dot, so no Acorn name can be a work name, and
/// the catalogue does not list it (<see cref="IsWorkName"/>).
/// </remarks>
internal static class PreserveFile
{
    /// <summary>
    /// What is added to a file's name for the work file its data goes to before it is complete.
    /// </summary>
    public const string WorkSuffix = ".econet-save";

    /// <summary>
    /// Tells whether a name is a work file of a save in progress.
    /// </summary>
    /// <param name="name">
    /// The name of a host file, without its folder.
    /// </param>
    /// <returns>
    /// True for a work file.
    /// </returns>
    public static bool IsWorkName(string name)
    {
        return name.EndsWith(WorkSuffix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Gives the work path of a file.
    /// </summary>
    /// <param name="unixPath">
    /// The host path of the file.
    /// </param>
    /// <returns>
    /// The path its data is written to until it is complete.
    /// </returns>
    public static string WorkPathOf(string unixPath)
    {
        return unixPath + WorkSuffix;
    }

    /// <summary>
    /// Gives the access a saved file has once it is in its folder.
    /// </summary>
    /// <remarks>
    /// Level 3 RETAIN (Uade0EA): a name already in the folder keeps the access of its old entry
    /// ("BUT KEEP OLD ACCESS FIELD"), a new name gets the access the save stores (ACCDEF, 0Ch).
    /// DRPRES (Uade0C) returns that access in ARGG, and SAVE (Uade16, label 70) sends it in the
    /// final reply. Call this before <see cref="Preserve"/>, while the old file is still there.
    /// </remarks>
    /// <param name="context">
    /// The file server.
    /// </param>
    /// <param name="caller">
    /// Who is asking.
    /// </param>
    /// <param name="unixPath">
    /// The host path of the file.
    /// </param>
    /// <param name="newAccess">
    /// The access a new file gets.
    /// </param>
    /// <returns>
    /// The old file's stored access when the file is already there and has one; otherwise
    /// <paramref name="newAccess"/>.
    /// </returns>
    public static byte AccessAfterPreserve(FileServerContext context, ISecurityContext caller, string unixPath, byte newAccess)
    {
        if (!context.FileSystem.FileExists(caller, unixPath))
        {
            return newAccess;
        }

        if (!AcornAttributeStore.TryReadAttributes(context.FileSystem, caller, unixPath, out _, out _, out _, out byte oldAccess))
        {
            return newAccess;
        }

        return oldAccess;
    }

    /// <summary>
    /// Gives the folder an object is in.
    /// </summary>
    /// <param name="unixPath">
    /// The host path of the object.
    /// </param>
    /// <returns>
    /// The host path of its folder.
    /// </returns>
    public static string FolderOf(string unixPath)
    {
        int cut = unixPath.LastIndexOfAny(['/', '\\']);
        return cut > 0 ? unixPath.Substring(0, cut) : unixPath;
    }

    /// <summary>
    /// Moves a complete work file to its name. A new name needs a free entry in the folder, which
    /// RETAIN makes by growing a full folder (CHZSZE, see <see cref="FolderSpace.MakeRoomForEntry"/>).
    /// An old file of that name is replaced and OBJCLR gives its length back to the user of the call.
    /// </summary>
    /// <param name="context">
    /// The file server context.
    /// </param>
    /// <param name="caller">
    /// Who is asking.
    /// </param>
    /// <param name="workPath">
    /// The host path the data was written to.
    /// </param>
    /// <param name="unixPath">
    /// The host path of the file.
    /// </param>
    /// <param name="spaceUser">
    /// The user whose space is counted, or null when no space is counted.
    /// </param>
    /// <returns>
    /// 0 when done; otherwise the error of the folder's growth (0xB3 or 0x5C), and the work file and
    /// any old file are left as they are.
    /// </returns>
    public static byte Preserve(FileServerContext context, ISecurityContext caller, string workPath, string unixPath, Guid? spaceUser)
    {
        bool replacesOld = context.FileSystem.FileExists(caller, unixPath);
        long oldLength = 0;
        if (replacesOld)
        {
            oldLength = context.FileSystem.GetFileInfo(caller, unixPath)?.Length ?? 0;
        }
        else if (spaceUser != null)
        {
            byte error = FolderSpace.MakeRoomForEntry(context, caller, FolderOf(unixPath), spaceUser.Value);
            if (error != 0)
                return error;
        }

        if (replacesOld)
            context.FileSystem.DeleteFile(caller, unixPath);

        context.FileSystem.MoveFile(caller, workPath, unixPath);

        // OBJCLR frees the old object with the call's user info (SETUSE), so the saver gets it back.
        if (replacesOld && spaceUser != null)
            context.Users.GiveBackSpace(spaceUser.Value, oldLength);

        return 0;
    }
}
