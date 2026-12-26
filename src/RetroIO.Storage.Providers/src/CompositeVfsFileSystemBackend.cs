//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using RetroIO.Server.Core.FileSystem;
using RetroIO.Storage.Core;

namespace RetroIO.Storage.Providers;

/// <summary>
/// Presents several VFS-mounted discs to the Econet file server as one <see cref="IFileSystemBackend"/>.
/// </summary>
/// <remarks>
/// The Econet server uses a single backend for all discs, but each disc can live on a different VFS
/// mount (native / azureblob / ftp / sftp / tnfs). This façade routes each host path by its disc-
/// directory prefix (e.g. <c>/econet-root/0RetroFS/...</c>) to that disc's own single-mount
/// <see cref="FileSourceFileSystemBackend"/>, and synthesises the virtual disc-root listing (the mount set is
/// not a real directory in any one provider). This is the composition model chosen in the Phase 2
/// review: per-disc settings (transport, read-only, size cap, cache) stay encapsulated in each per-disc
/// backend, and the tested single-mount adapter is reused unchanged.
/// </remarks>
public sealed class CompositeVfsFileSystemBackend : IFileSystemBackend
{
    /// <summary>
    /// One disc: its on-root directory name (e.g. "0RetroFS") and the backend serving it.
    /// </summary>
    public sealed class DiscMount
    {
        /// <summary>
        /// Gets the directory name of the disc below the Econet root.
        /// </summary>
        public string DirName { get; }
        /// <summary>
        /// Gets the backend that serves the disc.
        /// </summary>
        public IFileSystemBackend Backend { get; }

        /// <summary>
        /// Creates a disc entry.
        /// </summary>
        /// <param name="dirName">
        /// The directory name of the disc below the Econet root.
        /// </param>
        /// <param name="backend">
        /// The backend that serves the disc.
        /// </param>
        /// <exception cref="System.ArgumentNullException">
        /// Thrown when <paramref name="dirName"/> or <paramref name="backend"/> is null.
        /// </exception>
        public DiscMount(string dirName, IFileSystemBackend backend)
        {
            DirName = dirName ?? throw new ArgumentNullException(nameof(dirName));
            Backend = backend ?? throw new ArgumentNullException(nameof(backend));
        }
    }

    private readonly string _root;      // the logical Econet root (e.g. "/econet-root")
    private readonly DiscMount[] _discs;

    /// <summary>
    /// Creates the composite over a logical root and its discs.
    /// </summary>
    public CompositeVfsFileSystemBackend(string econetRoot, DiscMount[] discs)
    {
        _root = (econetRoot ?? "/").Replace('\\', '/').TrimEnd('/');
        _discs = discs ?? Array.Empty<DiscMount>();
    }

    /// <summary>
    /// Checks whether a directory exists.
    /// </summary>
    /// <param name="path">
    /// The host-style path to check.
    /// </param>
    /// <returns>
    /// The answer of the disc backend when <paramref name="path"/> lies on a disc; otherwise
    /// <c>true</c> only for the virtual root (the Econet root, <c>/</c> or an empty path).
    /// </returns>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    public bool DirectoryExists(ISecurityContext caller, string path)
    {
        IFileSystemBackend? backend = Route(path);
        return backend != null ? backend.DirectoryExists(caller, path) : IsRoot(path);
    }

    /// <summary>
    /// Determines whether a path is a directory.
    /// </summary>
    /// <param name="path">
    /// The host-style path to check.
    /// </param>
    /// <returns>
    /// The answer of the disc backend when <paramref name="path"/> lies on a disc; otherwise
    /// <c>true</c> only for the virtual root (the Econet root, <c>/</c> or an empty path).
    /// </returns>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    public bool IsDirectory(ISecurityContext caller, string path)
    {
        IFileSystemBackend? backend = Route(path);
        return backend != null ? backend.IsDirectory(caller, path) : IsRoot(path);
    }

    /// <summary>
    /// Checks whether a file exists.
    /// </summary>
    /// <param name="path">
    /// The host-style path to check.
    /// </param>
    /// <returns>
    /// The answer of the disc backend when <paramref name="path"/> lies on a disc; otherwise
    /// <c>false</c>.
    /// </returns>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    public bool FileExists(ISecurityContext caller, string path)
    {
        IFileSystemBackend? backend = Route(path);
        return backend != null && backend.FileExists(caller, path);
    }

    /// <summary>
    /// Enumerates all entries in a directory.
    /// </summary>
    /// <param name="path">
    /// The host-style directory path.
    /// </param>
    /// <returns>
    /// The entries from the disc backend when <paramref name="path"/> lies on a disc; for the
    /// virtual root, one path per configured disc (the Econet root, a slash and the disc directory
    /// name); otherwise an empty sequence.
    /// </returns>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    public IEnumerable<string> EnumerateFileSystemEntries(ISecurityContext caller, string path)
    {
        IFileSystemBackend? backend = Route(path);
        if (backend != null)
            return backend.EnumerateFileSystemEntries(caller, path);

        if (IsRoot(path))
        {
            // The virtual root lists the configured disc directories.
            string[] result = new string[_discs.Length];
            for (int i = 0; i < _discs.Length; i++)
                result[i] = _root + "/" + _discs[i].DirName;
            return result;
        }

        return Array.Empty<string>();
    }

    /// <summary>
    /// Gets file information.
    /// </summary>
    /// <param name="path">
    /// The host-style path of the file.
    /// </param>
    /// <returns>
    /// The answer of the disc backend when <paramref name="path"/> lies on a disc; otherwise
    /// <c>null</c>.
    /// </returns>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    public BackendFileInfo? GetFileInfo(ISecurityContext caller, string path)
    {
        IFileSystemBackend? backend = Route(path);
        return backend?.GetFileInfo(caller, path);
    }

    /// <summary>
    /// Opens a file stream through the backend of the disc the path lies on.
    /// </summary>
    /// <remarks>
    /// Errors from the disc backend pass through to the caller.
    /// </remarks>
    /// <param name="path">
    /// The host-style path of the file.
    /// </param>
    /// <param name="mode">
    /// How to open or create the file.
    /// </param>
    /// <param name="access">
    /// The access wanted.
    /// </param>
    /// <returns>
    /// The stream returned by the disc backend.
    /// </returns>
    /// <exception cref="UnauthorizedAccessException">
    /// Thrown when <paramref name="path"/> does not lie on any configured disc.
    /// </exception>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    public FileStream OpenFile(ISecurityContext caller, string path, FileMode mode, FileAccess access)
    {
        IFileSystemBackend? backend = Route(path);
        if (backend == null)
            throw new UnauthorizedAccessException("Cannot open the disc-root level as a file.");
        return backend.OpenFile(caller, path, mode, access);
    }

    /// <summary>
    /// Replaces the whole content of a file through the backend of the disc the path lies on, so that
    /// backend's own way of doing it in one step is used.
    /// </summary>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    /// <param name="path">
    /// The host-style path of the file.
    /// </param>
    /// <param name="content">
    /// The new content of the file.
    /// </param>
    /// <exception cref="UnauthorizedAccessException">
    /// Thrown when <paramref name="path"/> does not lie on any configured disc.
    /// </exception>
    public void WriteWholeFile(ISecurityContext caller, string path, ReadOnlySpan<byte> content)
    {
        IFileSystemBackend? backend = Route(path);
        if (backend == null)
            throw new UnauthorizedAccessException("Cannot write the disc-root level as a file.");
        backend.WriteWholeFile(caller, path, content);
    }

    /// <summary>
    /// Creates a directory through the backend of the disc the path lies on.
    /// </summary>
    /// <remarks>
    /// Errors from the disc backend pass through to the caller.
    /// </remarks>
    /// <param name="path">
    /// The host-style directory path to create.
    /// </param>
    /// <exception cref="UnauthorizedAccessException">
    /// Thrown when <paramref name="path"/> does not lie on any configured disc.
    /// </exception>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    public void CreateDirectory(ISecurityContext caller, string path)
    {
        IFileSystemBackend? backend = Route(path);
        if (backend == null)
            throw new UnauthorizedAccessException("Cannot create a directory at the disc-root level.");
        backend.CreateDirectory(caller, path);
    }

    /// <summary>
    /// Deletes a file on the disc that <paramref name="path"/> belongs to.
    /// </summary>
    /// <param name="path">
    /// The path of the file to delete.
    /// </param>
    /// <exception cref="System.UnauthorizedAccessException">
    /// Thrown when <paramref name="path"/> is at the disc-root level and so belongs to no disc.
    /// </exception>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    public void DeleteFile(ISecurityContext caller, string path)
    {
        IFileSystemBackend? backend = Route(path);
        if (backend == null)
            throw new UnauthorizedAccessException("Cannot delete a file at the disc-root level.");
        backend.DeleteFile(caller, path);
    }

    /// <summary>
    /// Deletes a directory on the disc that <paramref name="path"/> belongs to.
    /// </summary>
    /// <param name="path">
    /// The path of the directory to delete.
    /// </param>
    /// <exception cref="System.UnauthorizedAccessException">
    /// Thrown when <paramref name="path"/> is a disc itself, or belongs to no disc. A disc cannot be deleted.
    /// </exception>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    public void DeleteDirectory(ISecurityContext caller, string path)
    {
        IFileSystemBackend? backend = Route(path);
        if (backend == null || IsDiscRoot(path))
            throw new UnauthorizedAccessException("Cannot delete a disc.");
        backend.DeleteDirectory(caller, path);
    }

    /// <summary>
    /// Moves or renames a file inside one disc.
    /// </summary>
    /// <param name="sourcePath">
    /// The path of the file or directory to move.
    /// </param>
    /// <param name="destinationPath">
    /// The new path.
    /// </param>
    /// <exception cref="NotSupportedException">
    /// Thrown when the source and the destination are on different discs.
    /// </exception>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    public void MoveFile(ISecurityContext caller, string sourcePath, string destinationPath)
    {
        RouteBoth(sourcePath, destinationPath).MoveFile(caller, sourcePath, destinationPath);
    }

    /// <summary>
    /// Moves or renames a directory inside one disc.
    /// </summary>
    /// <param name="sourcePath">
    /// The path of the file or directory to move.
    /// </param>
    /// <param name="destinationPath">
    /// The new path.
    /// </param>
    /// <exception cref="NotSupportedException">
    /// Thrown when the source and the destination are on different discs.
    /// </exception>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    public void MoveDirectory(ISecurityContext caller, string sourcePath, string destinationPath)
    {
        RouteBoth(sourcePath, destinationPath).MoveDirectory(caller, sourcePath, destinationPath);
    }

    // A move stays inside one disc: both paths must route to the same backend.
    private IFileSystemBackend RouteBoth(string sourcePath, string destinationPath)
    {
        IFileSystemBackend? source = Route(sourcePath);
        IFileSystemBackend? destination = Route(destinationPath);
        if (source == null || destination == null || IsDiscRoot(sourcePath) || IsDiscRoot(destinationPath))
            throw new UnauthorizedAccessException("Cannot move or rename at the disc-root level.");
        if (!ReferenceEquals(source, destination))
            throw new NotSupportedException("Cannot move between discs.");
        return source;
    }

    /// <summary>
    /// Gets the file name from a path.
    /// </summary>
    /// <remarks>
    /// Backslashes count as slashes and trailing slashes are ignored.
    /// </remarks>
    /// <param name="path">
    /// The path.
    /// </param>
    /// <returns>
    /// The part after the last slash, or the whole path when it has no slash.
    /// </returns>
    public string GetFileName(string path)
    {
        string p = path.Replace('\\', '/').TrimEnd('/');
        int slash = p.LastIndexOf('/');
        return slash < 0 ? p : p.Substring(slash + 1);
    }

    /// <summary>
    /// Gets the full path: backslashes become slashes, repeated slashes are merged, <c>.</c> parts are dropped,
    /// <c>..</c> parts are resolved and a trailing slash is removed.
    /// </summary>
    /// <param name="path">
    /// The path.
    /// </param>
    /// <returns>
    /// The resolved path. A rooted path stays rooted and a relative path stays relative.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="path"/> is null.
    /// </exception>
    /// <exception cref="UnauthorizedAccessException">
    /// Thrown when a <c>..</c> part climbs above the start of the path, or out of the Econet root.
    /// </exception>
    public string GetFullPath(string path) => HostPathResolver.Resolve(path, _root);

    /// <summary>
    /// Combines path segments with slashes.
    /// </summary>
    /// <remarks>
    /// Backslashes become slashes. Trailing slashes are removed from the first segment, slashes at
    /// both ends are removed from the others, and empty segments are skipped.
    /// </remarks>
    /// <param name="paths">
    /// The path segments.
    /// </param>
    /// <returns>
    /// The combined path, or an empty string when <paramref name="paths"/> is null or empty.
    /// </returns>
    public string CombinePath(params string[] paths)
    {
        if (paths == null || paths.Length == 0)
            return string.Empty;

        string combined = paths[0].Replace('\\', '/').TrimEnd('/');
        for (int i = 1; i < paths.Length; i++)
        {
            string segment = paths[i].Replace('\\', '/').Trim('/');
            if (segment.Length == 0)
                continue;
            combined = combined.Length == 0 ? segment : combined + "/" + segment;
        }
        return combined;
    }

    // ---- routing ---------------------------------------------------------------------------------

    // Returns the backend for the disc a path falls under, or null for the virtual root / unknown.
    // True when the path is the top folder of a disc itself, not something inside it.
    private bool IsDiscRoot(string path)
    {
        string p = (path ?? string.Empty).Replace('\\', '/').TrimEnd('/');
        for (int i = 0; i < _discs.Length; i++)
        {
            if (string.Equals(p, _root + "/" + _discs[i].DirName, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Gives the free and total space of the disc a path is on, as that disc's own storage reports it.
    /// </summary>
    /// <param name="path">
    /// A path on one of the discs.
    /// </param>
    /// <param name="freeBytes">
    /// The free space, in bytes.
    /// </param>
    /// <param name="totalBytes">
    /// The total space, in bytes.
    /// </param>
    /// <returns>
    /// True when the path is on a disc whose storage knows both.
    /// </returns>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    public bool TryGetSpace(ISecurityContext caller, string path, out long freeBytes, out long totalBytes)
    {
        IFileSystemBackend? backend = Route(path);
        if (backend == null)
        {
            freeBytes = 0;
            totalBytes = 0;
            return false;
        }

        return backend.TryGetSpace(caller, path, out freeBytes, out totalBytes);
    }

    /// <summary>
    /// Puts another storage behind one disc while the server runs, for a mounts.json volume whose storage
    /// was changed in the management tool. The disc keeps its name; every call made after this goes to the
    /// new storage. A call already running on the old storage finishes there.
    /// </summary>
    /// <param name="dirName">
    /// The directory name of the disc below the Econet root.
    /// </param>
    /// <param name="backend">
    /// The storage to serve the disc from now on.
    /// </param>
    /// <returns>
    /// The storage the disc was served from before, or null when there is no disc of that name.
    /// </returns>
    /// <exception cref="System.ArgumentNullException">
    /// Thrown when <paramref name="backend"/> is null.
    /// </exception>
    public IFileSystemBackend? ReplaceDisc(string dirName, IFileSystemBackend backend)
    {
        ArgumentNullException.ThrowIfNull(backend);
        for (int i = 0; i < _discs.Length; i++)
        {
            DiscMount current = System.Threading.Volatile.Read(ref _discs[i]);
            if (string.Equals(current.DirName, dirName, StringComparison.OrdinalIgnoreCase))
            {
                // One reference written at once: a call routed at the same moment sees the old disc or the new
                // one, never half of either.
                System.Threading.Volatile.Write(ref _discs[i], new DiscMount(current.DirName, backend));
                return current.Backend;
            }
        }

        return null;
    }

    private IFileSystemBackend? Route(string path)
    {
        string p = (path ?? string.Empty).Replace('\\', '/').TrimEnd('/');
        for (int i = 0; i < _discs.Length; i++)
        {
            string discRoot = _root + "/" + _discs[i].DirName;
            if (string.Equals(p, discRoot, StringComparison.OrdinalIgnoreCase) ||
                p.StartsWith(discRoot + "/", StringComparison.OrdinalIgnoreCase))
                return _discs[i].Backend;
        }
        return null;
    }

    private bool IsRoot(string path)
    {
        string p = (path ?? string.Empty).Replace('\\', '/').TrimEnd('/');
        return p.Length == 0 || p == "/" || string.Equals(p, _root, StringComparison.OrdinalIgnoreCase);
    }

    // ---- Property bags (the Acorn attributes of the Econet file server, and any other extended attribute) ----
    // This backend cannot store attributes on the object itself, because .NET has no portable extended attribute call.
    // So it declares that, and keeps each bag in the .xat file beside the object, the same fallback NDFS declares.

    /// <summary>
    /// Says that this backend has no native extended attributes, so property bags live in the .xat file.
    /// </summary>
    /// <returns>
    /// Capabilities with extended attributes switched off.
    /// </returns>
    public RetroIO.Storage.Core.FileSystemCapabilities GetAttributeCapabilities()
        => RetroIO.Storage.Core.FileSystemCapabilities.Basic;

    /// <inheritdoc/>
    /// <remarks>
    /// The composite's own side files lie on the disc the path is on, so that disc answers.
    /// </remarks>
    public bool CanHoldProperty(ISecurityContext caller, string path, string propertyKey)
    {
        IFileSystemBackend? backend = Route(path);
        return backend != null && backend.CanHoldProperty(caller, path, propertyKey);
    }

    /// <summary>
    /// Gets the property bag of a file or directory from its .xat file.
    /// </summary>
    /// <param name="path">
    /// The path of the object.
    /// </param>
    /// <returns>
    /// The property bag, or null when the object has none.
    /// </returns>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    public System.Collections.Generic.IDictionary<string, object>? GetObjectProperties(ISecurityContext caller, string path)
        => RetroIO.Server.Core.FileSystem.XatSidecar.Read(this, caller, path);

    /// <summary>
    /// Writes the property bag of a file or directory to its .xat file.
    /// </summary>
    /// <param name="path">
    /// The path of the object.
    /// </param>
    /// <param name="propertyBag">
    /// The properties to store. An empty bag removes the .xat file.
    /// </param>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    public void SetObjectProperties(ISecurityContext caller, string path, System.Collections.Generic.IDictionary<string, object> propertyBag)
        => RetroIO.Server.Core.FileSystem.XatSidecar.Write(this, caller, path, propertyBag);

    /// <summary>
    /// Moves the .xat file of an object to the new name of the object.
    /// </summary>
    /// <param name="fromPath">
    /// The path the object had.
    /// </param>
    /// <param name="toPath">
    /// The path the object has now.
    /// </param>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    public void MoveObjectProperties(ISecurityContext caller, string fromPath, string toPath)
        => RetroIO.Server.Core.FileSystem.XatSidecar.Move(this, caller, fromPath, toPath);

    /// <summary>
    /// Removes the .xat file of an object.
    /// </summary>
    /// <param name="path">
    /// The path the object had.
    /// </param>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    public void DeleteObjectProperties(ISecurityContext caller, string path)
        => RetroIO.Server.Core.FileSystem.XatSidecar.Delete(this, caller, path);
}
