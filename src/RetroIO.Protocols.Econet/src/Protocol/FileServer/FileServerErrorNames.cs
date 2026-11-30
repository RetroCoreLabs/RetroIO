//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

namespace RetroIO.Protocols.Econet.Protocol.FileServer;

/// <summary>
/// Human-readable names for Acorn file server error status bytes.
/// </summary>
public static class FileServerErrorNames
{
    /// <summary>
    /// Gets the display name of an error code.
    /// </summary>
    /// <param name="errorCode">
    /// The error code.
    /// </param>
    /// <returns>
    /// The name, OK for 0, or the code in hex for an unknown code.
    /// </returns>
    public static string GetName(byte errorCode) => errorCode switch
    {
        FileServerErrors.WhoAreYou => "Not logged in",
        FileServerErrors.WrongPassword => "Wrong password",
        FileServerErrors.UserNotKnown => "User not known",
        FileServerErrors.TooManyUsers => "Too many users",
        FileServerErrors.InsufficientAccess => "Insufficient access",
        FileServerErrors.InsufficientPrivilege => "Insufficient privilege",
        FileServerErrors.NotFound => "Not found",
        FileServerErrors.NotADirectory => "Not a directory",
        FileServerErrors.BadDirectory => "Bad directory",
        FileServerErrors.BadChannel => "Bad channel",
        FileServerErrors.EntryLocked => "Entry locked",
        FileServerErrors.TooManyOpenFiles => "Too many open files",
        FileServerErrors.AlreadyOpen => "Already open",
        FileServerErrors.BadPath => "Bad path",
        FileServerErrors.BadAttribute => "Bad attribute",
        FileServerErrors.BadCommand => "Bad Command",
        FileServerErrors.Eof => "End of file",
        FileServerErrors.TypesDontMatch => "Types do not match",
        FileServerErrors.DirNotEmpty => "Dir. not empty",
        FileServerErrors.AlreadyAUser => "Already a user",
        FileServerErrors.BadUserName => "Bad user name",
        FileServerErrors.BadRename => "Bad Rename",
        FileServerErrors.IsADirectory => "Is a directory",
        FileServerErrors.OutsideFile => "Outside file",
        FileServerErrors.FileReadOnly => "File read only",
        FileServerErrors.WriteOnly => "Write only",
        FileServerErrors.DiscFull => "Disc full",
        FileServerErrors.InsufficientSpace => "Insufficient space",
        FileServerErrors.BadPrivilegeLetter => "Bad privilege letter",
        FileServerErrors.InvalidFunction => "Invalid function code",
        FileServerErrors.Unsupported => "Unsupported",
        0x00 => "OK",
        _ => $"Error 0x{errorCode:X2}",
    };

    /// <summary>
    /// Display form for activity log: prefers server message, falls back to error name.
    /// </summary>
    public static string GetDisplay(byte errorCode, string? serverMessage)
    {
        string name = GetName(errorCode);
        if (!string.IsNullOrWhiteSpace(serverMessage))
        {
            if (serverMessage.Equals(name, StringComparison.OrdinalIgnoreCase))
                return name;

            return $"{name}: {serverMessage}";
        }

        return name;
    }
}
