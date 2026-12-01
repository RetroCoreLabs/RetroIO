//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using RetroIO.Protocols.Econet.Common;
using RetroIO.Protocols.Econet.FileServer.Paths;
using RetroIO.Protocols.Econet.FileServer.Configuration;
using RetroIO.Protocols.Econet.FileServer.Dispatch;
using RetroIO.Protocols.Econet.Protocol.FileServer;

namespace RetroIO.Protocols.Econet.FileServer.Commands;

/// <summary>
/// <c>*DIR</c> (and <c>*DIR^</c>) — changes the current selected directory.
/// </summary>
/// <remarks>
/// Returns the directory-changed return code (0x07) with the CSD handle. Registered
/// twice: once as "DIR" (minimum 3), and once as "DIR^" (minimum 4), the parent shortcut, which
/// behaves as <c>*DIR ^</c>. The two names do not overlap, so their relative order is free.
/// </remarks>
public sealed class DirCommand : IOsCliCommand
{
    private readonly string _name;
    private readonly int _minimumAbbreviation;
    private readonly CommandOrigin _origin;
    private readonly string? _forcedArgument;

    /// <summary>
    /// Creates the command under one of its names.
    /// </summary>
    /// <param name="name">
    /// "DIR" or "DIR^".
    /// </param>
    /// <param name="minimumAbbreviation">
    /// 3 for "DIR", 4 for "DIR^".
    /// </param>
    /// <param name="forcedArgument">
    /// Null for "DIR" (use the typed argument); "^" for "DIR^", which always means the parent.
    /// </param>
    /// <param name="origin">
    /// Level 3 when this spelling is in Level 3's command table, otherwise Extension.
    /// </param>
    public DirCommand(string name, int minimumAbbreviation, string? forcedArgument, CommandOrigin origin = CommandOrigin.Level3)
    {
        _name = name;
        _minimumAbbreviation = minimumAbbreviation;
        _origin = origin;
        _forcedArgument = forcedArgument;
    }

    /// <summary>
    /// Gets the name given to the constructor: <c>DIR</c> or <c>DIR^</c>.
    /// </summary>
    public string Name => _name;

    /// <summary>
    /// Gets the minimum abbreviation given to the constructor: 3 for <c>DIR</c>, 4 for <c>DIR^</c>.
    /// </summary>
    public int MinimumAbbreviation => _minimumAbbreviation;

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
    /// Gets the origin given to the constructor: <see cref="CommandOrigin.Level3"/> for a spelling in
    /// Level 3's command table, <see cref="CommandOrigin.Extension"/> for a RetroSrv extension spelling.
    /// </summary>
    public CommandOrigin Origin => _origin;

    /// <summary>
    /// Changes the session's current directory. An empty or <c>.</c> argument selects the home
    /// directory; a forced argument given to the constructor (<c>^</c> for <c>DIR^</c>) replaces the typed one.
    /// </summary>
    /// <param name="call">
    /// Everything the command needs, including the already-split argument.
    /// </param>
    /// <returns>
    /// The directory-changed reply with the new current-directory handle, or "Not found" when the
    /// target is not an existing directory: 0xD6 by default, 0xFE for a client on the Classic1983 wire
    /// profile.
    /// </returns>
    public byte[] Execute(in OsCliCall call)
    {
        string argument = _forcedArgument ?? AcornPath.StripQuotes(call.Argument);

        // An empty (or ".") argument selects the user's home directory, matching the pre-refactor
        // behaviour.
        string newAcorn = string.IsNullOrEmpty(argument) || argument == "."
            ? call.Session!.AcornHomePath
            : AcornDirectoryNavigation.Resolve(call.Session!.AcornCwdPath, argument);

        if (!call.Context.Paths.TryResolve(call.Session!, newAcorn, out string unixPath, out _, out _) ||
            !call.Context.FileSystem.DirectoryExists(call.Session!.Caller, unixPath))
        {
            // Wire-format divergence (task 0.4): the later FS reports a failed *DIR as &D6 "Not found";
            // the original 1983 NFS ROM used &FE. Default (LaterFS) keeps the verified &D6 byte; a
            // client pinned to Classic1983 gets &FE. Message text is display-only and left unchanged.
            WireProfile profile = call.Context.WireProfiles.Resolve(
                call.Request.ClientNet, call.Request.ClientStation);
            byte notFoundCode = profile == WireProfile.Classic1983
                ? FileServerErrors.BadCommand
                : FileServerErrors.NotFound;
            return FileServerReply.Error(notFoundCode, "Not found");
        }

        // Through the home folder (no argument, or a path from & or relative to a directory that has it)
        // the user keeps owner standing in the new directory; from $ it is public only.
        call.Session!.CwdOwnerStanding = string.IsNullOrEmpty(argument) || argument == "."
            || PathResolver.HasOwnerStanding(call.Session!, argument, 0);
        call.Session!.AcornCwdPath = newAcorn;
        call.Session!.CurrentDirectoryUnix = unixPath;
        return FileServerReply.DirectoryChanged(AcornFileHandles.MulHandle(call.Session!.CwdHandle, call.Context.Configuration.ManyHandles));
    }
}
