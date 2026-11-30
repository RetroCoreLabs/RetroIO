//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using RetroIO.Protocols.Econet.Common;
using RetroIO.Protocols.Econet.FileServer.Configuration;
using RetroIO.Protocols.Econet.FileServer.Dispatch;
using RetroIO.Protocols.Econet.FileServer.Metadata;
using RetroIO.Protocols.Econet.FileServer.Users;
using RetroIO.Protocols.Econet.Protocol.FileServer;

namespace RetroIO.Protocols.Econet.FileServer.Commands;

/// <summary>
/// <c>*SETHOME</c> — permanently sets a user's home (URD) directory (takes effect at their next login).
/// </summary>
/// <remarks>
/// Reference behaviour: this is a System-only command. It accepts <c>*SETHOME dir</c> (the System user's own home) or
/// <c>*SETHOME user dir</c> (another user's); an unknown user is <c>0xFF "No such
/// user"</c> and a missing directory token is <c>0xFF "Bad parameters"</c>. <c>%</c> clears the home
/// (reverting to the disc-layout default). A directory that does not resolve to an existing directory
/// is <c>0xD6 "Not found"</c>, or <c>0xBE "Not a directory"</c> for a file.
/// <para>
/// The System gate is enforced centrally by the dispatcher (<see cref="RequiresSystem"/>), so a
/// non-System caller gets <c>0xBD "Insufficient access"</c> — a deliberate divergence from
/// the reference behaviour, where the command is simply not recognised for a non-System user.
/// </para>
/// <para>
/// This is PERSIST-ONLY (writes <c>econet.home</c>, does not touch the live session); the new
/// home takes effect at the target user's next login. Divergence: RetroFS does not update the target's
/// home DISC here, so a cross-disc home set for another user relies on that user's existing home disc.
/// </para>
/// </remarks>
public sealed class SetHomeCommand : IOsCliCommand
{
    /// <summary>
    /// Gets the full command name in upper case: <c>SETHOME</c>.
    /// </summary>
    public string Name => "SETHOME";

    /// <summary>
    /// Gets the shortest accepted dot abbreviation, in characters: 4, so <c>*SETH.</c> selects
    /// this command.
    /// </summary>
    public int MinimumAbbreviation => 4;

    /// <summary>
    /// Gets <c>true</c>: the command needs a logged-in caller. The dispatcher answers an
    /// unauthenticated caller with "Who are you?" and never calls <see cref="Execute"/>, so
    /// <see cref="OsCliCall.Session"/> is non-null inside it.
    /// </summary>
    public bool RequiresLogin => true;

    /// <summary>
    /// Gets <c>true</c>: only a system-privileged user may run this command. The dispatcher answers
    /// everyone else with "Insufficient access".
    /// </summary>
    public bool RequiresSystem => true;

    /// <summary>
    /// Stores a user's home directory for their next login. The argument is <c>dir</c> for the caller
    /// or <c>user dir</c> for another user; <c>%</c> clears it.
    /// </summary>
    /// <remarks>
    /// The directory is resolved against the caller's home path and must be an existing directory. The
    /// live session is not changed. When the user store refuses the change (the user was removed after
    /// it was found) the reply is 0xFF "No such user".
    /// </remarks>
    /// <param name="call">
    /// Everything the command needs, including the already-split argument.
    /// </param>
    /// <returns>
    /// Success; the error reply from argument parsing; 0xD6 "Not found" or 0xBE "Not a directory" when the directory
    /// does not resolve to an existing directory; or 0xFF "No such user" when the user store refuses
    /// the change.
    /// </returns>
    public byte[] Execute(in OsCliCall call)
    {
        if (!SetDirectoryArguments.TryParse(
                call, systemOnlyTwoArg: false, rejectDiscInTwoArg: false,
                out Guid targetUserId, out string dir, out byte[]? error))
        {
            return error!;
        }

        // The home the user has now, read before it changes, so the home owner mark can be taken off it.
        EconetUserProfile? target = call.Context.Users.GetProfile(targetUserId);
        string? oldHomeUnix = FindStoredHome(call, target);

        // "%" clears the home — persist an empty value so the next login falls back to the default.
        if (dir == "%")
        {
            bool cleared = call.Context.Users.TrySetHome(targetUserId, string.Empty);
            if (cleared && oldHomeUnix != null)
                ObjectOwnership.SetHomeOwner(call.Context, call.Session!.Caller, oldHomeUnix, 0);

            return StoreReply(cleared);
        }

        // Validate the directory resolves for the acting session, exactly as *DIR does.
        string acorn = AcornDirectoryNavigation.Resolve(call.Session!.AcornHomePath, dir);
        // Level 3 has no *SETHOME; its numbers for a missing name and a file are DRERRC 0xD6 "Not
        // found" and DRERRD 0xBE "Not a directory" (Uade01, ERRTAB in Uade20A).
        // The Pi Econet Bridge dialect answers 0xA8 "Bad directory" for both, the number RetroIO sent
        // before 2026-11-30 when it followed that bridge's file server, which has this command.
        bool pi = call.Context.Configuration.Dialect == FileServerDialect.PiEconetBridge;
        if (!call.Context.Paths.TryResolve(call.Session!, acorn, out string unixPath, out _, out _))
            return pi ? FileServerReply.Error(FileServerErrors.BadDirectory, "Bad directory") : FileServerReply.Error(FileServerErrors.NotFound, "Not found");

        if (!call.Context.FileSystem.DirectoryExists(call.Session!.Caller, unixPath))
        {
            if (pi)
                return FileServerReply.Error(FileServerErrors.BadDirectory, "Bad directory");

            return call.Context.FileSystem.FileExists(call.Session!.Caller, unixPath)
                ? FileServerReply.Error(FileServerErrors.NotADirectory, "Not a directory")
                : FileServerReply.Error(FileServerErrors.NotFound, "Not found");
        }

        bool stored = call.Context.Users.TrySetHome(targetUserId, acorn);
        if (stored && target != null)
        {
            // The old home loses its home owner and the new home gets the user,
            // except a disc root ("Don't set it on root!"). This is done whatever the AcornHome flag says.
            if (oldHomeUnix != null)
                ObjectOwnership.SetHomeOwner(call.Context, call.Session!.Caller, oldHomeUnix, 0);

            if (!ObjectOwnership.IsDiscRoot(call.Context, unixPath))
                ObjectOwnership.SetHomeOwner(call.Context, call.Session!.Caller, unixPath, target.UserIndex);
        }

        return StoreReply(stored);
    }

    // Returns the host path of the home directory the user has stored with *SETHOME, or null when there is none
    // (the default home is not a stored home) or it no longer resolves to a directory.
    private static string? FindStoredHome(in OsCliCall call, EconetUserProfile? target)
    {
        if (target == null || string.IsNullOrWhiteSpace(target.Home) || target.Home == "$")
            return null;

        string oldAcorn = AcornDirectoryNavigation.Resolve(call.Session!.AcornHomePath, target.Home);
        if (call.Context.Paths.TryResolve(call.Session!, oldAcorn, out string oldUnix, out _, out _) &&
            call.Context.FileSystem.DirectoryExists(call.Session!.Caller, oldUnix))
        {
            return oldUnix;
        }

        return null;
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
