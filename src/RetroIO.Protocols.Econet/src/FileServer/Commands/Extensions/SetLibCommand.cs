//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using RetroIO.Protocols.Econet.Common;
using RetroIO.Protocols.Econet.FileServer.Dispatch;
using RetroIO.Protocols.Econet.FileServer.Users;
using RetroIO.Protocols.Econet.Protocol.FileServer;

namespace RetroIO.Protocols.Econet.FileServer.Commands;

/// <summary>
/// <c>*SETLIB</c> — permanently sets a user's library directory (takes effect at their next login).
/// </summary>
/// <remarks>
/// <para>
/// RetroSrv extension: Level 3 has no such command. A user stores a library folder, used from the
/// next login. It changes the same stored value as the user's EconetLibrary setting in the admin
/// tool (econet.lib). It behaves as the public Pi Econet Bridge user manual describes, so users of
/// that system find it familiar.
/// </para>
/// <para>
/// Any logged-in user may set their OWN library with <c>*SETLIB dir</c>;
/// a System user may additionally set another user's with <c>*SETLIB user dir</c>. A
/// non-System user supplying a space (i.e. attempting the two-argument form) is rejected with
/// <c>0xFF "Bad parameters"</c>. In the System two-argument form the directory may not name a disc
/// (leading <c>:</c>) — <c>0xFF "Can't specify disc"</c>; an unknown user is <c>0xFF "No such user"</c>.
/// <c>%</c> clears the library (reverting to the disc-layout default). A directory that does not
/// resolve to an existing directory is <c>0xD6 "Not found"</c>, or <c>0xBE "Not a directory"</c> for a file.
/// </para>
/// <para>
/// This is PERSIST-ONLY: it writes the user's <c>econet.lib</c> record and does not touch the
/// caller's live session; the new library takes effect at the target user's next login, where the login
/// path resolves it (see <see cref="LoginCommand"/>).
/// </para>
/// <para>
/// RetroSrv does not enforce the "library must be on the user's home disc" rule beyond
/// what path resolution already gives; the single-disc case is unaffected.
/// </para>
/// </remarks>
public sealed class SetLibCommand : IOsCliCommand
{
    /// <summary>
    /// Gets the full command name in upper case: <c>SETLIB</c>.
    /// </summary>
    public string Name => "SETLIB";

    /// <summary>
    /// Gets the shortest accepted dot abbreviation, in characters: 4, so <c>*SETL.</c> selects
    /// this command.
    /// </summary>
    public int MinimumAbbreviation => 4;

    /// <summary>
    /// Gets <c>true</c>: the command needs a logged-in caller. The dispatcher answers an
    /// unauthenticated caller with "Who are you?" and never calls <see cref="Execute"/>, so
    /// <see cref="OsCliCall.Session"/> is non-null inside it.
    /// </summary>
    public bool RequiresLogin => true;

    // Self-service is allowed for any user; the two-argument "set another user" form is System-gated
    // inside Execute (so a non-admin still gets the "Bad parameters" answer, not "Insufficient
    // access").
    /// <summary>
    /// Gets <c>false</c>: any logged-in user may set their own library. The two-word form that sets
    /// another user's library is limited to system users inside <see cref="Execute"/>.
    /// </summary>
    public bool RequiresSystem => false;

    /// <summary>
    /// Gets <see cref="CommandOrigin.Extension"/>: a RetroSrv extension, not in Level 3's command table.
    /// </summary>
    public CommandOrigin Origin => CommandOrigin.Extension;

    /// <summary>
    /// Stores a user's library directory for their next login. The argument is <c>dir</c> for the
    /// caller or, for a system user only, <c>user dir</c> for another user; <c>%</c> clears it.
    /// </summary>
    /// <remarks>
    /// The directory is resolved against the caller's library path and must be an existing directory.
    /// The live session is not changed. When the user store refuses the change (the user was removed
    /// after it was found) the reply is 0xFF "No such user".
    /// </remarks>
    /// <param name="call">
    /// Everything the command needs, including the already-split argument.
    /// </param>
    /// <returns>
    /// Success; the error reply from argument parsing; 0xD6 "Not found" or 0xBE "Not a directory" when the directory does
    /// not resolve to an existing directory; or 0xFF "No such user" when the user store refuses the
    /// change.
    /// </returns>
    public byte[] Execute(in OsCliCall call)
    {
        if (!SetDirectoryArguments.TryParse(
                call, systemOnlyTwoArg: true, rejectDiscInTwoArg: true,
                out Guid targetUserId, out string dir, out byte[]? error))
        {
            return error!;
        }

        // "%" clears the library — persist an empty value so the next login falls back to the default.
        if (dir == "%")
        {
            return StoreReply(call.Context.Users.TrySetLib(targetUserId, string.Empty));
        }

        // Validate the directory resolves for the acting session, exactly as *LIB does.
        string acorn = AcornDirectoryNavigation.Resolve(call.Session!.AcornLibPath, dir);
        // Level 3 has no *SETLIB; its numbers for a missing name and a file are DRERRC 0xD6 "Not
        // found" and DRERRD 0xBE "Not a directory" (Uade01, ERRTAB in Uade20A).
        if (!call.Context.Paths.TryResolve(call.Session!, acorn, out string unixPath, out _, out _))
            return FileServerReply.Error(FileServerErrors.NotFound, "Not found");

        if (!call.Context.FileSystem.DirectoryExists(call.Session!.Caller, unixPath))
        {
            return call.Context.FileSystem.FileExists(call.Session!.Caller, unixPath)
                ? FileServerReply.Error(FileServerErrors.NotADirectory, "Not a directory")
                : FileServerReply.Error(FileServerErrors.NotFound, "Not found");
        }

        return StoreReply(call.Context.Users.TrySetLib(targetUserId, acorn));
    }

    // Success when the user store took the change, otherwise the same 0xFF "No such user" that
    // argument parsing gives for a user that cannot be found.
    private static byte[] StoreReply(bool stored)
    {
        return stored
            ? FileServerReply.Success()
            : FileServerReply.Error(FileServerErrors.Unsupported, "No such user");
    }
}
