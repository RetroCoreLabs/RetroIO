//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.IO;
using RetroIO.Protocols.Econet.FileServer.Dispatch;
using RetroIO.Protocols.Econet.FileServer.Metadata;
using RetroIO.Protocols.Econet.FileServer.Paths;
using RetroIO.Protocols.Econet.FileServer.Users;
using RetroIO.Protocols.Econet.Protocol.FileServer;
using RetroIO.Storage.Core;

namespace RetroIO.Protocols.Econet.FileServer.Commands;

/// <summary>
/// <c>*RENAME</c> — renames or moves a file or directory.
/// </summary>
public sealed class RenameCommand : IOsCliCommand
{
    /// <summary>
    /// Gets the full command name in upper case: <c>RENAME</c>.
    /// </summary>
    public string Name => "RENAME";

    /// <summary>
    /// Gets the shortest accepted dot abbreviation, in characters: 3, so <c>*REN.</c> selects
    /// this command.
    /// </summary>
    public int MinimumAbbreviation => 3;

    /// <summary>
    /// Gets <c>true</c>: the command needs a logged-in caller. The dispatcher answers an
    /// unauthenticated caller with "Who are you?" and never calls <see cref="Execute"/>, so
    /// <see cref="OsCliCall.Session"/> is non-null inside it.
    /// </summary>
    public bool RequiresLogin => true;

    /// <summary>
    /// Gets <c>false</c>: the command is not limited to system-privileged users.
    /// </summary>
    public bool RequiresSystem => false;

    /// <summary>
    /// Gets <see cref="CommandOrigin.Level3"/>: the command is in Level 3's command table (COMTAB).
    /// </summary>
    public CommandOrigin Origin => CommandOrigin.Level3;

    /// <summary>
    /// Renames or moves a file or directory. The argument is the old name then the new name, both
    /// resolved for the caller's session.
    /// </summary>
    /// <remarks>
    /// The move goes through the filesystem backend, so it works with any backend, not only the
    /// local disk.
    /// </remarks>
    /// <param name="call">
    /// Everything the command needs, including the already-split argument.
    /// </param>
    /// <returns>
    /// Success; 0xFE "Bad Command" when fewer than two names are given; 0xD6 "Not found" when
    /// the old name does not resolve or is neither a file nor a directory; or 0xB0 "Bad Rename"
    /// when the new name is already taken.
    /// </returns>
    public byte[] Execute(in OsCliCall call)
    {
        // Argument is "<from> <to>".
        string[] parts = call.Argument.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2)
            return FileServerReply.Error(FileServerErrors.BadCommand, FileServerErrors.BadCommandText);

        if (!call.Context.Paths.TryResolve(call.Session!, parts[0], out string fromPath, out _, out _))
            return FileServerReply.Error(FileServerErrors.NotFound, "Not found");

        // The new name does not exist yet, so (as with *CDIR) TryResolve returns false but still fills
        // in the computed host path, which is exactly the path to move to.
        call.Context.Paths.TryResolve(call.Session!, parts[1], out string toPath, out _, out _);
        if (string.IsNullOrEmpty(toPath))
            return FileServerReply.Error(FileServerErrors.NotFound, "Not found");

        // Owner standing only when both names are reached through the home folder; a name from $ makes
        // the move public, and public may not rename.
        ISecurityContext caller = PathResolver.HasOwnerStanding(call.Session!, parts[0], 0) && PathResolver.HasOwnerStanding(call.Session!, parts[1], 0)
            ? call.Session!.Caller
            : call.Session!.PublicCaller;

        // Level 3 RNAMLK (Uade18) checks both names: an old or new name that is locked is DRERRG 0xC3
        // "Entry locked", before the check that the new name does not exist.
        if (AcornAttributeStore.IsLocked(call.Context.FileSystem, call.Session!.Caller, fromPath) ||
            AcornAttributeStore.IsLocked(call.Context.FileSystem, call.Session!.Caller, toPath))
        {
            return FileServerReply.Error(FileServerErrors.EntryLocked, "Entry locked");
        }

        if (call.Context.FileSystem.FileExists(call.Session!.Caller, toPath) || call.Context.FileSystem.DirectoryExists(call.Session!.Caller, toPath))
        {
            // Level 3 RENAME (Uade18): when the two names differ the new one must NOT exist, or the
            // answer is RNAMQQ 0xB0 "Bad Rename".
            return FileServerReply.Error(FileServerErrors.BadRename, "Bad Rename");
        }

        // RENAME (Uade18) preserves the new name first ("3) Preserve name B with details of A") and only
        // then takes the old entry out, so the new name needs a free entry in its folder, even when
        // both names are in the same folder. A full folder grows (RETAIN and CHZSZE in Uade0EA),
        // charged to the user of the call; when it cannot, nothing is moved.
        bool known = call.Context.FileSystem.FileExists(caller, fromPath) || call.Context.FileSystem.DirectoryExists(caller, fromPath);
        if (known)
        {
            byte roomError = FolderSpace.MakeRoomForEntry(call.Context, call.Session!.Caller, Handlers.PreserveFile.FolderOf(toPath), call.Session!.RetroUserId);
            if (roomError != 0)
                return FileServerReply.Error(roomError, FolderSpace.ErrorText(roomError));
        }

        // Through the backend: the paths belong to it and need not be paths on the host disk.
        if (call.Context.FileSystem.FileExists(caller, fromPath))
            call.Context.FileSystem.MoveFile(caller, fromPath, toPath);
        else if (call.Context.FileSystem.DirectoryExists(caller, fromPath))
            call.Context.FileSystem.MoveDirectory(caller, fromPath, toPath);
        else
            return FileServerReply.Error(FileServerErrors.NotFound, "Not found");

        // The attribute file (here the property bag with the owner and the other Acorn attributes) is renamed with the object.
        AcornAttributeStore.MoveAttributes(call.Context.FileSystem, caller, fromPath, toPath);

        return FileServerReply.Success();
    }
}
