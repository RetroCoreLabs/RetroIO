//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using RetroIO.Protocols.Econet.Common;
using RetroIO.Protocols.Econet.FileServer.Configuration;
using RetroIO.Protocols.Econet.FileServer.Paths;
using RetroIO.Protocols.Econet.FileServer.Dispatch;
using RetroIO.Protocols.Econet.FileServer.Metadata;
using RetroIO.Protocols.Econet.FileServer.Users;
using RetroIO.Protocols.Econet.Protocol.FileServer;

namespace RetroIO.Protocols.Econet.FileServer.Commands;

/// <summary>
/// <c>*CDIR</c> — creates a directory under the current directory.
/// </summary>
/// <remarks>
/// <para><b>Previously missing from OSCLI.</b></para>
/// The CreateDir file-server operation (fsop 0x1B) already existed, but there was no <c>*CDIR</c>
/// command, so a client that sends the command as OSCLI text — which the reference server expects,
/// since it handles <c>*CDIR</c> in its own OSCLI dispatch and does the make-directory there — fell
/// through to the unknown-command reply and failed. This adds the command, doing the work directly
/// and returning success, matching the reference.
///
/// The directory is created relative to the session's current directory, as the reference does.
/// </remarks>
public sealed class CdirCommand : IOsCliCommand
{
    /// <summary>
    /// Gets the full command name in upper case: <c>CDIR</c>.
    /// </summary>
    public string Name => "CDIR";

    /// <summary>
    /// Gets the shortest accepted dot abbreviation, in characters: 2, so <c>*CD.</c> selects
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
    /// Creates a directory at the path named by the argument, resolved through the session's path
    /// resolver.
    /// </summary>
    /// <param name="call">
    /// Everything the command needs, including the already-split argument.
    /// </param>
    /// <returns>
    /// Success; 0xFE "Bad Command" when the name is empty or gives no host path; 0xFE "Already
    /// exists" when a file or directory is already there; or 0x5C "Insufficient space" when the
    /// maker's space is too small for the folder.
    /// </returns>
    public byte[] Execute(in OsCliCall call)
    {
        string dirname = AcornPath.StripQuotes(call.Argument);
        if (dirname.Length == 0)
            return FileServerReply.Error(FileServerErrors.BadCommand, FileServerErrors.BadCommandText);

        // Resolve the target through the path resolver so absolute forms work: "$.X" means the disc
        // root and ":disc.X" means another disc, NOT a literal directory called "$"/":disc" under the
        // CWD. A relative "FRED" still resolves under the current directory. The new directory does not
        // exist yet, so (as with *COPY's destination) TryResolve returns false but still fills in the
        // computed host path — which is exactly the path we create.
        call.Context.Paths.TryResolve(call.Session!, dirname, out string unixPath, out _, out _);
        if (string.IsNullOrEmpty(unixPath))
            return FileServerReply.Error(FileServerErrors.BadCommand, FileServerErrors.BadCommandText);

        if (call.Context.FileSystem.DirectoryExists(call.Session!.Caller, unixPath) || call.Context.FileSystem.FileExists(call.Session!.Caller, unixPath))
            return FileServerReply.Error(FileServerErrors.BadCommand, "Already exists");

        // The maker's space: *CDIR asks for 2 blocks (CDIR in Uade17A), MAKDIR takes them and FORMAT
        // keeps 512 bytes (see FolderSpace); 0x5C "Insufficient space" when they do not fit, and no
        // folder is made. The Pi Econet Bridge dialect counts no space.
        bool countSpace = call.Context.Configuration.Dialect == FileServerDialect.Level3;
        int folderSize = 0;
        if (countSpace && !FolderSpace.TryTakeForNewFolder(call.Context.Users, call.Session!.RetroUserId, FolderSpace.CdirBlocks, out folderSize))
            return FileServerReply.Error(FileServerErrors.InsufficientSpace, "Insufficient space");

        // The new folder's entry goes into its parent, which may have to grow (RETAIN and CHZSZE in
        // Uade0EA); when that fails MAKDIR frees the new folder's space (DELB) and no folder is made.
        if (countSpace)
        {
            byte roomError = FolderSpace.MakeRoomForEntry(call.Context, call.Session!.Caller, Handlers.PreserveFile.FolderOf(unixPath), call.Session!.RetroUserId);
            if (roomError != 0)
            {
                call.Context.Users.GiveBackSpace(call.Session!.RetroUserId, folderSize);
                return FileServerReply.Error(roomError, FolderSpace.ErrorText(roomError));
            }
        }

        // Owner or public by the path typed: from $ even the owner's own folder is public, and public may not create.
        try
        {
            call.Context.FileSystem.CreateDirectory(PathResolver.CallerFor(call.Session!, dirname), unixPath);
        }
        catch (Exception) when (countSpace)
        {
            // Not made: the space goes back before the error goes on (DRCRDR frees it when the new
            // folder cannot be loaded, DELB in Uade0EA).
            call.Context.Users.GiveBackSpace(call.Session!.RetroUserId, folderSize);
            throw;
        }

        // A new directory is owned by the user who made it, and is locked as Level 3 makes it (MAKDIR
        // in Uade0E stores TYPDIR+LOCKED; measured on 1.25 as access 30h).
        ObjectOwnership.SetOwnerOfNewFolder(call.Context, call.Session!, unixPath);
        if (countSpace)
            AcornAttributeStore.WriteFolderSize(call.Context.FileSystem, call.Session!.Caller, unixPath, folderSize);

        return FileServerReply.Success();
    }
}
