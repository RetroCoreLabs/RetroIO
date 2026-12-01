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
/// <c>*NEWUSER name</c> — a system user adds a user with an empty password.
/// </summary>
/// <remarks>
/// As Acorn's Level 3 file server (NEWUSE in Uade17A, ATNWUS in Uade0F of the 1.33 source). The
/// user goes into RetroIO's shared user store, may use Econet, and logs in with an empty password.
/// Level 3 makes no home folder for a new user, and neither does this command.
/// </remarks>
public sealed class NewUserCommand : IOsCliCommand
{
    /// <summary>
    /// Gets the full command name in upper case: <c>NEWUSER</c>.
    /// </summary>
    public string Name => "NEWUSER";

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
    /// "Insufficient privilege" (CHKPRV in Uade0FA).
    /// </summary>
    public bool RequiresSystem => true;

    /// <summary>
    /// Gets <see cref="CommandOrigin.Level3"/>: the command is in Level 3's command table (COMTAB).
    /// </summary>
    public CommandOrigin Origin => CommandOrigin.Level3;

    /// <summary>
    /// Adds the user named by the argument.
    /// </summary>
    /// <param name="call">
    /// Everything the command needs, including the already-split argument.
    /// </param>
    /// <returns>
    /// Success; 0xFE "Bad Command" with no name; 0xB1 "Already a user"; or 0xAC "Bad user name".
    /// </returns>
    public byte[] Execute(in OsCliCall call)
    {
        string name = call.Argument.Trim();
        if (name.Length == 0 || name.IndexOf(' ') >= 0)
            return FileServerReply.Error(FileServerErrors.BadCommand, FileServerErrors.BadCommandText);

        if (call.Context.Users.TryCreateUser(name, out byte errorCode))
            return FileServerReply.Success();

        return errorCode == FileServerErrors.AlreadyAUser
            ? FileServerReply.Error(FileServerErrors.AlreadyAUser, "Already a user")
            : FileServerReply.Error(FileServerErrors.BadUserName, "Bad user name");
    }
}
