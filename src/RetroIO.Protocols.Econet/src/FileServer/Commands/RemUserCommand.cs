//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using RetroIO.Protocols.Econet.FileServer.Dispatch;
using RetroIO.Protocols.Econet.Protocol.FileServer;

namespace RetroIO.Protocols.Econet.FileServer.Commands;

/// <summary>
/// <c>*REMUSER name</c> — a system user removes a user.
/// </summary>
/// <remarks>
/// As Acorn's Level 3 file server (REMUSE in Uade17A, ATDLUS in Uade0F of the 1.33 source), which
/// clears the password file entry and leaves the user's files alone. Here the user is removed from
/// RetroIO's shared user store, so it is gone for every protocol, not only Econet. A session the
/// user has open stays open until it logs off.
/// </remarks>
public sealed class RemUserCommand : IOsCliCommand
{
    /// <summary>
    /// Gets the full command name in upper case: <c>REMUSER</c>.
    /// </summary>
    public string Name => "REMUSER";

    /// <summary>
    /// Gets the shortest accepted dot abbreviation, in characters: 7, the whole name. Level 3's own
    /// shortest abbreviation has not been checked.
    /// </summary>
    public int MinimumAbbreviation => 7;

    /// <summary>
    /// Gets <c>true</c>: the command needs a logged-in caller.
    /// </summary>
    public bool RequiresLogin => true;

    /// <summary>
    /// Gets <c>true</c>: only a system user may run this command; everyone else gets 0xBA
    /// "Insufficient privilege" (ATOPWF and CHKPRV in Uade0F/Uade0FA).
    /// </summary>
    public bool RequiresSystem => true;

    /// <summary>
    /// Gets <see cref="CommandOrigin.Level3"/>: the command is in Level 3's command table (COMTAB).
    /// </summary>
    public CommandOrigin Origin => CommandOrigin.Level3;

    /// <summary>
    /// Removes the user named by the argument.
    /// </summary>
    /// <param name="call">
    /// Everything the command needs, including the already-split argument.
    /// </param>
    /// <returns>
    /// Success; 0xFE "Bad Command" with no name; or 0xBC "User not known".
    /// </returns>
    public byte[] Execute(in OsCliCall call)
    {
        string name = call.Argument.Trim();
        if (name.Length == 0 || name.IndexOf(' ') >= 0)
            return FileServerReply.Error(FileServerErrors.BadCommand, FileServerErrors.BadCommandText);

        return call.Context.Users.TryRemoveUser(name)
            ? FileServerReply.Success()
            : FileServerReply.Error(FileServerErrors.UserNotKnown, "User not known");
    }
}
