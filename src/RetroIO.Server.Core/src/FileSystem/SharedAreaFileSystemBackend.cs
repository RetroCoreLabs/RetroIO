//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using RetroIO.Storage.Core;

namespace RetroIO.Server.Core.FileSystem;

/// <summary>
/// Shows each user their own shared folder, <c>users/USER/shared</c> of the storage layout, as one more
/// folder at the top of the root, under a fixed name (Econet: <c>$.SHARED</c>). Every call for that name,
/// or for anything below it, goes to the calling user's own shared folder; every other call goes through
/// unchanged. Decided by Ronny, 2026-12-01.
/// </summary>
/// <remarks>
/// <para>
/// The name is per caller: two users who open <c>SHARED</c> reach two different folders. A caller with no
/// user name (the server's own work, an anonymous client) has no shared folder: the name is not listed for
/// it and its calls go through unchanged.
/// </para>
/// <para>
/// The calling user's shared folder is made the first time the name is used, as the server itself, as each
/// area of the layout is made at first use. A real folder of the same name at the top of the root is hidden
/// for every named user.
/// </para>
/// <para>
/// This sits in front of the rights check, so the rights check sees the real path and judges it as any
/// other file in the user's folder.
/// </para>
/// </remarks>
public sealed class SharedAreaFileSystemBackend : IFileSystemBackend
{
    private readonly IFileSystemBackend _inner;
    private readonly string _root;
    private readonly string _rootKey;
    private readonly string _name;
    private readonly string _area;

    /// <summary>
    /// Creates the view.
    /// </summary>
    /// <param name="inner">
    /// The storage behind it.
    /// </param>
    /// <param name="root">
    /// The storage's one root, in the storage's own form.
    /// </param>
    /// <param name="name">
    /// The name the shared folder is shown under at the top of the root, for example SHARED.
    /// </param>
    /// <param name="area">
    /// The user's area it shows, for example shared (see <see cref="StorageLayout.SharedArea"/>).
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="inner"/> is null.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="root"/>, <paramref name="name"/> or <paramref name="area"/> is empty.
    /// </exception>
    public SharedAreaFileSystemBackend(IFileSystemBackend inner, string root, string name, string area)
    {
        ArgumentNullException.ThrowIfNull(inner);
        if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(area))
        {
            throw new ArgumentException("The root, the name and the area are required.");
        }

        _inner = inner;
        _root = root;
        _rootKey = Key(root);
        _name = name;
        _area = area;
    }

    /// <summary>
    /// The storage behind the view.
    /// </summary>
    public IFileSystemBackend Inner => _inner;

    /// <inheritdoc/>
    public bool DirectoryExists(ISecurityContext caller, string path) => _inner.DirectoryExists(caller, Map(caller, path));

    /// <inheritdoc/>
    public void CreateDirectory(ISecurityContext caller, string path) => _inner.CreateDirectory(caller, Map(caller, path));

    /// <inheritdoc/>
    public void DeleteFile(ISecurityContext caller, string path) => _inner.DeleteFile(caller, Map(caller, path));

    /// <inheritdoc/>
    public void DeleteDirectory(ISecurityContext caller, string path) => _inner.DeleteDirectory(caller, Map(caller, path));

    /// <inheritdoc/>
    public void MoveFile(ISecurityContext caller, string sourcePath, string destinationPath) =>
        _inner.MoveFile(caller, Map(caller, sourcePath), Map(caller, destinationPath));

    /// <inheritdoc/>
    public void MoveDirectory(ISecurityContext caller, string sourcePath, string destinationPath) =>
        _inner.MoveDirectory(caller, Map(caller, sourcePath), Map(caller, destinationPath));

    /// <inheritdoc/>
    public bool FileExists(ISecurityContext caller, string path) => _inner.FileExists(caller, Map(caller, path));

    /// <inheritdoc/>
    public IEnumerable<string> EnumerateFileSystemEntries(ISecurityContext caller, string path)
    {
        string? user = UserOf(caller);
        string mapped = Map(caller, path);
        List<string> entries = new List<string>();
        bool atRoot = user != null && string.Equals(Key(path), _rootKey, StringComparison.OrdinalIgnoreCase);
        string? shown = null;
        if (mapped != path)
        {
            // Inside the shared folder: the entries come back under the real path and are given back
            // under the name the caller used.
            shown = path.TrimEnd('/', '\\');
        }

        string mappedTrimmed = mapped.TrimEnd('/', '\\');
        using (IEnumerator<string> e = _inner.EnumerateFileSystemEntries(caller, mapped).GetEnumerator())
        {
            while (e.MoveNext())
            {
                string entry = e.Current;
                if (atRoot && string.Equals(_inner.GetFileName(entry), _name, StringComparison.OrdinalIgnoreCase))
                {
                    // A real folder of the same name is hidden: the name is the user's shared folder.
                    continue;
                }

                if (shown != null && entry.StartsWith(mappedTrimmed, StringComparison.OrdinalIgnoreCase))
                {
                    entry = shown + entry.Substring(mappedTrimmed.Length);
                }

                entries.Add(entry);
            }
        }

        if (atRoot)
        {
            entries.Add(_inner.CombinePath(_root, _name));
        }

        return entries;
    }

    /// <inheritdoc/>
    public string GetFileName(string path) => _inner.GetFileName(path);

    /// <inheritdoc/>
    public bool IsDirectory(ISecurityContext caller, string path) => _inner.IsDirectory(caller, Map(caller, path));

    /// <inheritdoc/>
    public BackendFileInfo? GetFileInfo(ISecurityContext caller, string path) => _inner.GetFileInfo(caller, Map(caller, path));

    /// <inheritdoc/>
    public FileStream OpenFile(ISecurityContext caller, string path, FileMode mode, FileAccess access) =>
        _inner.OpenFile(caller, Map(caller, path), mode, access);

    /// <inheritdoc/>
    public void WriteWholeFile(ISecurityContext caller, string path, ReadOnlySpan<byte> content) =>
        _inner.WriteWholeFile(caller, Map(caller, path), content);

    /// <inheritdoc/>
    public string GetFullPath(string path) => _inner.GetFullPath(path);

    /// <inheritdoc/>
    public string CombinePath(params string[] paths) => _inner.CombinePath(paths);

    /// <inheritdoc/>
    public FileSystemCapabilities GetAttributeCapabilities() => _inner.GetAttributeCapabilities();

    /// <inheritdoc/>
    public bool CanHoldProperty(ISecurityContext caller, string path, string propertyKey) =>
        _inner.CanHoldProperty(caller, Map(caller, path), propertyKey);

    /// <inheritdoc/>
    public IDictionary<string, object>? GetObjectProperties(ISecurityContext caller, string path) =>
        _inner.GetObjectProperties(caller, Map(caller, path));

    /// <inheritdoc/>
    public void SetObjectProperties(ISecurityContext caller, string path, IDictionary<string, object> propertyBag) =>
        _inner.SetObjectProperties(caller, Map(caller, path), propertyBag);

    /// <inheritdoc/>
    public void MoveObjectProperties(ISecurityContext caller, string fromPath, string toPath) =>
        _inner.MoveObjectProperties(caller, Map(caller, fromPath), Map(caller, toPath));

    /// <inheritdoc/>
    public void DeleteObjectProperties(ISecurityContext caller, string path) =>
        _inner.DeleteObjectProperties(caller, Map(caller, path));

    /// <inheritdoc/>
    public bool TryGetSpace(ISecurityContext caller, string path, out long freeBytes, out long totalBytes) =>
        _inner.TryGetSpace(caller, Map(caller, path), out freeBytes, out totalBytes);

    /// <summary>
    /// The real path of a path the caller gave: <c>ROOT/NAME/rest</c> becomes
    /// <c>ROOT/users/USER/AREA/rest</c> for a named caller; any other path comes back unchanged.
    /// </summary>
    /// <param name="caller">
    /// Who is asking.
    /// </param>
    /// <param name="path">
    /// The path as the caller gave it.
    /// </param>
    /// <returns>
    /// The path on the storage behind the view.
    /// </returns>
    public string Map(ISecurityContext caller, string path)
    {
        string? user = UserOf(caller);
        if (user == null || string.IsNullOrEmpty(path))
        {
            return path;
        }

        string key = Key(path);
        string prefix = _rootKey + "/" + _name;
        bool exact = string.Equals(key, prefix, StringComparison.OrdinalIgnoreCase);
        if (!exact && !key.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase))
        {
            return path;
        }

        string? relative = StorageLayout.AreaOf(user, _area);
        if (relative == null)
        {
            return path;
        }

        string folder = StorageLayout.EnsureFolder(_inner, _root, relative);
        if (exact)
        {
            return folder;
        }

        string rest = key.Substring(prefix.Length + 1);
        string[] parts = rest.Split('/', StringSplitOptions.RemoveEmptyEntries);
        string mapped = folder;
        for (int i = 0; i < parts.Length; i++)
        {
            mapped = _inner.CombinePath(mapped, parts[i]);
        }

        return mapped;
    }

    // The user a call is made for, or null for the server's own work and a caller with no user name.
    private static string? UserOf(ISecurityContext caller)
    {
        if (caller == null || ReferenceEquals(caller, SystemSecurityContext.Instance) || ReferenceEquals(caller, AnonymousSecurityContext.Instance))
        {
            return null;
        }

        string? name = caller.UserDisplayName;
        return string.IsNullOrWhiteSpace(name) ? null : name.Trim();
    }

    // A path in one form for comparing: forward slashes, no slash at the end.
    private static string Key(string path)
    {
        return path.Replace('\\', '/').TrimEnd('/');
    }
}
