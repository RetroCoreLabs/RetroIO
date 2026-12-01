//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Text;
using RetroIO.Protocols.Econet.FileServer.Metadata;
using RetroIO.Protocols.Econet.FileServer.Sessions;
using RetroIO.Protocols.Econet.Protocol.FileServer;
using RetroIO.Server.Core.FileSystem;
using RetroIO.Storage.Core;

namespace RetroIO.Protocols.Econet.FileServer;

internal static class CatalogueEnumerator
{
    /// <summary>
    /// The most entries a Level 3 folder holds, 255 (MAXDIR in Uade02).
    /// </summary>
    public const int MostEntries = 255;

    // The .xat files that hold the property bags (owner and attributes) are not directory entries of the Acorn tree, so they are not counted or listed.
    public static int CountEntries(IFileSystemBackend fileSystem, ISecurityContext caller, string unixDirectory)
    {
        return ListSortedNames(fileSystem, caller, unixDirectory).Count;
    }

    public static List<string> ListSortedNames(IFileSystemBackend fileSystem, ISecurityContext caller, string unixDirectory)
    {
        List<string> names = new List<string>();
        using (IEnumerator<string> entries = fileSystem.EnumerateFileSystemEntries(caller, unixDirectory).GetEnumerator())
        {
            while (entries.MoveNext())
            {
                string name = fileSystem.GetFileName(entries.Current);

                // The .xat file that keeps a property bag, and a damaged one that was moved aside to .xat.bad, are not objects of the Acorn tree.
                // An Acorn name cannot hold a dot, so no Acorn name can be such a name
                // (see AcornAttributeStore.IsStoreName). A name like FILE,inf is an ordinary file and is listed.
                if (AcornAttributeStore.IsStoreName(name))
                    continue;

                // The work file of a save still coming in is not in the folder yet: Level 3 puts a saved
                // file in its folder only when all its data is in (PRESERVE in SAVE, Uade16).
                if (Handlers.PreserveFile.IsWorkName(name))
                    continue;

                names.Add(name);
            }
        }

        names.Sort(StringComparer.OrdinalIgnoreCase);

        // A Level 3 folder holds at most 255 entries (MAXDIR in Uade02 is the end of a folder of 255
        // entries). A folder made outside the Econet file server can hold more; Econet sees the first
        // 255 in sorted order and no others (decided by Ronny, 2026-12-01, BUGS.md).
        if (names.Count > MostEntries)
            names.RemoveRange(MostEntries, names.Count - MostEntries);

        return names;
    }

    /// <summary>
    /// DNFS catalogue dir name. When the normalised path
    /// has no components the tail is <c>$</c>; otherwise it is the LAST component
    /// of the path.
    /// </summary>
    /// <remarks>
    /// "$" means the DISC ROOT — nothing else. A directory below it reports its own leaf name,
    /// so the user's home <c>USER</c> reports as <c>"USER"</c> (it is <c>$.USER</c> in Acorn terms).
    ///
    /// This previously keyed off the user's HOME directory instead of the disc root, which was
    /// wrong: home printed as <c>$</c>, while the disc root — having no special case — fell through to
    /// the unix leaf and leaked the HOST folder name <c>0RetroFS</c> (an on-disk "disc index +
    /// disc name" convention) to the BBC as if it were an Acorn directory name. Seen live in BeebEm
    /// 2026-07-17 via <c>*DIR :RetroFS</c> then <c>*CAT</c>. It also meant two different directories
    /// both called themselves <c>$</c>. Changed on the user's instruction 2026-07-17.
    ///
    /// <paramref name="discRootUnix"/> is the unix path of the current disc's root directory
    /// (<c>DiscCatalog.GetDiscDirectoryPath(session.CurrentDisc)</c>).
    /// </remarks>
    public static void WriteCatalogueDirName10(Span<byte> destination, IFileSystemBackend fileSystem, FileServerSession session, string unixPath, string discRootUnix)
    {
        destination.Fill((byte)' ');

        // The path has no components: we are AT the disc root.
        if (IsDiscRootDirectory(unixPath, discRootUnix))
        {
            destination[0] = (byte)'$';
            return;
        }

        string tail = fileSystem.GetFileName(unixPath);
        if (string.IsNullOrEmpty(tail) || tail == "$")
        {
            destination[0] = (byte)'$';
            return;
        }

        byte[] ascii = Encoding.ASCII.GetBytes(Common.AcornPath.StoredToAcornName(tail));
        ascii.AsSpan(0, Math.Min(10, ascii.Length)).CopyTo(destination);
    }

    /// <summary>
    /// Reports whether a path is the root directory of the session's current disc.
    /// </summary>
    /// <param name="unixPath">
    /// The host path being named.
    /// </param>
    /// <param name="discRootUnix">
    /// The host path of the current disc's root directory.
    /// </param>
    /// <returns>
    /// True when the two name the same directory, which is the case of a path with
    /// no components, reported as <c>$</c>.
    /// </returns>
    public static bool IsDiscRootDirectory(string unixPath, string discRootUnix) =>
        string.Equals(unixPath.TrimEnd('/', '\\'), discRootUnix.TrimEnd('/', '\\'), StringComparison.OrdinalIgnoreCase);

    public static bool IsUserHomeDirectory(FileServerSession session, string unixPath) =>
        string.Equals(unixPath, session.HomeDirectoryUnix, StringComparison.OrdinalIgnoreCase);

    public static bool TryResolveCatalogueDirectory(
        FileServerContext context,
        FileServerSession session,
        string acornPath,
        byte relativeTo,
        out string unixPath)
    {
        string trimmed = acornPath.Trim();
        if (trimmed.Length == 0 || trimmed == ".")
        {
            unixPath = session.CurrentDirectoryUnix;
            return context.FileSystem.DirectoryExists(session.Caller, unixPath);
        }

        return context.Paths.TryResolve(session, acornPath, relativeTo, out unixPath, out _, out _)
            && context.FileSystem.DirectoryExists(session.Caller, unixPath);
    }

    public static void WriteEntry(
        IFileSystemBackend fileSystem,
        ISecurityContext caller,
        Span<byte> destination,
        string unixDirectory,
        string name,
        byte defaultPerm,
        Configuration.FileServerConfiguration configuration)
    {
        string fullPath = fileSystem.CombinePath(unixDirectory, name);
        bool isDirectory = fileSystem.IsDirectory(caller, fullPath);
        long length = 0;
        uint load = 0;
        uint exec = 0;
        byte perm = defaultPerm;

        // A folder shows its stored access; one with none, such as a folder made outside the Econet
        // file server, shows the configured folder access once an administrator has set it, else what
        // Level 3 stores for every folder (MAKDIR in Uade0E: TYPDIR+LOCKED,
        // measured on 1.25 as access 30h).
        if (isDirectory)
            perm = AcornAttributeStore.ReadFolderAccess(fileSystem, caller, fullPath, configuration);
        else
        {
            RetroIO.Server.Core.FileSystem.BackendFileInfo? info = fileSystem.GetFileInfo(caller, fullPath);
            length = info?.Length ?? 0;
            // The length is the size of the file (no length is stored), so only the attributes are taken here.
            if (!AcornAttributeStore.TryReadAttributes(fileSystem, caller, fullPath, out load, out exec, out _, out perm))
                perm = defaultPerm;
        }

        FileServerReply.WriteCatalogEntry(destination, Common.AcornPath.StoredToAcornName(name), isDirectory, length, perm);
        if (!isDirectory)
        {
            destination[10] = (byte)load;
            destination[11] = (byte)(load >> 8);
            destination[12] = (byte)(load >> 16);
            destination[13] = (byte)(load >> 24);
            destination[14] = (byte)exec;
            destination[15] = (byte)(exec >> 8);
            destination[16] = (byte)(exec >> 16);
            destination[17] = (byte)(exec >> 24);
        }
    }
}
