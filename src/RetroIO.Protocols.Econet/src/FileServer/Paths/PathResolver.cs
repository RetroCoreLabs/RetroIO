//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using RetroIO.Protocols.Econet.Common;
using RetroIO.Protocols.Econet.FileServer.Discs;
using RetroIO.Protocols.Econet.FileServer.Sessions;
using RetroIO.Protocols.Econet.Protocol.FileServer;
using RetroIO.Server.Core.FileSystem;
using RetroIO.Storage.Core;

namespace RetroIO.Protocols.Econet.FileServer.Paths;

/// <summary>
/// Turns Acorn paths into host paths for a session, using its disc and its directory handles.
/// </summary>
public sealed class PathResolver
{
    private readonly IFileSystemBackend _fileSystem;
    private readonly DiscCatalog _discs;
    private readonly string _rootDirectory;

    /// <summary>
    /// Creates the resolver.
    /// </summary>
    /// <param name="fileSystem">
    /// The file system the discs are stored on.
    /// </param>
    /// <param name="discs">
    /// The disc catalogue.
    /// </param>
    /// <param name="rootDirectory">
    /// The root directory that holds the disc directories.
    /// </param>
    public PathResolver(IFileSystemBackend fileSystem, DiscCatalog discs, string rootDirectory)
    {
        _fileSystem = fileSystem;
        _discs = discs;
        _rootDirectory = rootDirectory;
    }

    /// <summary>
    /// Resolves an Acorn path relative to the current directory of the session.
    /// </summary>
    /// <param name="session">
    /// The session that supplies the disc and directories.
    /// </param>
    /// <param name="acornPath">
    /// The Acorn path.
    /// </param>
    /// <param name="unixPath">
    /// Receives the host path.
    /// </param>
    /// <param name="errorCode">
    /// Receives the file server error code. It is the not found code on failure.
    /// </param>
    /// <param name="errorMessage">
    /// Receives the error text. It is Not found on failure.
    /// </param>
    /// <returns>
    /// True when the path resolves to an existing file or directory.
    /// </returns>
    public bool TryResolve(FileServerSession session, string acornPath, out string unixPath, out byte errorCode, out string errorMessage)
    {
        return TryResolve(session, acornPath, session.CwdHandle, out unixPath, out errorCode, out errorMessage);
    }

    /// <summary>
    /// Resolves an Acorn path relative to the home, current or library directory of the session.
    /// </summary>
    /// <param name="session">
    /// The session that supplies the disc and directories.
    /// </param>
    /// <param name="acornPath">
    /// The Acorn path. A path that starts with a colon names a disc, and a path that starts with a dollar sign starts at the root of the current disc.
    /// </param>
    /// <param name="relativeTo">
    /// The directory handle the path is relative to. 1 selects the home directory, 3 the library, anything else the current directory, and 0 means the current directory handle of the session.
    /// </param>
    /// <param name="unixPath">
    /// Receives the host path.
    /// </param>
    /// <param name="errorCode">
    /// Receives the file server error code. It is the not found code on failure.
    /// </param>
    /// <param name="errorMessage">
    /// Receives the error text. It is Not found on failure.
    /// </param>
    /// <returns>
    /// True when the path resolves to an existing file or directory.
    /// </returns>
    public bool TryResolve(FileServerSession session, string acornPath, byte relativeTo, out string unixPath, out byte errorCode, out string errorMessage)
    {
        unixPath = string.Empty;
        errorCode = FileServerErrors.NotFound;
        errorMessage = "Not found";

        byte handle = relativeTo switch
        {
            0 => session.CwdHandle,
            _ => relativeTo,
        };

        string acornBase = handle switch
        {
            1 => session.AcornHomePath,
            3 => session.AcornLibPath,
            _ => session.AcornCwdPath,
        };

        string trimmed = acornPath.Trim();
        if (trimmed.StartsWith(':'))
        {
            // The disc name is checked BEFORE resolving: a bare ":" — or any
            // ":" without a 1-16 character disc name — is a "no disc" error and resolves to nothing.
            // Previously this branch threw the disc spec away and resolved the empty remainder against
            // the session's CURRENT disc, so ":" silently landed on the disc container directory,
            // escaping the user's root. See AcornPath.TryParseDiscPath.
            if (!AcornPath.TryParseDiscPath(trimmed, out string discName, out string rootedRemainder))
            {
                errorCode = FileServerErrors.NotFound;
                errorMessage = "Not found";
                return false;
            }

            // The disc name must name a disc we actually have.
            if (!_discs.TryFind(discName, out DiscEntry? namedDisc) || namedDisc == null)
            {
                errorCode = FileServerErrors.NotFound;
                errorMessage = "Not found";
                return false;
            }

            // Resolve under the NAMED disc, not the session's current disc.
            string namedDiscPath = _discs.GetDiscDirectoryPath(namedDisc.Index);
            string namedRelative = AcornPath.AcornFullToUnixRelative(rootedRemainder);
            unixPath = string.IsNullOrEmpty(namedRelative)
                ? namedDiscPath
                : _fileSystem.GetFullPath(_fileSystem.CombinePath(namedDiscPath, namedRelative));

            return IsServedAndThere(session.Caller, unixPath);
        }

        // "&" is the user's home folder and "@" the current folder, alone or followed by ".name"
        // (Level 3 file server 1.33 source: "&" gives the ufd, UMHUFD). Acorn's Level 3 1.25 listed
        // the home folder for an Examine of "&" and of "@" (measured under BeebEm, 2026-11-30), and
        // RetroIO's own client sends "&" for the root of a file source.
        if (trimmed.Length > 0 && (trimmed[0] == '&' || trimmed[0] == '@')
            && (trimmed.Length == 1 || trimmed[1] == '.'))
        {
            string named = trimmed[0] == '&' ? session.AcornHomePath : session.AcornCwdPath;
            string rest = trimmed.Length > 2 ? trimmed.Substring(2) : string.Empty;
            string fullNamed = AcornPath.CombineAcorn(named, rest);
            if (TryResolveUnixUnderDisc(session, AcornPath.AcornFullToUnixRelative(fullNamed), out unixPath))
                return true;

            errorCode = FileServerErrors.NotFound;
            errorMessage = "Not found";
            return false;
        }

        if (trimmed.StartsWith('$'))
        {
            string fullAcorn = AcornPath.CombineAcorn(GetDiscRootAcorn(session), trimmed);
            string relative = AcornPath.AcornFullToUnixRelative(fullAcorn);
            return TryResolveUnixUnderDisc(session, relative, out unixPath);
        }

        if (TryResolveExplicitDisc(session, acornPath, out string? discBasePath, out string discRelative))
        {
            unixPath = _fileSystem.GetFullPath(_fileSystem.CombinePath(discBasePath!, discRelative));
            return IsServedAndThere(session.Caller, unixPath);
        }

        string fullAcornPath = AcornPath.CombineAcorn(acornBase, trimmed);
        string unixRelative = AcornPath.AcornFullToUnixRelative(fullAcornPath);
        if (TryResolveUnixUnderDisc(session, unixRelative, out unixPath))
            return true;

        errorCode = FileServerErrors.NotFound;
        errorMessage = "Not found";
        return false;
    }

    /// <summary>
    /// Says whether a path, as the user typed it, keeps the user's owner standing. On an Acorn the
    /// owner of an object has owner access only when the object is reached through the user's home
    /// folder; a path that starts at <c>$</c> (or names a disc) gives public access only, even to the
    /// user's own folder (Acorn Econet Level 2/3 user guide, pages 24-26).
    /// </summary>
    /// <param name="session">
    /// The session of the user.
    /// </param>
    /// <param name="acornPath">
    /// The path as sent by the client, before it is joined to any directory.
    /// </param>
    /// <param name="relativeTo">
    /// The directory handle a relative path is taken from: 0 for the current directory, 1 the home
    /// folder, 3 the library, as in <see cref="TryResolve(FileServerSession, string, byte, out string, out byte, out string)"/>.
    /// </param>
    /// <returns>
    /// True for a path from the ampersand sign (the home folder) or relative to a directory that has owner
    /// standing; false for a path from <c>$</c> or a disc name.
    /// </returns>
    public static bool HasOwnerStanding(FileServerSession session, string acornPath, byte relativeTo)
    {
        ReadOnlySpan<char> path = acornPath.AsSpan().Trim();
        if (path.Length > 0)
        {
            char first = path[0];
            if (first == '$' || first == ':')
                return false;
            if (first == '&')
                return true;
            if (first == '%')
                return session.LibOwnerStanding;
        }

        byte handle = relativeTo == 0 ? session.CwdHandle : relativeTo;
        if (handle == 1)
            return true;
        if (handle == 3)
            return session.LibOwnerStanding;
        return session.CwdOwnerStanding;
    }

    /// <summary>
    /// The caller to pass to the storage for a call on a path: the session's own caller when the path
    /// keeps owner standing, its public-only twin when it does not (see <see cref="HasOwnerStanding"/>).
    /// Allocates nothing.
    /// </summary>
    /// <param name="session">
    /// The session of the user.
    /// </param>
    /// <param name="acornPath">
    /// The path as sent by the client.
    /// </param>
    /// <param name="relativeTo">
    /// The directory handle a relative path is taken from (0 for the current directory).
    /// </param>
    /// <returns>
    /// The caller for this call.
    /// </returns>
    public static ISecurityContext CallerFor(FileServerSession session, string acornPath, byte relativeTo)
    {
        return HasOwnerStanding(session, acornPath, relativeTo) ? session.Caller : session.PublicCaller;
    }

    /// <summary>
    /// The caller for a path relative to the current directory (see <see cref="CallerFor(FileServerSession, string, byte)"/>).
    /// </summary>
    /// <param name="session">
    /// The session of the user.
    /// </param>
    /// <param name="acornPath">
    /// The path as sent by the client.
    /// </param>
    /// <returns>
    /// The caller for this call.
    /// </returns>
    public static ISecurityContext CallerFor(FileServerSession session, string acornPath)
    {
        return CallerFor(session, acornPath, 0);
    }

    private bool TryResolveUnixUnderDisc(FileServerSession session, string relativeUnix, out string unixPath)
    {
        DiscEntry? disc = _discs.GetByIndex(session.CurrentDisc);
        string discPath = disc != null
            ? _fileSystem.CombinePath(_rootDirectory, disc.DirectoryName)
            : _rootDirectory;

        unixPath = string.IsNullOrEmpty(relativeUnix)
            ? discPath
            : _fileSystem.GetFullPath(_fileSystem.CombinePath(discPath, relativeUnix));

        return IsServedAndThere(session.Caller, unixPath);
    }

    /// <summary>
    /// Tells whether a resolved host path is inside the served root, after following any links,
    /// and is there. A path outside gets the same "Not found" as a path that is not there.
    /// </summary>
    /// <param name="unixPath">
    /// The resolved host path.
    /// </param>
    /// <returns>
    /// True when the path is inside the root and is a file or a directory.
    /// </returns>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    private bool IsServedAndThere(ISecurityContext caller, string unixPath)
    {
        if (!BackendPathContainment.IsInside(_fileSystem, _rootDirectory, unixPath))
        {
            return false;
        }

        return _fileSystem.DirectoryExists(caller, unixPath) || _fileSystem.FileExists(caller, unixPath);
    }

    private string GetDiscRootAcorn(FileServerSession session)
    {
        DiscEntry? disc = _discs.GetByIndex(session.CurrentDisc);
        string name = disc?.AcornName ?? "RetroSrv";
        return $":{name}.$";
    }

    private bool TryResolveExplicitDisc(FileServerSession session, string acornPath, out string? discBasePath, out string relativeUnix)
    {
        discBasePath = null;
        relativeUnix = string.Empty;
        string trimmed = acornPath.Trim();
        if (!trimmed.StartsWith(':'))
            return false;

        string withoutColon = trimmed.Substring(1);
        int dotIndex = withoutColon.IndexOf('.');
        if (dotIndex <= 0)
            return false;

        string discReference = withoutColon.Substring(0, dotIndex);
        if (!_discs.TryFind(discReference, out DiscEntry? disc) || disc == null)
            return false;

        discBasePath = _discs.GetDiscDirectoryPath(disc.Index);
        string remainder = withoutColon.Substring(dotIndex + 1);
        relativeUnix = AcornPath.AcornFullToUnixRelative("$." + remainder);
        return true;
    }
}
