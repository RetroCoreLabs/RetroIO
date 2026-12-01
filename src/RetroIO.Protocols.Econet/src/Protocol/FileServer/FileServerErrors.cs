//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.IO;

namespace RetroIO.Protocols.Econet.Protocol.FileServer;

/// <summary>
/// Acorn file server error codes returned in the reply status byte.
/// </summary>
/// <remarks>
/// The numbers and the texts are those of Acorn's Level 3 file server, source 1.33: the numbers
/// from the return code list in Uade01, the texts from the error table ERRTAB in Uade20A. A number
/// that is not in ERRTAB is sent by Level 3 with the text "F.S. Error" and the number in hex
/// (EXTERR and ERRMSG in Uade20). Only <see cref="Unsupported"/> is not a Level 3 number.
/// </remarks>
public static class FileServerErrors
{
    /// <summary>
    /// Error 0xBF, "Who are you?": the station is not logged on (URERRA).
    /// </summary>
    public const byte WhoAreYou = 0xBF;

    /// <summary>
    /// The Level 3 text of <see cref="WhoAreYou"/>.
    /// </summary>
    public const string WhoAreYouText = "Who are you?";

    /// <summary>
    /// Error 0xBB, "Wrong password": the password does not match (ATERRC).
    /// </summary>
    public const byte WrongPassword = 0xBB;

    /// <summary>
    /// Error 0xBC, "User not known": the user name is not in the password file (ATERRB).
    /// </summary>
    public const byte UserNotKnown = 0xBC;

    /// <summary>
    /// Error 0xB8, "Too many users" (URERRB).
    /// </summary>
    public const byte TooManyUsers = 0xB8;

    /// <summary>
    /// Error 0xBD, "Insufficient access" (DRERRE).
    /// </summary>
    public const byte InsufficientAccess = 0xBD;

    /// <summary>
    /// Error 0xBA, "Insufficient privilege": the command needs a system user, or a low privilege
    /// user tried to change the password or the boot option (ATERRD).
    /// </summary>
    public const byte InsufficientPrivilege = 0xBA;

    /// <summary>
    /// Error 0xD6, "Not found" (DRERRC).
    /// </summary>
    public const byte NotFound = 0xD6;

    /// <summary>
    /// Error 0xBE, "Not a directory" (DRERRD). Replaces RetroIO's earlier 0xA8 "Bad directory",
    /// which is not a Level 3 number.
    /// </summary>
    public const byte NotADirectory = 0xBE;

    /// <summary>
    /// Error 0xA8, "Bad directory": the Pi Econet Bridge dialect's answer when *SETHOME names a
    /// folder that is missing or is a file. Not a Level 3 number.
    /// </summary>
    /// <remarks>
    /// RetroIO sent it for *SETHOME and *SETLIB until 2026-11-30, following the file server of the
    /// Pi Econet Bridge, which has those commands (Level 3 has neither). Its public manual does not
    /// list error numbers, so the number rests on RetroIO's earlier behaviour only.
    /// </remarks>
    public const byte BadDirectory = 0xA8;

    /// <summary>
    /// Error 0xA8, "Bad library": the same number as <see cref="BadDirectory"/>, sent by *SETLIB
    /// in the Pi Econet Bridge dialect.
    /// </summary>
    public const byte BadLibrary = 0xA8;

    /// <summary>
    /// Error 0xDE, "Channel": the handle is not open (RDERRB).
    /// </summary>
    public const byte BadChannel = 0xDE;

    /// <summary>
    /// The Level 3 text of <see cref="BadChannel"/>.
    /// </summary>
    public const string BadChannelText = "Channel";

    /// <summary>
    /// Error 0xC3, "Entry locked": the object is locked, so it may not be deleted, renamed or
    /// saved over (DRERRG).
    /// </summary>
    public const byte EntryLocked = 0xC3;

    /// <summary>
    /// Error 0xC0, "Too many open files": no handle is free (RDERRC).
    /// </summary>
    public const byte TooManyOpenFiles = 0xC0;

    /// <summary>
    /// Error 0xC2, "Already open" (RDERRH).
    /// </summary>
    public const byte AlreadyOpen = 0xC2;

    /// <summary>
    /// Error 0xCC, "Bad file name" (DRERRA).
    /// </summary>
    public const byte BadPath = 0xCC;

    /// <summary>
    /// Error 0xCF, "Bad attribute": an unknown letter in an access string (SAERRA).
    /// </summary>
    public const byte BadAttribute = 0xCF;

    /// <summary>
    /// Error 0xFE, "Bad Command" (WOTERR).
    /// </summary>
    public const byte BadCommand = 0xFE;

    /// <summary>
    /// The Level 3 text of <see cref="BadCommand"/>.
    /// </summary>
    public const string BadCommandText = "Bad Command";

    /// <summary>
    /// Error 0xDF, "EOF" (RDERRJ).
    /// </summary>
    public const byte Eof = 0xDF;

    /// <summary>
    /// Error 0xAF, "Types don't match" (DRERRK).
    /// </summary>
    public const byte TypesDontMatch = 0xAF;

    /// <summary>
    /// Error 0xB4, "Dir. not empty": a folder with entries in it may not be deleted (DRERRJ).
    /// </summary>
    public const byte DirNotEmpty = 0xB4;

    /// <summary>
    /// Error 0xB1, "Already a user": *NEWUSER for a name that exists (ATERRF).
    /// </summary>
    public const byte AlreadyAUser = 0xB1;

    /// <summary>
    /// Error 0xAC, "Bad user name": *NEWUSER for a name Level 3 does not allow (ATERRG).
    /// </summary>
    public const byte BadUserName = 0xAC;

    /// <summary>
    /// Error 0xB0, "Bad Rename": the new name exists, or the rename crosses discs (RNAMQQ).
    /// </summary>
    public const byte BadRename = 0xB0;

    /// <summary>
    /// Error 0xB5, "Is a directory": a load of a folder (LODERA).
    /// </summary>
    public const byte IsADirectory = 0xB5;

    /// <summary>
    /// Error 0xB7, "Outside file": the pointer of a file not open for update set past its end (RDERRL).
    /// </summary>
    public const byte OutsideFile = 0xB7;

    /// <summary>
    /// Error 0xC1, "File read only": a write to a file not open for update (RDERRN).
    /// </summary>
    public const byte FileReadOnly = 0xC1;

    /// <summary>
    /// Error 0xD4, "Write only": a read from a file not open for input (RDERRO). RetroIO never opens a
    /// file for writing only, so it never sends this.
    /// </summary>
    public const byte WriteOnly = 0xD4;

    /// <summary>
    /// Error 0xC6, "Disc full" (MPERRB).
    /// </summary>
    public const byte DiscFull = 0xC6;

    /// <summary>
    /// Error 0x5C, "Insufficient space": the user's free space is too small for the save (MPERRN).
    /// </summary>
    public const byte InsufficientSpace = 0x5C;

    /// <summary>
    /// Error 0x8C, "Bad privilege letter": *PRIV with a letter other than S or L (SPERRA).
    /// </summary>
    public const byte BadPrivilegeLetter = 0x8C;

    /// <summary>
    /// Error 0x85, an unknown function code (COERRA). Level 3 has no text for it in ERRTAB, so it
    /// is sent as "F.S. Error 85".
    /// </summary>
    public const byte InvalidFunction = 0x85;

    /// <summary>
    /// Error 0x41, a function 27 folder size of 0 or more than 26 blocks (DRERRP, MODDIR+1, "cdir too
    /// big", CDIRFN in Uade17A). Level 3 has no text for it in ERRTAB, so it is sent as "F.S. Error 41".
    /// </summary>
    public const byte CdirTooBig = 0x41;

    /// <summary>
    /// Error 0x6D, function 13 asked to set something other than the pointer (0) or the extent (1)
    /// (RDERRM, MODRND+&amp;0D, RDSTAR in Rman02). Level 3 has no text for it in ERRTAB, so it is sent as
    /// "F.S. Error 6D".
    /// </summary>
    public const byte BadSetArgs = 0x6D;

    /// <summary>
    /// Error 0xB3, "Dir. full": a folder that has to grow for a new entry is already as big as Level 3
    /// makes one (DRERRM, EXTER0-&amp;D, CHZSZE in Uade0EA).
    /// </summary>
    public const byte DirFull = 0xB3;

    /// <summary>
    /// Error 0xFF, unsupported. Not a Level 3 number: RetroIO uses it for its own calls it does not do.
    /// </summary>
    public const byte Unsupported = 0xFF;

    /// <summary>
    /// Tells whether an I/O error from the storage means the disc is full.
    /// </summary>
    /// <param name="exception">
    /// The error the storage threw.
    /// </param>
    /// <returns>
    /// True for the Windows codes ERROR_DISK_FULL (0x70) and ERROR_HANDLE_DISK_FULL (0x27), and for
    /// ENOSPC (28) on Linux and macOS. Only the Windows codes are covered by a test; the Linux and
    /// macOS number assumes .NET puts the system error number in the HResult there, which has not
    /// been checked on those systems.
    /// </returns>
    public static bool IsDiscFull(IOException exception)
    {
        int code = exception.HResult & 0xFFFF;
        return exception.HResult == unchecked((int)0x80070070)
            || exception.HResult == unchecked((int)0x80070027)
            || (!System.OperatingSystem.IsWindows() && code == 28);
    }
}
