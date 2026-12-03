//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RetroIO.Server.Core.FileSystem;
using RetroIO.Storage.Core;

namespace RetroIO.Tests.TNFS;

/// <summary>
/// Mock file system backend for testing.
/// Allows creating in-memory file system structure without touching disk.
/// </summary>
public sealed class MockFileSystemBackend : IFileSystemBackend
{
    private readonly Dictionary<string, MockEntry> _entries = new();
    private readonly string _instanceId = Guid.NewGuid().ToString("N");

    /// <summary>
    /// What GetFileInfo reports for the three file times.
    /// </summary>
    public enum MockFileTimes
    {
        /// <summary>
        /// The time of the call, for all three.
        /// </summary>
        Now,

        /// <summary>
        /// The FixedCreationTime, FixedWriteTime and FixedAccessTime values.
        /// </summary>
        Fixed,

        /// <summary>
        /// Null for all three, as a backend that does not keep file times reports.
        /// </summary>
        Unknown
    }

    /// <summary>
    /// Gets or sets what GetFileInfo reports for the file times. The default is Now.
    /// </summary>
    public MockFileTimes FileTimesMode { get; set; } = MockFileTimes.Now;

    /// <summary>
    /// Gets or sets the creation time reported when FileTimesMode is Fixed.
    /// </summary>
    public DateTime FixedCreationTime { get; set; }

    /// <summary>
    /// Gets or sets the last write time reported when FileTimesMode is Fixed.
    /// </summary>
    public DateTime FixedWriteTime { get; set; }

    /// <summary>
    /// Gets or sets the last access time reported when FileTimesMode is Fixed.
    /// </summary>
    public DateTime FixedAccessTime { get; set; }

    /// <summary>
    /// Last write times for single files, by path. A file named here reports this time for all three times,
    /// whatever FileTimesMode says, so a test can give files different times.
    /// </summary>
    public Dictionary<string, DateTime> WriteTimes { get; } = new Dictionary<string, DateTime>();

    public class MockEntry
    {
        public bool IsDirectory { get; set; }
        public byte[] Content { get; set; } = Array.Empty<byte>();
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }

    public void AddDirectory(string path)
    {
        var normalized = NormalizePath(path);
        _entries[normalized] = new MockEntry { IsDirectory = true };
    }

    public void CreateDirectory(ISecurityContext caller, string path)
    {
        // Mirror Directory.CreateDirectory: create the target and any missing parents.
        var normalized = NormalizePath(path);
        if (normalized.Length == 0)
            return;

        int index = normalized.IndexOf('/', 1);
        while (index > 0)
        {
            string parent = normalized.Substring(0, index);
            if (parent.Length > 0 && !_entries.ContainsKey(parent))
                _entries[parent] = new MockEntry { IsDirectory = true };
            index = normalized.IndexOf('/', index + 1);
        }

        _entries[normalized] = new MockEntry { IsDirectory = true };
    }

    public void DeleteFile(ISecurityContext caller, string path)
    {
        var normalized = NormalizePath(path);
        if (!_entries.TryGetValue(normalized, out var entry) || entry.IsDirectory)
            throw new FileNotFoundException("File not found.", path);

        _entries.Remove(normalized);
    }

    public void DeleteDirectory(ISecurityContext caller, string path)
    {
        var normalized = NormalizePath(path);
        if (!_entries.TryGetValue(normalized, out var entry) || !entry.IsDirectory)
            throw new DirectoryNotFoundException("Directory not found: " + path);

        foreach (var key in _entries.Keys)
        {
            if (key.StartsWith(normalized + "/"))
                throw new IOException("The directory is not empty: " + path);
        }

        _entries.Remove(normalized);
    }

    public void MoveFile(ISecurityContext caller, string sourcePath, string destinationPath)
    {
        var source = NormalizePath(sourcePath);
        var destination = NormalizePath(destinationPath);
        if (!_entries.TryGetValue(source, out var entry) || entry.IsDirectory)
            throw new FileNotFoundException("File not found.", sourcePath);
        if (_entries.ContainsKey(destination))
            throw new IOException("Cannot create a file when that file already exists: " + destinationPath);

        _entries.Remove(source);
        _entries[destination] = entry;
    }

    public void MoveDirectory(ISecurityContext caller, string sourcePath, string destinationPath)
    {
        var source = NormalizePath(sourcePath);
        var destination = NormalizePath(destinationPath);
        if (!_entries.TryGetValue(source, out var entry) || !entry.IsDirectory)
            throw new DirectoryNotFoundException("Directory not found: " + sourcePath);
        if (_entries.ContainsKey(destination))
            throw new IOException("Cannot create a directory when that directory already exists: " + destinationPath);

        // The directory and everything under it move together.
        var moved = new List<KeyValuePair<string, MockEntry>>();
        foreach (var kvp in _entries)
        {
            if (kvp.Key == source || kvp.Key.StartsWith(source + "/"))
                moved.Add(kvp);
        }

        foreach (var kvp in moved)
            _entries.Remove(kvp.Key);
        foreach (var kvp in moved)
            _entries[destination + kvp.Key.Substring(source.Length)] = kvp.Value;
    }

    public void AddFile(string path, byte[] content = null!)
    {
        var normalized = NormalizePath(path);
        _entries[normalized] = new MockEntry
        {
            IsDirectory = false,
            Content = content ?? Array.Empty<byte>()
        };
    }

    private string NormalizePath(string path)
    {
        // Normalize to forward slashes and remove trailing slash
        path = path.Replace('\\', '/');
        if (path.Length > 1 && path.EndsWith('/'))
            path = path.TrimEnd('/');
        return path;
    }

    public bool DirectoryExists(ISecurityContext caller, string path)
    {
        var normalized = NormalizePath(path);
        return _entries.TryGetValue(normalized, out var entry) && entry.IsDirectory;
    }

    public bool FileExists(ISecurityContext caller, string path)
    {
        var normalized = NormalizePath(path);
        return _entries.TryGetValue(normalized, out var entry) && !entry.IsDirectory;
    }

    public IEnumerable<string> EnumerateFileSystemEntries(ISecurityContext caller, string path)
    {
        var normalized = NormalizePath(path);

        // Find all entries that are direct children
        foreach (var kvp in _entries)
        {
            if (kvp.Key == normalized) continue; // Skip the directory itself

            // Check if this is a direct child
            var relativePath = kvp.Key;
            if (relativePath.StartsWith(normalized + "/"))
            {
                var childPath = relativePath.Substring(normalized.Length + 1);

                // Only return direct children (no slashes in child path)
                if (!childPath.Contains('/'))
                {
                    yield return kvp.Key;
                }
            }
        }
    }

    public string GetFileName(string path)
    {
        var normalized = NormalizePath(path);
        var lastSlash = normalized.LastIndexOf('/');
        return lastSlash < 0 ? normalized : normalized.Substring(lastSlash + 1);
    }

    public bool IsDirectory(ISecurityContext caller, string path)
    {
        var normalized = NormalizePath(path);
        return _entries.TryGetValue(normalized, out var entry) && entry.IsDirectory;
    }

    public BackendFileInfo? GetFileInfo(ISecurityContext caller, string path)
    {
        string normalized = NormalizePath(path);
        if (!_entries.TryGetValue(normalized, out MockEntry? entry) || entry.IsDirectory)
            return null;

        if (WriteTimes.TryGetValue(normalized, out DateTime written))
            return new BackendFileInfo(entry.Content.Length, written, written, written);

        // Same values the temp file written here used to give: the length, and the time of writing it.
        if (FileTimesMode == MockFileTimes.Unknown)
            return new BackendFileInfo(entry.Content.Length, null, null, null);

        if (FileTimesMode == MockFileTimes.Fixed)
            return new BackendFileInfo(entry.Content.Length, FixedCreationTime, FixedWriteTime, FixedAccessTime);

        DateTime now = DateTime.UtcNow;
        return new BackendFileInfo(entry.Content.Length, now, now, now);
    }

    public FileStream OpenFile(ISecurityContext caller, string path, FileMode mode, FileAccess access)
    {
        string normalized = NormalizePath(path);

        // As on a real disk, CreateNew refuses a name that is already there.
        if (mode == FileMode.CreateNew && _entries.ContainsKey(normalized))
            throw new IOException("The file '" + path + "' already exists.");

        if (mode == FileMode.Create || mode == FileMode.CreateNew || mode == FileMode.OpenOrCreate)
        {
            if (!_entries.TryGetValue(normalized, out MockEntry? created) || created.IsDirectory)
            {
                _entries[normalized] = new MockEntry
                {
                    IsDirectory = false,
                    Content = Array.Empty<byte>(),
                };
            }
        }

        if (!_entries.TryGetValue(normalized, out MockEntry? entry) || entry.IsDirectory)
            throw new FileNotFoundException(path);

        string tempPath = GetTempPath(normalized);
        Directory.CreateDirectory(Path.GetDirectoryName(tempPath)!);

        if (access == FileAccess.Write || mode == FileMode.Create || mode == FileMode.CreateNew)
        {
            entry.Content = Array.Empty<byte>();
            return new MockWriteFileStream(tempPath, normalized, this);
        }

        File.WriteAllBytes(tempPath, entry.Content);
        FileStream stream = new FileStream(tempPath, FileMode.Open, access, FileShare.ReadWrite);
        return stream;
    }

    private sealed class MockWriteFileStream : FileStream
    {
        private readonly string _normalized;
        private readonly MockFileSystemBackend _backend;
        private bool _synced;

        public MockWriteFileStream(string path, string normalized, MockFileSystemBackend backend)
            : base(path, FileMode.Create, FileAccess.Write)
        {
            _normalized = normalized;
            _backend = backend;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_synced)
            {
                _synced = true;
                base.Dispose(disposing);
                _backend.SyncFromTempFile(_normalized);
                return;
            }

            base.Dispose(disposing);
        }
    }

    internal void UpdateFileContent(string path, byte[] content)
    {
        string normalized = NormalizePath(path);
        if (_entries.TryGetValue(normalized, out MockEntry? entry) && !entry.IsDirectory)
            entry.Content = content;
    }

    internal void SyncFromTempFile(string path)
    {
        string normalized = NormalizePath(path);
        string tempPath = GetTempPath(normalized);
        if (File.Exists(tempPath))
            UpdateFileContent(normalized, File.ReadAllBytes(tempPath));
    }

    private string GetTempPath(string normalized)
    {
        string safeName = normalized.TrimStart('/').Replace('/', '_');
        return Path.Combine(Path.GetTempPath(), "retrofs-mock", _instanceId, safeName);
    }

    public string GetFullPath(string path)
    {
        // For mock, normalize and ensure it starts with /
        var normalized = NormalizePath(path);
        if (!normalized.StartsWith("/"))
            normalized = "/" + normalized;
        return normalized;
    }

    public string CombinePath(params string[] paths)
    {
        // Join paths with / and normalize
        var parts = paths.Select(p => p.Trim('/', '\\')).Where(p => !string.IsNullOrEmpty(p));
        var combined = "/" + string.Join("/", parts);
        return NormalizePath(combined);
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
