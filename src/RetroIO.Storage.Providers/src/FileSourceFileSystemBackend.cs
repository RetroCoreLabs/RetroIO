//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using RetroIO.Server.Core.FileSystem;
using RetroIO.Storage.Core;
using RetroIO.Storage.Core.FileSources;

namespace RetroIO.Storage.Providers;

/// <summary>
/// Lets a file server (TNFS, Econet, the COSMOS file server) serve any <see cref="IFileSource"/>:
/// a disk image, a host folder, an FTP or SFTP server, Azure.
/// </summary>
/// <remarks>
/// <para><b>Why it exists</b></para>
/// The servers are written against <see cref="IFileSystemBackend"/>, which works in host paths and
/// hands out a <see cref="FileStream"/>. This class is the one bridge from that to a file source
/// (FILE-SOURCES.md step 6), and replaces the bridge that went through the VFS address strings.
/// <para><b>Paths</b></para>
/// A host path at or under the root given to the constructor maps to the same place under the
/// source's top folder. Any other path is taken as a source path already.
/// <para><b>Streams</b></para>
/// A read copies the file into a temporary file first, because a server may seek; the temporary
/// file is deleted when the stream closes. A write goes to a temporary file and is sent to the
/// source when the stream closes. Files larger than the size cap are refused rather than half read.
/// <para><b>Properties</b></para>
/// A source that holds properties (its <see cref="FileSourceDescription.Properties"/> names keys)
/// keeps them on the file. One that does not keeps them in the .xat side file beside it, by the one
/// rule in <see cref="SideFile"/>.
/// <para><b>Errors</b></para>
/// A <see cref="FileSourceException"/> becomes the .NET exception the servers already handle, with
/// <see cref="FileSourceException.ToIoException"/>.
/// </remarks>
public sealed class FileSourceFileSystemBackend : IFileSystemBackend
{
    private readonly IFileSource _source;
    private readonly string _hostRoot;
    private readonly string _tempFolder;
    private readonly long _maxBytes;
    private readonly FileSystemCapabilities _properties;
    private readonly bool _holdsProperties;
    private readonly bool _readOnly;

    /// <summary>
    /// Creates the bridge over one source.
    /// </summary>
    /// <param name="source">
    /// The source to serve. It stays owned by the caller.
    /// </param>
    /// <param name="hostRoot">
    /// The host path the server uses for the source's top folder.
    /// </param>
    /// <param name="tempFolder">
    /// Where the temporary copies of open files are kept. It is made when missing.
    /// </param>
    /// <param name="maxBytes">
    /// The largest file a stream is opened for.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="source"/> or <paramref name="tempFolder"/> is null.
    /// </exception>
    public FileSourceFileSystemBackend(IFileSource source, string hostRoot, string tempFolder, long maxBytes = 16L * 1024 * 1024)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _hostRoot = (hostRoot ?? string.Empty).Replace('\\', '/').TrimEnd('/');
        _tempFolder = tempFolder ?? throw new ArgumentNullException(nameof(tempFolder));
        _maxBytes = maxBytes;
        _properties = source.Describe().Properties;
        _holdsProperties = _properties.SupportsExtendedAttributes && _properties.SupportedPropertyKeys.Length > 0;
        _readOnly = source.Describe().IsReadOnly;
        Directory.CreateDirectory(_tempFolder);
    }

    /// <inheritdoc/>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    /// <param name="path">
    /// The path, in the backend's own form.
    /// </param>
    public bool DirectoryExists(ISecurityContext caller, string path)
    {
        FileMetadata? entry = Entry(path);
        return entry != null && entry.IsDirectory;
    }

    /// <inheritdoc/>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    /// <param name="path">
    /// The path, in the backend's own form.
    /// </param>
    public bool FileExists(ISecurityContext caller, string path)
    {
        FileMetadata? entry = Entry(path);
        return entry != null && !entry.IsDirectory;
    }

    /// <inheritdoc/>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    /// <param name="path">
    /// The path, in the backend's own form.
    /// </param>
    public bool IsDirectory(ISecurityContext caller, string path) => DirectoryExists(caller, path);

    /// <inheritdoc/>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    /// <param name="path">
    /// The path, in the backend's own form.
    /// </param>
    public void CreateDirectory(ISecurityContext caller, string path) => Run(_source.CreateFolderAsync(ToSource(path)));

    /// <inheritdoc/>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    /// <param name="path">
    /// The path, in the backend's own form.
    /// </param>
    public void DeleteFile(ISecurityContext caller, string path) => Run(_source.DeleteAsync(ToSource(path)));

    /// <inheritdoc/>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    /// <param name="path">
    /// The path, in the backend's own form.
    /// </param>
    public void DeleteDirectory(ISecurityContext caller, string path) => Run(_source.DeleteFolderAsync(ToSource(path)));

    /// <inheritdoc/>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    /// <param name="sourcePath">
    /// The path to move from.
    /// </param>
    /// <param name="destinationPath">
    /// The path to move to.
    /// </param>
    public void MoveFile(ISecurityContext caller, string sourcePath, string destinationPath) => Run(_source.RenameAsync(ToSource(sourcePath), ToSource(destinationPath)));

    /// <inheritdoc/>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    /// <param name="sourcePath">
    /// The path to move from.
    /// </param>
    /// <param name="destinationPath">
    /// The path to move to.
    /// </param>
    public void MoveDirectory(ISecurityContext caller, string sourcePath, string destinationPath) => Run(_source.RenameAsync(ToSource(sourcePath), ToSource(destinationPath)));

    /// <inheritdoc/>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    /// <param name="path">
    /// The path, in the backend's own form.
    /// </param>
    public IEnumerable<string> EnumerateFileSystemEntries(ISecurityContext caller, string path)
    {
        IReadOnlyList<FileMetadata> entries = Run(_source.ListAsync(ToSource(path)));
        string[] result = new string[entries.Count];
        for (int i = 0; i < entries.Count; i++)
        {
            result[i] = CombinePath(path, entries[i].Name);
        }

        return result;
    }

    /// <inheritdoc/>
    public string GetFileName(string path)
    {
        string p = path.Replace('\\', '/').TrimEnd('/');
        int slash = p.LastIndexOf('/');
        return slash < 0 ? p : p.Substring(slash + 1);
    }

    /// <inheritdoc/>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    /// <param name="path">
    /// The path, in the backend's own form.
    /// </param>
    public BackendFileInfo? GetFileInfo(ISecurityContext caller, string path)
    {
        FileMetadata? entry = Entry(path);
        if (entry == null || entry.IsDirectory)
        {
            return null;
        }

        return new BackendFileInfo(
            entry.Size,
            entry.CreatedTime.HasValue ? entry.CreatedTime.Value.ToUniversalTime() : null,
            entry.ModifiedTime.HasValue ? entry.ModifiedTime.Value.ToUniversalTime() : null,
            null);
    }

    /// <inheritdoc/>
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
    public FileStream OpenFile(ISecurityContext caller, string path, FileMode mode, FileAccess access)
    {
        string sourcePath = ToSource(path);
        bool write = access != FileAccess.Read || mode != FileMode.Open;
        FileMetadata? entry = Entry(path);
        if (!write)
        {
            if (entry == null || entry.IsDirectory)
            {
                throw new FileNotFoundException("There is no file " + sourcePath + ".", path);
            }

            string readCopy = CopyOut(sourcePath, entry);
            return new FileStream(readCopy, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.DeleteOnClose);
        }

        // A read-only source refuses the write when the file is opened, so the server can answer the
        // client's open with the reason; sending at close would come after the client was told yes.
        if (_readOnly)
        {
            throw new UnauthorizedAccessException("The source is read-only: " + sourcePath + " cannot be written.");
        }

        if (mode == FileMode.CreateNew && entry != null)
        {
            throw new IOException("The file " + sourcePath + " is already there.");
        }

        if ((mode == FileMode.Open || mode == FileMode.Truncate) && entry == null)
        {
            throw new FileNotFoundException("There is no file " + sourcePath + ".", path);
        }

        bool keep = entry != null && !entry.IsDirectory && (mode == FileMode.Open || mode == FileMode.OpenOrCreate || mode == FileMode.Append);
        string temp = keep ? CopyOut(sourcePath, entry!) : NewTemp();
        if (!keep)
        {
            using (new FileStream(temp, FileMode.Create, FileAccess.Write))
            {
            }
        }

        return new WriteBackStream(temp, this, sourcePath, mode == FileMode.Append);
    }

    /// <inheritdoc/>
    public string GetFullPath(string path) => HostPathResolver.Resolve(path, _hostRoot);

    /// <inheritdoc/>
    public string CombinePath(params string[] paths)
    {
        if (paths == null || paths.Length == 0)
        {
            return string.Empty;
        }

        string combined = paths[0].Replace('\\', '/').TrimEnd('/');
        for (int i = 1; i < paths.Length; i++)
        {
            string segment = paths[i].Replace('\\', '/').Trim('/');
            if (segment.Length != 0)
            {
                combined = combined.Length == 0 ? segment : combined + "/" + segment;
            }
        }

        return combined;
    }

    /// <inheritdoc/>
    public FileSystemCapabilities GetAttributeCapabilities() => _holdsProperties ? _properties : FileSystemCapabilities.Basic;

    /// <summary>
    /// Gives the source's own free and total space, from its description.
    /// </summary>
    /// <param name="path">
    /// Any path served from the source; the whole source has one answer.
    /// </param>
    /// <param name="freeBytes">
    /// The free space, in bytes.
    /// </param>
    /// <param name="totalBytes">
    /// The total space, in bytes.
    /// </param>
    /// <returns>
    /// True when the source gives both.
    /// </returns>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    public bool TryGetSpace(ISecurityContext caller, string path, out long freeBytes, out long totalBytes)
    {
        FileSourceDescription d = _source.Describe();
        freeBytes = d.FreeBytes ?? 0;
        totalBytes = d.TotalBytes ?? 0;
        return d.FreeBytes.HasValue && d.TotalBytes.HasValue;
    }

    /// <inheritdoc/>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    /// <param name="path">
    /// The path, in the backend's own form.
    /// </param>
    public IDictionary<string, object>? GetObjectProperties(ISecurityContext caller, string path)
    {
        if (!_holdsProperties)
        {
            return XatSidecar.Read(this, caller, path);
        }

        IReadOnlyDictionary<string, string> text;
        try
        {
            text = _source.GetPropertiesAsync(ToSource(path)).GetAwaiter().GetResult();
        }
        catch (FileSourceException missing) when (missing.Error == FileSourceError.NotFound && DirectoryExists(caller, path))
        {
            // A folder the source keeps no properties for, such as a user folder on a SINTRAN pack:
            // the object has none, which is null, not a missing file.
            return null;
        }
        catch (FileSourceException failed)
        {
            throw failed.ToIoException();
        }

        Dictionary<string, object> bag = new Dictionary<string, object>(StringComparer.Ordinal);
        using IEnumerator<KeyValuePair<string, string>> e = text.GetEnumerator();
        while (e.MoveNext())
        {
            bag[e.Current.Key] = e.Current.Value;
        }

        return bag;
    }

    /// <inheritdoc/>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    /// <param name="path">
    /// The path, in the backend's own form.
    /// </param>
    /// <param name="propertyBag">
    /// The properties to store.
    /// </param>
    public void SetObjectProperties(ISecurityContext caller, string path, IDictionary<string, object> propertyBag)
    {
        if (!_holdsProperties)
        {
            XatSidecar.Write(this, caller, path, propertyBag);
            return;
        }

        Dictionary<string, string> changes = new Dictionary<string, string>(StringComparer.Ordinal);
        using (IEnumerator<KeyValuePair<string, object>> e = propertyBag.GetEnumerator())
        {
            while (e.MoveNext())
            {
                changes[e.Current.Key] = AsText(e.Current.Value);
            }
        }

        Run(_source.SetPropertiesAsync(ToSource(path), changes));
    }

    /// <inheritdoc/>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    /// <param name="fromPath">
    /// The path the object had.
    /// </param>
    /// <param name="toPath">
    /// The path the object has now.
    /// </param>
    public void MoveObjectProperties(ISecurityContext caller, string fromPath, string toPath)
    {
        // A source that holds properties moves them with the file itself.
        if (!_holdsProperties)
        {
            XatSidecar.Move(this, caller, fromPath, toPath);
        }
    }

    /// <inheritdoc/>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    /// <param name="path">
    /// The path, in the backend's own form.
    /// </param>
    public void DeleteObjectProperties(ISecurityContext caller, string path)
    {
        // A source that holds properties drops them with the file itself.
        if (!_holdsProperties)
        {
            XatSidecar.Delete(this, caller, path);
        }
    }

    private static string AsText(object? value) => value switch
    {
        null => string.Empty,
        bool b => b ? "true" : "false",
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty,
    };

    private static void Run(Task task)
    {
        try
        {
            task.GetAwaiter().GetResult();
        }
        catch (FileSourceException e)
        {
            throw e.ToIoException();
        }
    }

    private static T Run<T>(Task<T> task)
    {
        try
        {
            return task.GetAwaiter().GetResult();
        }
        catch (FileSourceException e)
        {
            throw e.ToIoException();
        }
    }

    private FileMetadata? Entry(string path) => Run(_source.GetEntryAsync(ToSource(path)));

    private string NewTemp() => Path.Combine(_tempFolder, "source_" + Guid.NewGuid().ToString("N") + ".tmp");

    private string CopyOut(string sourcePath, FileMetadata entry)
    {
        if (entry.Size > _maxBytes)
        {
            throw new NotSupportedException("The file " + sourcePath + " is " + entry.Size + " bytes, more than the " + _maxBytes + " a server opens.");
        }

        string temp = NewTemp();
        Stream from = Run(_source.OpenReadAsync(sourcePath));
        using (from)
        using (FileStream to = new FileStream(temp, FileMode.Create, FileAccess.Write))
        {
            // The explicit buffer size keeps CopyTo from asking the source stream for its length,
            // which some network streams cannot give.
            from.CopyTo(to, 81920);
        }

        return temp;
    }

    private void Send(string sourcePath, string temp)
    {
        using FileStream content = new FileStream(temp, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.DeleteOnClose);
        Run(_source.WriteAsync(sourcePath, content));
    }

    private string ToSource(string hostPath)
    {
        string p = (hostPath ?? string.Empty).Replace('\\', '/');
        if (_hostRoot.Length != 0 && string.Equals(p.TrimEnd('/'), _hostRoot, StringComparison.OrdinalIgnoreCase))
        {
            return "/";
        }

        if (_hostRoot.Length != 0 && p.StartsWith(_hostRoot + "/", StringComparison.OrdinalIgnoreCase))
        {
            return p.Substring(_hostRoot.Length);
        }

        return p.StartsWith('/') ? p : "/" + p;
    }

    /// <summary>
    /// A temporary file that is sent to the source when it closes.
    /// </summary>
    private sealed class WriteBackStream : FileStream
    {
        private readonly FileSourceFileSystemBackend _owner;
        private readonly string _sourcePath;
        private readonly string _temp;
        private bool _sent;

        public WriteBackStream(string temp, FileSourceFileSystemBackend owner, string sourcePath, bool append)
            : base(temp, FileMode.Open, FileAccess.ReadWrite, FileShare.None)
        {
            _owner = owner;
            _sourcePath = sourcePath;
            _temp = temp;
            if (append)
            {
                Seek(0, SeekOrigin.End);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_sent)
            {
                _sent = true;
                Flush();
                base.Dispose(true);

                // The temporary file is deleted by Send, also when the source refuses the write;
                // a refusal is then thrown to the server, never dropped.
                _owner.Send(_sourcePath, _temp);
                return;
            }

            base.Dispose(disposing);
        }
    }
}
