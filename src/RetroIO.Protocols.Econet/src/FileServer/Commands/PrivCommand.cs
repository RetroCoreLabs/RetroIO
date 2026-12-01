//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using RetroIO.Protocols.Econet.FileServer.Dispatch;
using RetroIO.Protocols.Econet.FileServer.Users;
using RetroIO.Protocols.Econet.Protocol.FileServer;

namespace RetroIO.Protocols.Econet.FileServer.Commands;

/// <summary>
/// <c>*PRIV</c> — a System user sets another user's privilege.
/// </summary>
/// <remarks>
/// As Acorn's Level 3 file server (STPRIV in Uade17A, ATSPRV in Uade0F of the 1.33 source): the
/// argument is <c>name</c> followed by one letter or nothing. <c>S</c> makes a system user,
/// <c>L</c> a low privilege user (may log in, but may not change the password or the boot option:
/// 0xBA "Insufficient privilege"), and no letter a normal user. Any other letter is 0x8C "Bad
/// privilege letter". An unknown user is 0xBC "User not known". Level 3 has no lock, so this leaves
/// the account lock as it is; the lock is set in the admin tool (the user's EconetLocked setting).
/// <para>
/// RetroSrv extension on top of the Level 3 letters: <c>U</c> also makes a normal user, and S and L
/// may have a <c>+</c> (set) or <c>-</c> (clear) in front: <c>+S</c> is S, <c>+L</c> is L, and
/// <c>-S</c> or <c>-L</c> a normal user. These are the spellings the public Pi Econet Bridge user
/// manual gives, so users of that system find them familiar, but every letter keeps its Level 3
/// meaning: L is always low privilege, never a lock.
/// </para>
/// <para>
/// The new privilege takes effect at the user's next login.
/// </para>
/// </remarks>
public sealed class PrivCommand : IOsCliCommand
{
    /// <summary>
    /// Gets the full command name in upper case: <c>PRIV</c>.
    /// </summary>
    public string Name => "PRIV";

    /// <summary>
    /// Gets the shortest accepted dot abbreviation, in characters: 4, the whole name, so the
    /// command can only be typed in full.
    /// </summary>
    public int MinimumAbbreviation => 4;

    /// <summary>
    /// Gets <c>true</c>: the command needs a logged-in caller. The dispatcher answers an
    /// unauthenticated caller with "Who are you?" and never calls <see cref="Execute"/>, so
    /// <see cref="OsCliCall.Session"/> is non-null inside it.
    /// </summary>
    public bool RequiresLogin => true;

    /// <summary>
    /// Gets <c>true</c>: only a system user may run this command. The dispatcher answers everyone
    /// else with 0xBA "Insufficient privilege" (CHKPRV in Uade0FA).
    /// </summary>
    public bool RequiresSystem => true;

    /// <summary>
    /// Gets <see cref="CommandOrigin.Level3"/>: the command is in Level 3's command table (COMTAB).
    /// </summary>
    public CommandOrigin Origin => CommandOrigin.Level3;

    /// <summary>
    /// Sets a named user's privilege from the argument, read in the server's dialect.
    /// </summary>
    /// <param name="call">
    /// Everything the command needs, including the already-split argument.
    /// </param>
    /// <returns>
    /// Success; 0xFE "Bad Command" for a badly formed argument; 0x8C "Bad privilege letter" for a
    /// letter Level 3 and the extension do not take; or 0xBC "User not known" for an unknown user or
    /// when the user store refuses the change.
    /// </returns>
    public byte[] Execute(in OsCliCall call)
    {
        string[] tokens = call.Argument.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        byte[]? error = ReadLetter(tokens, out bool isAdmin, out bool isLowPrivilege);
        if (error != null)
            return error;

        if (!call.Context.Users.TryGetProfileByUsername(tokens[0], out EconetUserProfile? profile) || profile == null)
            return FileServerReply.Error(FileServerErrors.UserNotKnown, "User not known");

        // The user was found a moment ago; a refused store means it has gone since. Level 3 has no
        // lock, so the lock is left as it is (null).
        if (!call.Context.Users.TrySetPrivilege(profile.UserId, isAdmin, isLowPrivilege, null))
            return FileServerReply.Error(FileServerErrors.UserNotKnown, "User not known");

        return FileServerReply.Success();
    }

    // Level 3 STPRIV reads one letter after the name: S, L or the end of the line (CR); anything
    // else is SPERRA 0x8C. After S or L the line must end (COMEND), so "SX" is a bad command.
    // RetroSrv extension: U, +S, +L, -S and -L, each mapped onto a Level 3 meaning.
    private static byte[]? ReadLetter(string[] tokens, out bool isAdmin, out bool isLowPrivilege)
    {
        isAdmin = false;
        isLowPrivilege = false;
        if (tokens.Length < 1 || tokens.Length > 2)
            return FileServerReply.Error(FileServerErrors.BadCommand, FileServerErrors.BadCommandText);

        if (tokens.Length == 1)
            return null;

        string letter = tokens[1].ToUpperInvariant();
        switch (letter)
        {
            case "S":
            case "+S":
                isAdmin = true;
                return null;
            case "L":
            case "+L":
                isLowPrivilege = true;
                return null;
            case "U":
            case "-S":
            case "-L":
                return null;
        }

        if (letter.Length > 1 && (letter[0] == 'S' || letter[0] == 'L'))
            return FileServerReply.Error(FileServerErrors.BadCommand, FileServerErrors.BadCommandText);

        return FileServerReply.Error(FileServerErrors.BadPrivilegeLetter, "Bad privilege letter");
    }
}
