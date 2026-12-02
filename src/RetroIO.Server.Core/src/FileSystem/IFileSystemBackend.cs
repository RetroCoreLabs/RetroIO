//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using RetroIO.Storage.Core;

namespace RetroIO.Server.Core.FileSystem;

/// <summary>
/// Abstraction for file system operations.
/// Allows for testing with mock file systems and different storage backends.
/// </summary>
public interface IFileSystemBackend
{
    /// <summary>
    /// Check if a directory exists.
    /// </summary>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    /// <param name="path">
    /// The path, in the backend's own form.
    /// </param>
    bool DirectoryExists(ISecurityContext caller, string path);

    /// <summary>
    /// Create a directory, including any missing parent directories. Does nothing if it already
    /// exists.
    /// </summary>
    /// <param name="path">
    /// The directory path to create.
    /// </param>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    void CreateDirectory(ISecurityContext caller, string path);

    /// <summary>
    /// Delete a file.
    /// </summary>
    /// <param name="path">
    /// The path of the file to delete.
    /// </param>
    /// <exception cref="System.IO.FileNotFoundException">
    /// Thrown when there is no file at <paramref name="path"/>.
    /// </exception>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    void DeleteFile(ISecurityContext caller, string path);

    /// <summary>
    /// Delete an empty directory.
    /// </summary>
    /// <param name="path">
    /// The path of the directory to delete.
    /// </param>
    /// <exception cref="System.IO.DirectoryNotFoundException">
    /// Thrown when there is no directory at <paramref name="path"/>.
    /// </exception>
    /// <exception cref="System.IO.IOException">
    /// Thrown when the directory is not empty.
    /// </exception>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    void DeleteDirectory(ISecurityContext caller, string path);

    /// <summary>
    /// Move or rename a file.
    /// </summary>
    /// <param name="sourcePath">
    /// The path of the file to move.
    /// </param>
    /// <param name="destinationPath">
    /// The new path. The directory it is in must exist.
    /// </param>
    /// <exception cref="System.IO.FileNotFoundException">
    /// Thrown when there is no file at <paramref name="sourcePath"/>.
    /// </exception>
    /// <exception cref="System.IO.IOException">
    /// Thrown when something already exists at <paramref name="destinationPath"/>.
    /// </exception>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    void MoveFile(ISecurityContext caller, string sourcePath, string destinationPath);

    /// <summary>
    /// Move or rename a directory together with everything in it.
    /// </summary>
    /// <param name="sourcePath">
    /// The path of the directory to move.
    /// </param>
    /// <param name="destinationPath">
    /// The new path. The directory it is in must exist.
    /// </param>
    /// <exception cref="System.IO.DirectoryNotFoundException">
    /// Thrown when there is no directory at <paramref name="sourcePath"/>.
    /// </exception>
    /// <exception cref="System.IO.IOException">
    /// Thrown when something already exists at <paramref name="destinationPath"/>.
    /// </exception>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    void MoveDirectory(ISecurityContext caller, string sourcePath, string destinationPath);

    /// <summary>
    /// Check if a file exists.
    /// </summary>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    /// <param name="path">
    /// The path, in the backend's own form.
    /// </param>
    bool FileExists(ISecurityContext caller, string path);

    /// <summary>
    /// Enumerate all file system entries in a directory.
    /// </summary>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    /// <param name="path">
    /// The path, in the backend's own form.
    /// </param>
    IEnumerable<string> EnumerateFileSystemEntries(ISecurityContext caller, string path);

    /// <summary>
    /// Get the file name from a path.
    /// </summary>
    string GetFileName(string path);

    /// <summary>
    /// Determine if a path represents a directory.
    /// </summary>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    /// <param name="path">
    /// The path, in the backend's own form.
    /// </param>
    bool IsDirectory(ISecurityContext caller, string path);

    /// <summary>
    /// Get information about a file: its length and its times.
    /// </summary>
    /// <param name="path">
    /// The path of the file.
    /// </param>
    /// <returns>
    /// The length and times of the file, or <c>null</c> when there is no file at <paramref name="path"/>.
    /// A directory is not a file, so it also gives <c>null</c>.
    /// </returns>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    BackendFileInfo? GetFileInfo(ISecurityContext caller, string path);

    /// <summary>
    /// Open a file stream.
    /// </summary>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    /// <param name="path">
    /// The path, in the backend's own form.
    /// </param>
    /// <param name="mode">
    /// How to open the file.
    /// </param>
    /// <param name="access">
    /// The access wanted.
    /// </param>
    FileStream OpenFile(ISecurityContext caller, string path, FileMode mode, FileAccess access);

    /// <summary>
    /// Replaces the whole content of a file with the given bytes, creating the file when it is not there.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A backend that can do it in one step overrides this: the old content stays readable until the new
    /// content is complete, and a reader never sees an empty or half-written file. <see cref="LocalFileSystemBackend"/>
    /// writes a temporary file in the same folder and renames it over the old one.
    /// </para>
    /// <para>
    /// This default opens the file with <see cref="FileMode.Create"/> and writes it, which empties the file
    /// first. It is NOT one step: a reader that comes between the two sees an empty or short file. It is the
    /// behaviour every backend had before this member existed, kept for the backends that have no rename
    /// that may replace a file.
    /// </para>
    /// </remarks>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    /// <param name="path">
    /// The path, in the backend's own form.
    /// </param>
    /// <param name="content">
    /// The new content of the file.
    /// </param>
    void WriteWholeFile(ISecurityContext caller, string path, ReadOnlySpan<byte> content)
    {
        using FileStream stream = OpenFile(caller, path, FileMode.Create, FileAccess.Write);
        stream.Write(content);
    }

    /// <summary>
    /// Get the full path (normalized and resolved).
    /// </summary>
    string GetFullPath(string path);

    /// <summary>
    /// Combine path segments.
    /// </summary>
    string CombinePath(params string[] paths);

    /// <summary>
    /// Tells where the property bags of objects are kept.
    /// </summary>
    /// <returns>
    /// A capabilities value whose <see cref="RetroIO.Storage.Core.FileSystemCapabilities.SupportsExtendedAttributes"/> is true when the backend stores the
    /// property bag on the object itself, as an extended attribute of the host. It is false when the backend cannot, and the bag then lives in the .xat file
    /// (see <see cref="XatSidecar"/>), exactly as NDFS declares it. Every backend in this repository says false, because .NET has no portable extended attribute call.
    /// </returns>
    RetroIO.Storage.Core.FileSystemCapabilities GetAttributeCapabilities();

    /// <summary>
    /// Gets the property bag of a file or directory.
    /// </summary>
    /// <param name="path">
    /// The path of the object.
    /// </param>
    /// <returns>
    /// The property bag, or null when the object has none.
    /// </returns>
    /// <remarks>
    /// A backend that cannot store attributes on the object reads the .xat file with <see cref="XatSidecar.Read"/>. A backend with native attributes implements all four attribute members together.
    /// </remarks>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    IDictionary<string, object>? GetObjectProperties(ISecurityContext caller, string path);

    /// <summary>
    /// Sets the property bag of a file or directory. The bag replaces the bag that was there, and an empty bag removes it.
    /// </summary>
    /// <param name="path">
    /// The path of the object.
    /// </param>
    /// <param name="propertyBag">
    /// The properties to store.
    /// </param>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    void SetObjectProperties(ISecurityContext caller, string path, IDictionary<string, object> propertyBag);

    /// <summary>
    /// Moves the property bag of an object to the new path of the object, when it has one. Call it after the object itself was moved.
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
    void MoveObjectProperties(ISecurityContext caller, string fromPath, string toPath);

    /// <summary>
    /// Removes the property bag of an object, when it has one. Call it after the object itself was deleted.
    /// </summary>
    /// <param name="path">
    /// The path the object had.
    /// </param>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    void DeleteObjectProperties(ISecurityContext caller, string path);

    /// <summary>
    /// Tells whether a property can be stored for the file or folder at a path, so a caller can ask
    /// before it writes instead of trying and reading the refusal.
    /// </summary>
    /// <remarks>
    /// The answer belongs to the storage behind the path. The default reads
    /// <see cref="GetAttributeCapabilities"/>: a storage that keeps the properties on the object holds the
    /// keys it describes as changeable, and one that does not keeps every key in the .xat file. The file
    /// does not need to exist yet.
    /// </remarks>
    /// <param name="path">
    /// A path in the backend's own form.
    /// </param>
    /// <param name="propertyKey">
    /// The key of the property.
    /// </param>
    /// <returns>
    /// True when the storage has a place for the property.
    /// </returns>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    bool CanHoldProperty(ISecurityContext caller, string path, string propertyKey)
    {
        RetroIO.Storage.Core.FileSystemCapabilities capabilities = GetAttributeCapabilities();
        if (!capabilities.SupportsExtendedAttributes)
        {
            return true;
        }

        RetroIO.Storage.Core.OptionDescription? description = capabilities.Describe(propertyKey);
        return description != null && description.CanChange;
    }

    /// <summary>
    /// Gives the free and the total space of the storage that holds a path, when the storage knows it.
    /// </summary>
    /// <remarks>
    /// The answer belongs to the storage behind the path (a disk image, a server, a host drive), never to
    /// whatever drive this computer happens to run on. The default says "not known", which is the honest
    /// answer for a backend that cannot find out.
    /// </remarks>
    /// <param name="path">
    /// A path in the backend's own form.
    /// </param>
    /// <param name="freeBytes">
    /// The free space, in bytes.
    /// </param>
    /// <param name="totalBytes">
    /// The total space, in bytes.
    /// </param>
    /// <returns>
    /// True when both are known.
    /// </returns>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    bool TryGetSpace(ISecurityContext caller, string path, out long freeBytes, out long totalBytes)
    {
        freeBytes = 0;
        totalBytes = 0;
        return false;
    }
}
