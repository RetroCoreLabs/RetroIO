//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using RetroIO.Storage.Core;

namespace RetroIO.Server.Core.FileSystem;

/// <summary>
/// Real file system backend implementation using System.IO.
/// </summary>
public sealed class LocalFileSystemBackend : IFileSystemBackend
{
    // True: an open file may also be opened by others (a file being written can still be read, and the
    // other way round), as the COSMOS file server has always opened its local files. False: the plain
    // File.Open sharing (none), which every other user of this backend has always had.
    private readonly bool _shareOpenFiles;

    // How long a folder move or an open waits for a file another program holds for a moment, and how often it tries.
    private const int RetryMilliseconds = 2000;
    private const int RetryStepMilliseconds = 20;

    /// <summary>
    /// Initialises the backend with the plain sharing of <see cref="File.Open(string, FileMode, FileAccess)"/>:
    /// a file open here cannot be opened again until it is closed.
    /// </summary>
    public LocalFileSystemBackend()
        : this(false)
    {
    }

    /// <summary>
    /// Initialises the backend, choosing how open files are shared.
    /// </summary>
    /// <param name="shareOpenFiles">
    /// True to let a file be opened again while it is open: a file opened for reading may still be
    /// written, and a file opened for writing may still be read. This is how the COSMOS file server has
    /// always opened its local files, so two conversations can read a file while a third writes it.
    /// False for the plain sharing (none).
    /// </param>
    public LocalFileSystemBackend(bool shareOpenFiles)
    {
        _shareOpenFiles = shareOpenFiles;
    }
    /// <summary>
    /// Checks whether a directory exists, using <see cref="Directory.Exists"/>.
    /// </summary>
    /// <param name="path">
    /// The directory path to check.
    /// </param>
    /// <returns>
    /// <c>true</c> when the directory exists; otherwise <c>false</c>.
    /// </returns>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    public bool DirectoryExists(ISecurityContext caller, string path) => Directory.Exists(path);

    /// <summary>
    /// Creates a directory, including any missing parent directories, using
    /// <see cref="Directory.CreateDirectory(string)"/>. Does nothing if it already exists.
    /// </summary>
    /// <remarks>
    /// Errors from <see cref="Directory.CreateDirectory(string)"/> pass through to the caller.
    /// </remarks>
    /// <param name="path">
    /// The directory path to create.
    /// </param>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    public void CreateDirectory(ISecurityContext caller, string path) => Directory.CreateDirectory(path);

    /// <summary>
    /// Deletes a file from the local disk.
    /// </summary>
    /// <param name="path">
    /// The path of the file to delete.
    /// </param>
    /// <exception cref="System.IO.FileNotFoundException">
    /// Thrown when there is no file at <paramref name="path"/>. <c>File.Delete</c> does nothing for a missing file, so the check is made first.
    /// </exception>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    public void DeleteFile(ISecurityContext caller, string path)
    {
        // File.Delete does nothing for a missing file; the interface promises FileNotFoundException.
        if (!File.Exists(path))
            throw new FileNotFoundException("File not found.", path);

        File.Delete(path);
    }

    /// <summary>
    /// Deletes an empty directory from the local disk. The directory is not deleted recursively.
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
    public void DeleteDirectory(ISecurityContext caller, string path) => Directory.Delete(path, recursive: false);

    /// <summary>
    /// Moves or renames a file on the local disk, with <c>File.Move</c>.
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
    public void MoveFile(ISecurityContext caller, string sourcePath, string destinationPath) => File.Move(sourcePath, destinationPath);

    /// <summary>
    /// Moves or renames a directory together with everything in it, on the local disk, with <c>Directory.Move</c>.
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
    /// <remarks>
    /// On Windows the virus scanner or the search indexer opens a newly written file for a moment. While it is
    /// open, a move of its folder is refused with IOException "Access to the path ... is denied" (error 5),
    /// measured 2026-12-18 (<c>LocalMoveWhileHeldTests</c>, and run 6 of 40 of
    /// <c>StorageLayoutMoveTests.Apply_MakesTheMoves_AndLeavesTheSharedUserFolder</c>). The move is tried again every
    /// 20 ms for up to 2 s on errors 5, 32 (sharing) and 33 (lock); after that the original error is thrown unchanged.
    /// </remarks>
    public void MoveDirectory(ISecurityContext caller, string sourcePath, string destinationPath)
    {
        long giveUpAt = Environment.TickCount64 + RetryMilliseconds;
        while (true)
        {
            try
            {
                Directory.Move(sourcePath, destinationPath);
                return;
            }
            catch (IOException ex) when (IsHeldForAMoment(ex) && Environment.TickCount64 < giveUpAt)
            {
                Thread.Sleep(RetryStepMilliseconds);
            }
        }
    }

    /// <summary>
    /// Tells whether an error is one a scanner or indexer holding a file for a moment gives: access denied (5),
    /// sharing violation (32) or lock violation (33), from the low 16 bits of the HResult.
    /// </summary>
    /// <param name="ex">
    /// The error the move gave.
    /// </param>
    /// <returns>
    /// True when the error is one of the three, so the move is worth trying again.
    /// </returns>
    private static bool IsHeldForAMoment(IOException ex)
    {
        int code = ex.HResult & 0xFFFF;
        return code == 5 || code == 32 || code == 33;
    }

    /// <summary>
    /// Checks whether a file exists, using <see cref="File.Exists"/>.
    /// </summary>
    /// <param name="path">
    /// The file path to check.
    /// </param>
    /// <returns>
    /// <c>true</c> when the file exists; otherwise <c>false</c>.
    /// </returns>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    public bool FileExists(ISecurityContext caller, string path) => File.Exists(path);

    /// <summary>
    /// Enumerates all files and directories in a directory, using
    /// <see cref="Directory.EnumerateFileSystemEntries(string)"/>.
    /// </summary>
    /// <remarks>
    /// Errors from <see cref="Directory.EnumerateFileSystemEntries(string)"/> pass through to the caller.
    /// </remarks>
    /// <param name="path">
    /// The directory path.
    /// </param>
    /// <returns>
    /// The full paths of the entries.
    /// </returns>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    public IEnumerable<string> EnumerateFileSystemEntries(ISecurityContext caller, string path)
        => Directory.EnumerateFileSystemEntries(path);

    /// <summary>
    /// Gets the file name from a path, using <see cref="Path.GetFileName(string)"/>.
    /// </summary>
    /// <param name="path">
    /// The path.
    /// </param>
    /// <returns>
    /// The part after the last directory separator.
    /// </returns>
    public string GetFileName(string path) => Path.GetFileName(path);

    /// <summary>
    /// Determines whether a path is an existing directory, using <see cref="Directory.Exists"/>.
    /// </summary>
    /// <param name="path">
    /// The path to check.
    /// </param>
    /// <returns>
    /// <c>true</c> when the path is an existing directory; otherwise <c>false</c>.
    /// </returns>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    public bool IsDirectory(ISecurityContext caller, string path) => Directory.Exists(path);

    /// <summary>
    /// Gets the length and times of a file.
    /// </summary>
    /// <param name="path">
    /// The file path.
    /// </param>
    /// <returns>
    /// The length and times of the file, or <c>null</c> when there is no file at <paramref name="path"/>:
    /// the path is a directory, does not exist, or is not a valid path (for example null or empty).
    /// </returns>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    public BackendFileInfo? GetFileInfo(ISecurityContext caller, string path)
    {
        try
        {
            FileInfo info = new FileInfo(path);
            if (!info.Exists)
                return null;

            return new BackendFileInfo(info.Length, info.CreationTimeUtc, info.LastWriteTimeUtc, info.LastAccessTimeUtc);
        }
        catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
        {
            // Not a valid path, so there is no file there.
            return null;
        }
    }

    /// <summary>
    /// Opens a file stream, using <see cref="File.Open(string, FileMode, FileAccess)"/>.
    /// </summary>
    /// <remarks>
    /// On Windows the virus scanner or the search indexer opens a newly written file for a moment, and the open fails with error
    /// 32 (sharing) or 33 (lock). It is tried again every 20 ms for up to 2 s. A file that another user has open gives the
    /// same error, so that one comes up to 2 s later. Every error passes through to the caller unchanged.
    /// </remarks>
    /// <param name="path">
    /// The file path.
    /// </param>
    /// <param name="mode">
    /// How to open or create the file.
    /// </param>
    /// <param name="access">
    /// The access wanted.
    /// </param>
    /// <returns>
    /// The opened stream.
    /// </returns>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    public FileStream OpenFile(ISecurityContext caller, string path, FileMode mode, FileAccess access)
    {
        // Shared: a reader lets others write; a writer lets others read. Not shared: as File.Open does it.
        FileShare share = !_shareOpenFiles ? FileShare.None : (access & FileAccess.Write) != 0 ? FileShare.Read : FileShare.ReadWrite;
        long giveUpAt = Environment.TickCount64 + RetryMilliseconds;
        while (true)
        {
            try
            {
                return new FileStream(path, mode, access, share);
            }
            catch (IOException ex) when ((ex.HResult & 0xFFFF) is 32 or 33 && Environment.TickCount64 < giveUpAt)
            {
                Thread.Sleep(RetryStepMilliseconds);
            }
        }
    }

    /// <summary>
    /// Replaces the whole content of a file in one step: the bytes go to a temporary file in the same
    /// folder (the file name followed by <c>.tmp</c>), which is then renamed over the old file with
    /// <see cref="File.Move(string, string, bool)"/>. The rename replaces the file in one step (on
    /// Windows a replacing move, on Linux and macOS <c>rename</c>), so a reader sees either the old
    /// content or the new, never an empty or half-written file.
    /// </summary>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    /// <param name="path">
    /// The file path.
    /// </param>
    /// <param name="content">
    /// The new content of the file.
    /// </param>
    public void WriteWholeFile(ISecurityContext caller, string path, ReadOnlySpan<byte> content)
    {
        // The temporary file lies in the same folder, so the rename never crosses a drive and stays one step.
        string temporaryPath = path + ".tmp";
        try
        {
            using (FileStream stream = new FileStream(temporaryPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                stream.Write(content);
                stream.Flush(true);
            }

            File.Move(temporaryPath, path, true);
        }
        catch
        {
            // The old file is untouched when anything above fails; only the temporary file is taken away.
            // The failure itself goes on to the caller.
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);

            throw;
        }
    }

    /// <summary>
    /// Gets the full, absolute path, using <see cref="Path.GetFullPath(string)"/>.
    /// </summary>
    /// <param name="path">
    /// The path to resolve.
    /// </param>
    /// <returns>
    /// The absolute path.
    /// </returns>
    public string GetFullPath(string path) => Path.GetFullPath(path);

    /// <summary>
    /// Gives the free and total space of the host drive that holds the path.
    /// </summary>
    /// <param name="path">
    /// A folder on this computer.
    /// </param>
    /// <param name="freeBytes">
    /// The space free to this user, in bytes.
    /// </param>
    /// <param name="totalBytes">
    /// The drive's size, in bytes.
    /// </param>
    /// <returns>
    /// True when the folder is there and its drive is ready.
    /// </returns>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    public bool TryGetSpace(ISecurityContext caller, string path, out long freeBytes, out long totalBytes)
    {
        freeBytes = 0;
        totalBytes = 0;
        string full = Path.GetFullPath(path);
        string? root = Path.GetPathRoot(full);
        if (string.IsNullOrEmpty(root) || !Directory.Exists(full))
        {
            return false;
        }

        DriveInfo drive = new DriveInfo(root);
        if (!drive.IsReady)
        {
            return false;
        }

        freeBytes = drive.AvailableFreeSpace;
        totalBytes = drive.TotalSize;
        return true;
    }

    /// <summary>
    /// Combines path segments, using <see cref="Path.Combine(string[])"/>.
    /// </summary>
    /// <param name="paths">
    /// The path segments.
    /// </param>
    /// <returns>
    /// The combined path.
    /// </returns>
    public string CombinePath(params string[] paths) => Path.Combine(paths);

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
