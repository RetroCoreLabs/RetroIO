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
using RetroIO.Protocols.Econet.FileServer.Users;
using RetroIO.Protocols.Econet.Protocol.FileServer;
using RetroIO.Storage.Core;

namespace RetroIO.Protocols.Econet.FileServer.Commands;

/// <summary>
/// <c>*COPY</c> — copies a file server-side.
/// </summary>
/// <remarks>
/// <para>
/// RetroSrv extension: Level 3 has no such command. It copies one file to a new name on the server.
/// The copy is charged to the copying user's free space, the same value as the user's Econet free
/// space in the admin tool. It behaves as the public Pi Econet Bridge user manual describes, so
/// users of that system find it familiar.
/// </para>
/// <para>
/// Copies a single source file to a destination, both resolved relative to the current directory.
/// Wildcard copies of many files are not supported. Copy is done through the filesystem backend, so it works on any backend (local or
/// blob), not just the local disk.
/// </para>
/// </remarks>
public sealed class CopyCommand : IOsCliCommand
{
    /// <summary>
    /// Gets the full command name in upper case: <c>COPY</c>.
    /// </summary>
    public string Name => "COPY";

    /// <summary>
    /// Gets the shortest accepted dot abbreviation, in characters: 2, so <c>*CO.</c> selects
    /// this command.
    /// </summary>
    public int MinimumAbbreviation => 2;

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
    /// Gets <see cref="CommandOrigin.Extension"/>: a RetroSrv extension, not in Level 3's command table.
    /// </summary>
    public CommandOrigin Origin => CommandOrigin.Extension;

    /// <summary>
    /// Copies one source file to a destination. The argument is the source name then the destination
    /// name, both resolved for the caller's session.
    /// </summary>
    /// <param name="call">
    /// Everything the command needs, including the already-split argument.
    /// </param>
    /// <returns>
    /// Success; 0xFE "Bad parameters" when fewer than two names are given; 0xD6 "Not found" when the
    /// source does not resolve or is not a file; 0xFE "Bad destination" when the destination gives no
    /// host path; or 0x5C "Insufficient space" when the copy does not fit in the user's space.
    /// </returns>
    public byte[] Execute(in OsCliCall call)
    {
        // Argument is "<source> <destination>".
        string[] parts = call.Argument.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2)
            return FileServerReply.Error(FileServerErrors.BadCommand, "Bad parameters");

        if (!call.Context.Paths.TryResolve(call.Session!, parts[0], out string sourcePath, out _, out _) ||
            !call.Context.FileSystem.FileExists(call.Session!.Caller, sourcePath))
        {
            return FileServerReply.Error(FileServerErrors.NotFound, "Not found");
        }

        // The destination usually does NOT exist yet, so TryResolve returns false for the common
        // case — but it still assigns the computed host path to its out-parameter. Accept that path
        // when it is non-empty; only a genuinely unresolvable destination (empty path) is an error.
        call.Context.Paths.TryResolve(call.Session!, parts[1], out string destPath, out _, out _);
        if (string.IsNullOrEmpty(destPath))
            return FileServerReply.Error(FileServerErrors.BadCommand, "Bad destination");

        byte[] data = ReadAll(call.Context, call.Session!.Caller, sourcePath);

        // Level 3 has no COPY; a client copies by loading and saving, and the save takes the length
        // from the user who saves (MPCRSP in Uade10). This copy is charged the same way to the user
        // who copies, whoever owns the source: 0x5C "Insufficient space" when it does not fit, checked
        // before a file copied over gives its length back, as for a save.
        if (!call.Context.Users.TryTakeSpace(call.Session!.RetroUserId, data.Length))
            return FileServerReply.Error(FileServerErrors.InsufficientSpace, "Insufficient space");

        // Written like a save: the data goes to a work file and only then takes the name (PRESERVE at
        // the end of SAVE, Uade16), so an old file of the name stays until the copy is complete. A
        // new name needs a free entry in its folder (RETAIN, CHZSZE); when that fails the copy's
        // space goes back (SAVE label 90). An old file's length goes back when it is replaced (OBJCLR).
        string workPath = Handlers.PreserveFile.WorkPathOf(destPath);
        WriteAll(call.Context, call.Session!.Caller, workPath, data);
        byte preserveError = Handlers.PreserveFile.Preserve(call.Context, call.Session!.Caller, workPath, destPath, call.Session!.RetroUserId);
        if (preserveError != 0)
        {
            call.Context.FileSystem.DeleteFile(call.Session!.Caller, workPath);
            call.Context.Users.GiveBackSpace(call.Session!.RetroUserId, data.Length);

            return FileServerReply.Error(preserveError, FolderSpace.ErrorText(preserveError));
        }

        // The copy is owned by the user who made it.
        ObjectOwnership.SetOwner(call.Context, call.Session!, destPath);
        return FileServerReply.Success();
    }

    private static byte[] ReadAll(FileServerContext context, ISecurityContext caller, string path)
    {
        using FileStream stream = context.FileSystem.OpenFile(caller, path, FileMode.Open, FileAccess.Read);
        using MemoryStream buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    private static void WriteAll(FileServerContext context, ISecurityContext caller, string path, byte[] data)
    {
        using FileStream stream = context.FileSystem.OpenFile(caller, path, FileMode.Create, FileAccess.Write);
        stream.Write(data, 0, data.Length);
    }
}
