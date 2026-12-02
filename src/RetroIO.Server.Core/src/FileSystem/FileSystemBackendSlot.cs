//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using RetroIO.Storage.Core;

namespace RetroIO.Server.Core.FileSystem;

/// <summary>
/// A storage that is handed out before it is made: every call goes to the storage put in the slot later
/// with <see cref="Fill"/>.
/// </summary>
/// <remarks>
/// The shared storage is made by the service container, which is built after the servers are set up. The
/// COSMOS file server's packs are set up before that, so a pack on the shared storage holds this slot,
/// and the slot is filled when the container makes the shared storage (at start-up, before any server
/// takes a call). A call before it is filled fails with <see cref="InvalidOperationException"/>, never
/// silently. Nothing is checked or changed here: it is the same storage, with its rights check, that
/// every other server uses.
/// </remarks>
public sealed class FileSystemBackendSlot : IFileSystemBackend
{
    private IFileSystemBackend? _backend;

    /// <summary>
    /// Gets a value telling whether the slot has been filled.
    /// </summary>
    public bool IsFilled => _backend != null;

    /// <summary>
    /// Puts the storage in the slot. The first one put in stays; a second call with another storage is refused.
    /// </summary>
    /// <param name="backend">
    /// The storage.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="backend"/> is null.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the slot already holds another storage.
    /// </exception>
    public void Fill(IFileSystemBackend backend)
    {
        ArgumentNullException.ThrowIfNull(backend);
        IFileSystemBackend? before = Interlocked.CompareExchange(ref _backend, backend, null);
        if (before != null && !ReferenceEquals(before, backend))
        {
            throw new InvalidOperationException("The storage slot already holds another storage.");
        }
    }

    /// <summary>
    /// Puts the storage in the slot and gives it back, so the code that makes the storage can fill the
    /// slot in the same step.
    /// </summary>
    /// <param name="backend">
    /// The storage.
    /// </param>
    /// <returns>
    /// The same storage.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="backend"/> is null.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the slot already holds another storage.
    /// </exception>
    public IFileSystemBackend FillWith(IFileSystemBackend backend)
    {
        Fill(backend);
        return backend;
    }

    /// <summary>
    /// Gets the storage in the slot.
    /// </summary>
    private IFileSystemBackend Backend
    {
        get
        {
            return _backend
                ?? throw new InvalidOperationException("The shared storage is not made yet: it is made when the server starts.");
        }
    }

    /// <inheritdoc/>
    public bool DirectoryExists(ISecurityContext caller, string path) => Backend.DirectoryExists(caller, path);

    /// <inheritdoc/>
    public void CreateDirectory(ISecurityContext caller, string path) => Backend.CreateDirectory(caller, path);

    /// <inheritdoc/>
    public void DeleteFile(ISecurityContext caller, string path) => Backend.DeleteFile(caller, path);

    /// <inheritdoc/>
    public void DeleteDirectory(ISecurityContext caller, string path) => Backend.DeleteDirectory(caller, path);

    /// <inheritdoc/>
    public void MoveFile(ISecurityContext caller, string sourcePath, string destinationPath) => Backend.MoveFile(caller, sourcePath, destinationPath);

    /// <inheritdoc/>
    public void MoveDirectory(ISecurityContext caller, string sourcePath, string destinationPath) => Backend.MoveDirectory(caller, sourcePath, destinationPath);

    /// <inheritdoc/>
    public bool FileExists(ISecurityContext caller, string path) => Backend.FileExists(caller, path);

    /// <inheritdoc/>
    public IEnumerable<string> EnumerateFileSystemEntries(ISecurityContext caller, string path) => Backend.EnumerateFileSystemEntries(caller, path);

    /// <inheritdoc/>
    public string GetFileName(string path) => Backend.GetFileName(path);

    /// <inheritdoc/>
    public bool IsDirectory(ISecurityContext caller, string path) => Backend.IsDirectory(caller, path);

    /// <inheritdoc/>
    public BackendFileInfo? GetFileInfo(ISecurityContext caller, string path) => Backend.GetFileInfo(caller, path);

    /// <inheritdoc/>
    public FileStream OpenFile(ISecurityContext caller, string path, FileMode mode, FileAccess access) => Backend.OpenFile(caller, path, mode, access);

    /// <inheritdoc/>
    public void WriteWholeFile(ISecurityContext caller, string path, ReadOnlySpan<byte> content) => Backend.WriteWholeFile(caller, path, content);

    /// <inheritdoc/>
    public string GetFullPath(string path) => Backend.GetFullPath(path);

    /// <inheritdoc/>
    public string CombinePath(params string[] paths) => Backend.CombinePath(paths);

    /// <inheritdoc/>
    public FileSystemCapabilities GetAttributeCapabilities() => Backend.GetAttributeCapabilities();

    /// <inheritdoc/>
    public bool CanHoldProperty(ISecurityContext caller, string path, string propertyKey) => Backend.CanHoldProperty(caller, path, propertyKey);

    /// <inheritdoc/>
    public IDictionary<string, object>? GetObjectProperties(ISecurityContext caller, string path) => Backend.GetObjectProperties(caller, path);

    /// <inheritdoc/>
    public void SetObjectProperties(ISecurityContext caller, string path, IDictionary<string, object> propertyBag) => Backend.SetObjectProperties(caller, path, propertyBag);

    /// <inheritdoc/>
    public void MoveObjectProperties(ISecurityContext caller, string fromPath, string toPath) => Backend.MoveObjectProperties(caller, fromPath, toPath);

    /// <inheritdoc/>
    public void DeleteObjectProperties(ISecurityContext caller, string path) => Backend.DeleteObjectProperties(caller, path);

    /// <inheritdoc/>
    public bool TryGetSpace(ISecurityContext caller, string path, out long freeBytes, out long totalBytes) => Backend.TryGetSpace(caller, path, out freeBytes, out totalBytes);
}
