//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using RetroIO.Protocols.Econet.FileServer.Configuration;
using RetroIO.Protocols.Econet.FileServer.Dispatch;
using RetroIO.Protocols.Econet.FileServer.Users;
using RetroIO.Protocols.Econet.Protocol.FileServer;

namespace RetroIO.Protocols.Econet.FileServer.Commands;

/// <summary>
/// <c>*PRIV</c> — a System user sets another user's privilege.
/// </summary>
/// <remarks>
/// Two dialects, chosen per server with <see cref="FileServerConfiguration.Dialect"/>.
/// <para>
/// Level 3, the default, as Acorn's Level 3 file server (STPRIV in Uade17A, ATSPRV in Uade0F of the
/// 1.33 source): the argument is <c>name</c> followed by one letter or nothing. <c>S</c> makes a
/// system user, <c>L</c> a low privilege user (may log in, but may not change the password or the
/// boot option: 0xBA "Insufficient privilege"), and no letter a normal user. Any other letter is
/// 0x8C "Bad privilege letter". An unknown user is 0xBC "User not known". Level 3 has no lock, so
/// this leaves the account lock as it is.
/// </para>
/// <para>
/// Pi Econet Bridge, as the *PRIV entry of that bridge's user manual (docs/README-v2.1): the
/// argument is <c>name letter</c>, and S and L may have a <c>+</c> (set) or <c>-</c> (clear) in
/// front. <c>S</c> or <c>+S</c> makes a system user; <c>U</c>, <c>-S</c> or <c>-L</c> a normal user;
/// <c>L</c> or <c>+L</c> a locked user, whose login is refused with 0xBB "Account locked". Each of
/// these also clears low privilege. The manual's other letters (D, N, C, R, H, V, A, B, O) are not
/// modelled and answer 0xFF "Unsupported privilege". No letter is 0xFE "Bad Command". RetroIO used
/// this dialect only, until 2026-11-30.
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
    /// Sets a named user's privilege from the argument, read in the server's dialect.
    /// </summary>
    /// <param name="call">
    /// Everything the command needs, including the already-split argument.
    /// </param>
    /// <returns>
    /// Success; 0xFE "Bad Command" for a badly formed argument; 0x8C "Bad privilege letter" (Level 3)
    /// or 0xFF "Unsupported privilege" (Pi Econet Bridge) for a letter the dialect does not take; or
    /// 0xBC "User not known" for an unknown user or when the user store refuses the change.
    /// </returns>
    public byte[] Execute(in OsCliCall call)
    {
        string[] tokens = call.Argument.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        bool isAdmin;
        bool isLowPrivilege;
        bool? isLocked;
        byte[]? error = call.Context.Configuration.Dialect == FileServerDialect.PiEconetBridge
            ? ReadPiLetter(tokens, out isAdmin, out isLowPrivilege, out isLocked)
            : ReadLevel3Letter(tokens, out isAdmin, out isLowPrivilege, out isLocked);
        if (error != null)
            return error;

        if (!call.Context.Users.TryGetProfileByUsername(tokens[0], out EconetUserProfile? profile) || profile == null)
            return FileServerReply.Error(FileServerErrors.UserNotKnown, "User not known");

        // The user was found a moment ago; a refused store means it has gone since.
        if (!call.Context.Users.TrySetPrivilege(profile.UserId, isAdmin, isLowPrivilege, isLocked))
            return FileServerReply.Error(FileServerErrors.UserNotKnown, "User not known");

        return FileServerReply.Success();
    }

    // Level 3 STPRIV reads one letter after the name: S, L or the end of the line (CR); anything
    // else is SPERRA 0x8C. After S or L the line must end (COMEND). Level 3 has no lock, so the lock
    // is left alone (null).
    private static byte[]? ReadLevel3Letter(string[] tokens, out bool isAdmin, out bool isLowPrivilege, out bool? isLocked)
    {
        isAdmin = false;
        isLowPrivilege = false;
        isLocked = null;
        if (tokens.Length < 1 || tokens.Length > 2)
            return FileServerReply.Error(FileServerErrors.BadCommand, FileServerErrors.BadCommandText);

        if (tokens.Length == 1)
            return null;

        string letter = tokens[1].ToUpperInvariant();
        if (letter == "S")
            isAdmin = true;
        else if (letter == "L")
            isLowPrivilege = true;
        else if (letter.Length > 1 && (letter[0] == 'S' || letter[0] == 'L'))
            return FileServerReply.Error(FileServerErrors.BadCommand, FileServerErrors.BadCommandText);
        else
            return FileServerReply.Error(FileServerErrors.BadPrivilegeLetter, "Bad privilege letter");

        return null;
    }

    // The Pi Econet Bridge letters (its user manual, the *PRIV entry). System, normal and locked
    // are one state each, so every letter sets all three flags: S/+S system; U, -S, -L normal;
    // L/+L locked. Low privilege is a Level 3 idea the bridge does not have, so it is cleared.
    private static byte[]? ReadPiLetter(string[] tokens, out bool isAdmin, out bool isLowPrivilege, out bool? isLocked)
    {
        isAdmin = false;
        isLowPrivilege = false;
        isLocked = false;
        if (tokens.Length != 2)
            return FileServerReply.Error(FileServerErrors.BadCommand, FileServerErrors.BadCommandText);

        string token = tokens[1].ToUpperInvariant();
        bool set = true;
        if (token[0] == '+' || token[0] == '-')
        {
            set = token[0] == '+';
            token = token.Substring(1);
        }

        if (token.Length != 1)
            return FileServerReply.Error(FileServerErrors.BadCommand, FileServerErrors.BadCommandText);

        char letter = token[0];
        bool signed = tokens[1][0] == '+' || tokens[1][0] == '-';
        if (letter == 'S')
            isAdmin = set;
        else if (letter == 'L')
            isLocked = set;
        else if (letter == 'U' && !signed)
            isLocked = false;
        else
            return FileServerReply.Error(FileServerErrors.Unsupported, "Unsupported privilege");

        return null;
    }
}
