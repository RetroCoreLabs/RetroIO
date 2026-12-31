//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using RetroIO.Storage.Core;

namespace RetroIO.Server.Core.FileSystem;

/// <summary>
/// Refuses a name that breaks <see cref="SharedNameRule"/> when it is made in a folder every protocol sees:
/// <c>public</c> and <c>users/USER/shared</c> under the storage's one root, and every folder below them.
/// Also refuses a name there that differs only in case from a name already in the folder. Every other call
/// goes through unchanged. The rule is in the documentation (docfx storage/name-rules.md).
/// </summary>
/// <remarks>
/// <para>
/// A name is made by <see cref="CreateDirectory"/>, by <see cref="OpenFile"/> and
/// <see cref="WriteWholeFile"/> of a file that is not there yet, and by the target of
/// <see cref="MoveFile"/> and <see cref="MoveDirectory"/>. A refused name throws
/// <see cref="StorageNameRuleException"/>, which each server answers with its own "bad name" error.
/// </para>
/// <para>
/// It sits behind the rights check, next to the storage, so a server that looks for the rights check in
/// front of the storage still finds it there.
/// </para>
/// </remarks>
public sealed class NameRuleFileSystemBackend : IFileSystemBackend
{
    private readonly IFileSystemBackend _inner;
    private readonly string _rootKey;

    /// <summary>
    /// Creates the check.
    /// </summary>
    /// <param name="inner">
    /// The storage behind it.
    /// </param>
    /// <param name="root">
    /// The storage's one root, in the storage's own form.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="inner"/> is null.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="root"/> is empty.
    /// </exception>
    public NameRuleFileSystemBackend(IFileSystemBackend inner, string root)
    {
        ArgumentNullException.ThrowIfNull(inner);
        if (string.IsNullOrWhiteSpace(root))
        {
            throw new ArgumentException("The root is required.", nameof(root));
        }

        _inner = inner;
        _rootKey = Key(root);
    }

    /// <summary>
    /// The storage behind the check.
    /// </summary>
    public IFileSystemBackend Inner => _inner;

    /// <inheritdoc/>
    public bool DirectoryExists(ISecurityContext caller, string path) => _inner.DirectoryExists(caller, path);

    /// <inheritdoc/>
    public void CreateDirectory(ISecurityContext caller, string path)
    {
        if (!_inner.DirectoryExists(SystemSecurityContext.Instance, path))
        {
            CheckNew(path);
        }

        _inner.CreateDirectory(caller, path);
    }

    /// <inheritdoc/>
    public void DeleteFile(ISecurityContext caller, string path) => _inner.DeleteFile(caller, path);

    /// <inheritdoc/>
    public void DeleteDirectory(ISecurityContext caller, string path) => _inner.DeleteDirectory(caller, path);

    /// <inheritdoc/>
    public void MoveFile(ISecurityContext caller, string sourcePath, string destinationPath)
    {
        CheckNew(destinationPath);
        _inner.MoveFile(caller, sourcePath, destinationPath);
    }

    /// <inheritdoc/>
    public void MoveDirectory(ISecurityContext caller, string sourcePath, string destinationPath)
    {
        CheckNew(destinationPath);
        _inner.MoveDirectory(caller, sourcePath, destinationPath);
    }

    /// <inheritdoc/>
    public bool FileExists(ISecurityContext caller, string path) => _inner.FileExists(caller, path);

    /// <inheritdoc/>
    public IEnumerable<string> EnumerateFileSystemEntries(ISecurityContext caller, string path) => _inner.EnumerateFileSystemEntries(caller, path);

    /// <inheritdoc/>
    public string GetFileName(string path) => _inner.GetFileName(path);

    /// <inheritdoc/>
    public bool IsDirectory(ISecurityContext caller, string path) => _inner.IsDirectory(caller, path);

    /// <inheritdoc/>
    public BackendFileInfo? GetFileInfo(ISecurityContext caller, string path) => _inner.GetFileInfo(caller, path);

    /// <inheritdoc/>
    public FileStream OpenFile(ISecurityContext caller, string path, FileMode mode, FileAccess access)
    {
        bool mayCreate = mode == FileMode.Create || mode == FileMode.CreateNew || mode == FileMode.OpenOrCreate || mode == FileMode.Append;
        if (mayCreate && !_inner.FileExists(SystemSecurityContext.Instance, path))
        {
            CheckNew(path);
        }

        return _inner.OpenFile(caller, path, mode, access);
    }

    /// <inheritdoc/>
    public void WriteWholeFile(ISecurityContext caller, string path, ReadOnlySpan<byte> content)
    {
        if (!_inner.FileExists(SystemSecurityContext.Instance, path))
        {
            CheckNew(path);
        }

        _inner.WriteWholeFile(caller, path, content);
    }

    /// <inheritdoc/>
    public string GetFullPath(string path) => _inner.GetFullPath(path);

    /// <inheritdoc/>
    public string CombinePath(params string[] paths) => _inner.CombinePath(paths);

    /// <inheritdoc/>
    public FileSystemCapabilities GetAttributeCapabilities() => _inner.GetAttributeCapabilities();

    /// <inheritdoc/>
    public bool CanHoldProperty(ISecurityContext caller, string path, string propertyKey) => _inner.CanHoldProperty(caller, path, propertyKey);

    /// <inheritdoc/>
    public IDictionary<string, object>? GetObjectProperties(ISecurityContext caller, string path) => _inner.GetObjectProperties(caller, path);

    /// <inheritdoc/>
    public void SetObjectProperties(ISecurityContext caller, string path, IDictionary<string, object> propertyBag) =>
        _inner.SetObjectProperties(caller, path, propertyBag);

    /// <inheritdoc/>
    public void MoveObjectProperties(ISecurityContext caller, string fromPath, string toPath) =>
        _inner.MoveObjectProperties(caller, fromPath, toPath);

    /// <inheritdoc/>
    public void DeleteObjectProperties(ISecurityContext caller, string path) => _inner.DeleteObjectProperties(caller, path);

    /// <inheritdoc/>
    public bool TryGetSpace(ISecurityContext caller, string path, out long freeBytes, out long totalBytes) =>
        _inner.TryGetSpace(caller, path, out freeBytes, out totalBytes);

    /// <summary>
    /// Tells whether a path is inside a folder every protocol sees: below <c>ROOT/public</c> or below
    /// <c>ROOT/users/USER/shared</c>. The two folders themselves are not inside.
    /// </summary>
    /// <param name="path">
    /// The path.
    /// </param>
    /// <returns>
    /// True when the name rule applies to the last part of the path.
    /// </returns>
    public bool IsInSharedFolder(string path)
    {
        string key = Key(path);
        if (!key.StartsWith(_rootKey + "/", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string[] parts = key.Substring(_rootKey.Length + 1).Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 2 && string.Equals(parts[0], StorageLayout.PublicFolder, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return parts.Length >= 4
            && string.Equals(parts[0], StorageLayout.UsersFolder, StringComparison.OrdinalIgnoreCase)
            && string.Equals(parts[2], StorageLayout.SharedArea, StringComparison.OrdinalIgnoreCase);
    }

    // Refuses a new name in a shared folder that breaks the rule, or that differs only in case from a name
    // already in the folder.
    private void CheckNew(string path)
    {
        if (!IsInSharedFolder(path))
        {
            return;
        }

        string trimmed = path.TrimEnd('/', '\\');
        string name = _inner.GetFileName(trimmed);
        if (!SharedNameRule.IsAllowed(name, out bool tooLong, out string reason))
        {
            throw new StorageNameRuleException("'" + name + "' cannot be used in a folder every protocol sees: " + reason, tooLong);
        }

        // The case check: another name in the same folder that differs only in case.
        string own = SharedNameRule.OwnName(name);
        int cut = Math.Max(trimmed.LastIndexOf('/'), trimmed.LastIndexOf('\\'));
        string parent = cut > 0 ? trimmed.Substring(0, cut) : string.Empty;
        if (parent.Length == 0 || !_inner.DirectoryExists(SystemSecurityContext.Instance, parent))
        {
            return;
        }

        using (IEnumerator<string> e = _inner.EnumerateFileSystemEntries(SystemSecurityContext.Instance, parent).GetEnumerator())
        {
            while (e.MoveNext())
            {
                string other = SharedNameRule.OwnName(_inner.GetFileName(e.Current));
                if (string.Equals(other, own, StringComparison.OrdinalIgnoreCase) && !string.Equals(other, own, StringComparison.Ordinal))
                {
                    throw new StorageNameRuleException("'" + name + "' differs only in case from '" + other + "', which is already in the folder.", false);
                }
            }
        }
    }

    // A path in one form for comparing: forward slashes, no slash at the end.
    private static string Key(string path)
    {
        return path.Replace('\\', '/').TrimEnd('/');
    }
}
