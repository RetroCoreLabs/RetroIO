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
using RetroIO.Tests.TNFS;
using RetroIO.Storage.Core;

namespace RetroIO.Tests.Econet;

/// <summary>
/// One recorded call into the file-system backend.
/// </summary>
/// <param name="Operation">
/// The <see cref="IFileSystemBackend"/> method name, e.g. "OpenFile" or "FileExists".
/// </param>
/// <param name="Path">
/// The path argument the operation was called with.
/// </param>
/// <param name="Mode">
/// The <see cref="FileMode"/> for <c>OpenFile</c>; null for operations that take none.
/// </param>
/// <param name="Access">
/// The <see cref="FileAccess"/> for <c>OpenFile</c>; null for operations that take none.
/// </param>
public readonly record struct BackendCall(string Operation, string Path, FileMode? Mode, FileAccess? Access);

/// <summary>
/// An <see cref="IFileSystemBackend"/> decorator that records every call and can override any
/// operation's behaviour per test. Storage delegates to an inner <see cref="MockFileSystemBackend"/>,
/// so seeding stays trivial while tests can assert exactly which backend operations an fsop triggered
/// (and simulate errors/canned results without a real filesystem or a running server).
/// </summary>
public sealed class RecordingFileSystemBackend : IFileSystemBackend
{
    private readonly MockFileSystemBackend _inner;
    private readonly List<BackendCall> _calls = new();

    // Who asked, one entry for each recorded storage call, in order.
    private readonly List<ISecurityContext> _callers = new();

    /// <summary>
    /// Wraps a fresh in-memory mock.
    /// </summary>
    public RecordingFileSystemBackend()
        : this(new MockFileSystemBackend())
    {
    }

    /// <summary>
    /// Wraps a caller-supplied mock (use when the test needs to pre-seed it directly).
    /// </summary>
    public RecordingFileSystemBackend(MockFileSystemBackend inner)
    {
        _inner = inner;
    }

    /// <summary>
    /// The inner in-memory store — seed it (or let the harness seed it) before driving the handler.
    /// </summary>
    public MockFileSystemBackend Inner => _inner;

    /// <summary>
    /// Every backend call, in the order it was made.
    /// </summary>
    public IReadOnlyList<BackendCall> Calls => _calls;

    /// <summary>
    /// The caller passed with each recorded storage call, in order. Calls that only work on path text (file name, full path, combine) take no caller and are not in this list.
    /// </summary>
    public IReadOnlyList<ISecurityContext> Callers => _callers;

    // Optional per-test behaviour overrides. When set, the hook runs INSTEAD of the inner mock (the
    // call is still recorded first). These are the operations whose behaviour a protocol test most
    // often needs to bend — e.g. force a not-found, a locked file, or canned content.
    public Func<string, bool>? FileExistsHandler { get; set; }
    public Func<string, bool>? DirectoryExistsHandler { get; set; }
    public Func<string, FileMode, FileAccess, FileStream>? OpenFileHandler { get; set; }
    public Func<string, BackendFileInfo?>? GetFileInfoHandler { get; set; }
    public Func<string, IEnumerable<string>>? EnumerateHandler { get; set; }

    /// <summary>
    /// The free space the storage reports for every path, or null to report none (the default of
    /// <see cref="IFileSystemBackend.TryGetSpace"/>, which the inner mock keeps).
    /// </summary>
    public long? FreeBytes { get; set; }

    /// <summary>
    /// Reports <see cref="FreeBytes"/> as the free and the total space when it is set.
    /// </summary>
    /// <param name="caller">
    /// Who is asking.
    /// </param>
    /// <param name="path">
    /// The path asked about.
    /// </param>
    /// <param name="freeBytes">
    /// Receives the free space.
    /// </param>
    /// <param name="totalBytes">
    /// Receives the total space.
    /// </param>
    /// <returns>
    /// True when <see cref="FreeBytes"/> is set.
    /// </returns>
    public bool TryGetSpace(ISecurityContext caller, string path, out long freeBytes, out long totalBytes)
    {
        // Not recorded: tests that check the list of storage calls were written before the save asked
        // for the free space.
        freeBytes = FreeBytes ?? 0;
        totalBytes = FreeBytes ?? 0;
        return FreeBytes != null;
    }

    /// <summary>
    /// Forgets all recorded calls (e.g. to ignore the login's backend traffic before the opcode).
    /// </summary>
    public void ResetCalls()
    {
        _calls.Clear();
        _callers.Clear();
    }

    /// <summary>
    /// All recorded calls to the named operation, in order.
    /// </summary>
    public IReadOnlyList<BackendCall> CallsTo(string operation) =>
        _calls.Where(c => c.Operation == operation).ToList();

    /// <summary>
    /// True if any recorded call targeted the given operation and path.
    /// </summary>
    public bool WasCalled(string operation, string path) =>
        _calls.Any(c => c.Operation == operation && c.Path == path);

    // ---- IFileSystemBackend: record then delegate (or run the override) -------------------------

    public bool DirectoryExists(ISecurityContext caller, string path)
    {
        _calls.Add(new BackendCall(nameof(DirectoryExists), path, null, null));
        _callers.Add(caller);
        return DirectoryExistsHandler?.Invoke(path) ?? _inner.DirectoryExists(caller, path);
    }

    public void CreateDirectory(ISecurityContext caller, string path)
    {
        _calls.Add(new BackendCall(nameof(CreateDirectory), path, null, null));
        _callers.Add(caller);
        _inner.CreateDirectory(caller, path);
    }

    public void DeleteFile(ISecurityContext caller, string path)
    {
        _calls.Add(new BackendCall(nameof(DeleteFile), path, null, null));
        _callers.Add(caller);
        _inner.DeleteFile(caller, path);
    }

    public void DeleteDirectory(ISecurityContext caller, string path)
    {
        _calls.Add(new BackendCall(nameof(DeleteDirectory), path, null, null));
        _callers.Add(caller);
        _inner.DeleteDirectory(caller, path);
    }

    public void MoveFile(ISecurityContext caller, string sourcePath, string destinationPath)
    {
        _calls.Add(new BackendCall(nameof(MoveFile), sourcePath + " -> " + destinationPath, null, null));
        _callers.Add(caller);
        _inner.MoveFile(caller, sourcePath, destinationPath);
    }

    public void MoveDirectory(ISecurityContext caller, string sourcePath, string destinationPath)
    {
        _calls.Add(new BackendCall(nameof(MoveDirectory), sourcePath + " -> " + destinationPath, null, null));
        _callers.Add(caller);
        _inner.MoveDirectory(caller, sourcePath, destinationPath);
    }

    public bool FileExists(ISecurityContext caller, string path)
    {
        _calls.Add(new BackendCall(nameof(FileExists), path, null, null));
        _callers.Add(caller);
        return FileExistsHandler?.Invoke(path) ?? _inner.FileExists(caller, path);
    }

    public IEnumerable<string> EnumerateFileSystemEntries(ISecurityContext caller, string path)
    {
        _calls.Add(new BackendCall(nameof(EnumerateFileSystemEntries), path, null, null));
        _callers.Add(caller);
        return EnumerateHandler?.Invoke(path) ?? _inner.EnumerateFileSystemEntries(caller, path);
    }

    public string GetFileName(string path)
    {
        _calls.Add(new BackendCall(nameof(GetFileName), path, null, null));
        return _inner.GetFileName(path);
    }

    public bool IsDirectory(ISecurityContext caller, string path)
    {
        _calls.Add(new BackendCall(nameof(IsDirectory), path, null, null));
        _callers.Add(caller);
        return _inner.IsDirectory(caller, path);
    }

    public BackendFileInfo? GetFileInfo(ISecurityContext caller, string path)
    {
        _calls.Add(new BackendCall(nameof(GetFileInfo), path, null, null));
        _callers.Add(caller);
        return GetFileInfoHandler?.Invoke(path) ?? _inner.GetFileInfo(caller, path);
    }

    public FileStream OpenFile(ISecurityContext caller, string path, FileMode mode, FileAccess access)
    {
        _calls.Add(new BackendCall(nameof(OpenFile), path, mode, access));
        _callers.Add(caller);
        return OpenFileHandler?.Invoke(path, mode, access) ?? _inner.OpenFile(caller, path, mode, access);
    }

    public string GetFullPath(string path)
    {
        // Not recorded: pure path arithmetic, called constantly by the resolver — recording it would
        // drown the interesting calls. Delegate straight through.
        return _inner.GetFullPath(path);
    }

    public string CombinePath(params string[] paths)
    {
        // Not recorded: pure path arithmetic (see GetFullPath).
        return _inner.CombinePath(paths);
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
