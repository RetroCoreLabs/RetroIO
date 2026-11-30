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
/// argument is <c>name</c> followed by one letter or nothing.
/// <para>
/// <c>S</c> makes a system user, <c>L</c> a low privilege user (may log in, but may not change the
/// password or the boot option: 0xBA "Insufficient privilege"), and no letter a normal user. Any
/// other letter is 0x8C "Bad privilege letter". An unknown user is 0xBC "User not known".
/// </para>
/// <para>
/// Until 2026-11-30 RetroIO's <c>*PRIV</c> had a <c>U</c> letter (normal), a <c>+</c>/<c>-</c> in
/// front of the letter, and <c>L</c> locked the account so that login was refused. Level 3 has none
/// of these, so they are gone; an account the old <c>L</c> locked is released by any <c>*PRIV</c>
/// of that user. The new privilege takes effect at the user's next login.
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
    /// Sets a named user's privilege from the argument <c>name</c> or <c>name letter</c>.
    /// </summary>
    /// <param name="call">
    /// Everything the command needs, including the already-split argument.
    /// </param>
    /// <returns>
    /// Success; 0xFE "Bad Command" when no name is given or more than one letter follows it;
    /// 0x8C "Bad privilege letter" for a letter other than S or L; or 0xBC "User not known" for an
    /// unknown user or when the user store refuses the change.
    /// </returns>
    public byte[] Execute(in OsCliCall call)
    {
        string[] tokens = call.Argument.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length < 1 || tokens.Length > 2)
            return FileServerReply.Error(FileServerErrors.BadCommand, FileServerErrors.BadCommandText);

        // STPRIV reads one letter after the name: S, L or the end of the line (CR); anything else
        // is SPERRA 0x8C. After S or L the line must end (COMEND).
        bool isAdmin = false;
        bool isLowPrivilege = false;
        if (tokens.Length == 2)
        {
            string letter = tokens[1].ToUpperInvariant();
            if (letter == "S")
                isAdmin = true;
            else if (letter == "L")
                isLowPrivilege = true;
            else if (letter.Length > 1 && (letter[0] == 'S' || letter[0] == 'L'))
                return FileServerReply.Error(FileServerErrors.BadCommand, FileServerErrors.BadCommandText);
            else
                return FileServerReply.Error(FileServerErrors.BadPrivilegeLetter, "Bad privilege letter");
        }

        if (!call.Context.Users.TryGetProfileByUsername(tokens[0], out EconetUserProfile? profile) || profile == null)
            return FileServerReply.Error(FileServerErrors.UserNotKnown, "User not known");

        // The user was found a moment ago; a refused store means it has gone since.
        if (!call.Context.Users.TrySetPrivilege(profile.UserId, isAdmin, isLowPrivilege))
            return FileServerReply.Error(FileServerErrors.UserNotKnown, "User not known");

        return FileServerReply.Success();
    }
}
