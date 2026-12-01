//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using Azure.Identity;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Microsoft.Extensions.Logging;
using RetroIO.Server.Core.FileSystem;
using RetroIO.Storage.Core;

namespace RetroIO.Storage.Azure;

/// <summary>
/// Azure Blob Storage implementation of IFileSystemBackend
/// Maps virtual file paths to Azure Blob Storage with directory simulation
/// </summary>
public sealed class AzureBlobFileSystemBackend : IFileSystemBackend
{
    private readonly AzureBlobOptions _options;
    private readonly BlobContainerClient _containerClient;
    private readonly ILogger<AzureBlobFileSystemBackend> _logger;

    /// <summary>
    /// Creates the backend and its blob container client.
    /// </summary>
    /// <remarks>
    /// The client is created from the managed identity and the storage account URI when UseManagedIdentity is set, otherwise from the connection string. The container is created when CreateContainerIfNotExists is set, and the temporary cache directory is created.
    /// </remarks>
    /// <param name="options">
    /// The Azure blob settings.
    /// </param>
    /// <param name="logger">
    /// The logger for messages.
    /// </param>
    /// <exception cref="System.ArgumentNullException">
    /// Thrown when <paramref name="options"/> or <paramref name="logger"/> is null.
    /// </exception>
    /// <exception cref="System.InvalidOperationException">
    /// Thrown when the managed identity is used without a storage account URI, or when the connection string is used and it is empty.
    /// </exception>
    public AzureBlobFileSystemBackend(
        AzureBlobOptions options,
        ILogger<AzureBlobFileSystemBackend> logger)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        // Create blob service client
        BlobServiceClient blobServiceClient;

        if (_options.UseManagedIdentity)
        {
            if (string.IsNullOrEmpty(_options.StorageAccountUri))
                throw new InvalidOperationException("StorageAccountUri is required when using Managed Identity");

            _logger.LogInformation("Using Managed Identity for Azure Blob Storage authentication");
            blobServiceClient = new BlobServiceClient(
                new Uri(_options.StorageAccountUri),
                new DefaultAzureCredential());
        }
        else
        {
            if (string.IsNullOrEmpty(_options.ConnectionString))
                throw new InvalidOperationException("ConnectionString is required when not using Managed Identity");

            _logger.LogInformation("Using Connection String for Azure Blob Storage authentication");
            blobServiceClient = new BlobServiceClient(_options.ConnectionString);
        }

        // Get container client
        _containerClient = blobServiceClient.GetBlobContainerClient(_options.ContainerName);

        // Create container if needed
        if (_options.CreateContainerIfNotExists)
        {
            _containerClient.CreateIfNotExists();
            _logger.LogInformation("Azure Blob container '{Container}' ready", _options.ContainerName);
        }

        // Ensure temp cache directory exists
        Directory.CreateDirectory(_options.TempCacheDirectory);
        _logger.LogInformation("Temp cache directory: {TempDir}", _options.TempCacheDirectory);
    }

    /// <summary>
    /// Normalize path for Azure Blob Storage
    /// Removes leading slash and converts backslashes to forward slashes
    /// </summary>
    private string NormalizePath(string path)
    {
        if (string.IsNullOrEmpty(path) || path == "/")
            return string.Empty;

        return path.TrimStart('/').Replace('\\', '/');
    }

    /// <summary>
    /// Check if a directory exists by checking if any blobs have this prefix
    /// </summary>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    /// <param name="path">
    /// The path, in the backend's own form.
    /// </param>
    public bool DirectoryExists(ISecurityContext caller, string path)
    {
        var prefix = NormalizePath(path);

        // Root always exists
        if (string.IsNullOrEmpty(prefix))
            return true;

        // Add trailing slash to ensure we're looking for directory contents
        if (!prefix.EndsWith('/'))
            prefix += "/";

        try
        {
            // Check if any blobs exist with this prefix
            var blobs = _containerClient.GetBlobs(prefix: prefix).Take(1);
            var exists = blobs.Any();

            _logger.LogDebug("DirectoryExists('{Path}'): {Exists}", path, exists);
            return exists;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error checking if directory exists: {Path}", path);
            return false;
        }
    }

    /// <summary>
    /// Deletes a blob.
    /// </summary>
    /// <param name="path">
    /// The path of the blob to delete.
    /// </param>
    /// <exception cref="System.IO.FileNotFoundException">
    /// Thrown when there is no blob at <paramref name="path"/>.
    /// </exception>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    public void DeleteFile(ISecurityContext caller, string path)
    {
        var blobClient = _containerClient.GetBlobClient(NormalizePath(path));
        if (!blobClient.Exists())
            throw new FileNotFoundException("Blob not found.", path);

        blobClient.Delete();
    }

    /// <summary>
    /// Not supported: deleting a directory in blob storage is not written yet.
    /// </summary>
    /// <param name="path">
    /// The path of the directory. Ignored.
    /// </param>
    /// <exception cref="NotImplementedException">
    /// Always thrown: a blob container has no real directories, and deleting the marker blob of one is not written yet.
    /// </exception>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    public void DeleteDirectory(ISecurityContext caller, string path)
    {
        throw new NotImplementedException("Deleting a directory in blob storage is not implemented yet.");
    }

    /// <summary>
    /// Not supported: renaming a blob (copy, then delete) is not written yet.
    /// </summary>
    /// <param name="sourcePath">
    /// The path of the file or directory to move.
    /// </param>
    /// <param name="destinationPath">
    /// The new path.
    /// </param>
    /// <exception cref="NotImplementedException">
    /// Always thrown: a blob has no rename; copy and delete is not written yet.
    /// </exception>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    public void MoveFile(ISecurityContext caller, string sourcePath, string destinationPath)
    {
        throw new NotImplementedException("Renaming a blob (copy, then delete) is not implemented yet.");
    }

    /// <summary>
    /// Not supported: renaming a directory in blob storage is not written yet.
    /// </summary>
    /// <param name="sourcePath">
    /// The path of the file or directory to move.
    /// </param>
    /// <param name="destinationPath">
    /// The new path.
    /// </param>
    /// <exception cref="NotImplementedException">
    /// Always thrown: renaming a directory means renaming every blob under it, which is not written yet.
    /// </exception>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    public void MoveDirectory(ISecurityContext caller, string sourcePath, string destinationPath)
    {
        throw new NotImplementedException("Renaming a directory in blob storage is not implemented yet.");
    }

    /// <summary>
    /// Create a directory by writing a zero-byte marker blob.
    /// </summary>
    /// <remarks>
    /// Blob storage has no real directories — a directory "exists" when a blob with its prefix
    /// exists. Writing an empty marker blob named <c>dir/.keep</c> makes an otherwise-empty
    /// directory visible to <see cref="DirectoryExists"/>.
    /// </remarks>
    /// <param name="path">
    /// The directory path to create.
    /// </param>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    public void CreateDirectory(ISecurityContext caller, string path)
    {
        var prefix = NormalizePath(path);
        if (string.IsNullOrEmpty(prefix))
            return;

        if (!prefix.EndsWith('/'))
            prefix += "/";

        string markerName = prefix + ".keep";
        try
        {
            var blobClient = _containerClient.GetBlobClient(markerName);
            using MemoryStream empty = new MemoryStream(Array.Empty<byte>());
            blobClient.Upload(empty, overwrite: true);
            _logger.LogDebug("CreateDirectory('{Path}') wrote marker {Marker}", path, markerName);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating directory: {Path}", path);
        }
    }

    /// <summary>
    /// Check if a file exists (as a blob)
    /// </summary>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    /// <param name="path">
    /// The path, in the backend's own form.
    /// </param>
    public bool FileExists(ISecurityContext caller, string path)
    {
        var blobName = NormalizePath(path);

        if (string.IsNullOrEmpty(blobName))
            return false;

        try
        {
            var blobClient = _containerClient.GetBlobClient(blobName);
            var exists = blobClient.Exists();

            _logger.LogDebug("FileExists('{Path}'): {Exists}", path, exists);
            return exists;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error checking if file exists: {Path}", path);
            return false;
        }
    }

    /// <summary>
    /// Enumerate all file system entries in a directory
    /// Returns both files (blobs) and subdirectories (prefixes)
    /// </summary>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    /// <param name="path">
    /// The path, in the backend's own form.
    /// </param>
    public IEnumerable<string> EnumerateFileSystemEntries(ISecurityContext caller, string path)
    {
        var prefix = NormalizePath(path);

        if (!string.IsNullOrEmpty(prefix))
            prefix += "/";

        _logger.LogDebug("EnumerateFileSystemEntries('{Path}') with prefix '{Prefix}'", path, prefix);

        var results = _containerClient.GetBlobsByHierarchy(
            delimiter: "/",
            prefix: prefix);

        var entries = new List<string>();

        foreach (var item in results)
        {
            if (item.IsPrefix)
            {
                // Virtual directory (common prefix)
                var dirPath = "/" + item.Prefix.TrimEnd('/');
                entries.Add(dirPath);
                _logger.LogTrace("  Found directory: {Dir}", dirPath);
            }
            else if (item.IsBlob)
            {
                // Actual blob (file)
                var filePath = "/" + item.Blob.Name;
                entries.Add(filePath);
                _logger.LogTrace("  Found file: {File}", filePath);
            }
        }

        _logger.LogDebug("EnumerateFileSystemEntries('{Path}'): Found {Count} entries", path, entries.Count);
        return entries;
    }

    /// <summary>
    /// Get the file name from a path (local operation)
    /// </summary>
    public string GetFileName(string path)
    {
        return Path.GetFileName(path);
    }

    /// <summary>
    /// Determine if a path represents a directory
    /// Checks if path exists as a prefix (has child blobs)
    /// </summary>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    /// <param name="path">
    /// The path, in the backend's own form.
    /// </param>
    public bool IsDirectory(ISecurityContext caller, string path)
    {
        var prefix = NormalizePath(path);

        // Root is always a directory
        if (string.IsNullOrEmpty(prefix))
            return true;

        // Check if it's a virtual directory (has children)
        if (!prefix.EndsWith('/'))
            prefix += "/";

        try
        {
            var hasChildren = _containerClient.GetBlobs(prefix: prefix).Take(1).Any();
            _logger.LogDebug("IsDirectory('{Path}'): {IsDir}", path, hasChildren);
            return hasChildren;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error checking if path is directory: {Path}", path);
            return false;
        }
    }

    /// <summary>
    /// Get the length and times of a file from the blob properties
    /// </summary>
    /// <param name="caller">
    /// Who is asking: the user of the session the call is made for. It is passed on to every storage
    /// behind this one; no rights are checked with it yet.
    /// </param>
    /// <param name="path">
    /// The path, in the backend's own form.
    /// </param>
    public BackendFileInfo? GetFileInfo(ISecurityContext caller, string path)
    {
        var blobName = NormalizePath(path);

        if (string.IsNullOrEmpty(blobName))
            return null;

        try
        {
            var blobClient = _containerClient.GetBlobClient(blobName);

            if (!blobClient.Exists())
                return null;

            var properties = blobClient.GetProperties();

            _logger.LogDebug("GetFileInfo('{Path}'): Size={Size}, LastModified={Modified}",
                path, properties.Value.ContentLength, properties.Value.LastModified);

            // The blob properties carry the real length and times. A blob has no access time.
            return new BackendFileInfo(
                properties.Value.ContentLength,
                properties.Value.CreatedOn.UtcDateTime,
                properties.Value.LastModified.UtcDateTime,
                null);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting file info: {Path}", path);
            return null;
        }
    }

    /// <summary>
    /// Open a file stream
    /// Downloads blob to temp file for reading, creates temp file for writing
    /// Upload occurs when stream is disposed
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
    public FileStream OpenFile(ISecurityContext caller, string path, FileMode mode, FileAccess access)
    {
        var blobName = NormalizePath(path);
        var blobClient = _containerClient.GetBlobClient(blobName);
        var tempFile = Path.Combine(_options.TempCacheDirectory, $"{Guid.NewGuid()}.tmp");

        _logger.LogInformation("OpenFile('{Path}', Mode={Mode}, Access={Access})", path, mode, access);

        try
        {
            // Download existing blob to temp file if opening for read or append
            if ((mode == FileMode.Open || mode == FileMode.OpenOrCreate || mode == FileMode.Append) &&
                (access == FileAccess.Read || access == FileAccess.ReadWrite))
            {
                if (blobClient.Exists())
                {
                    _logger.LogDebug("Downloading blob {BlobName} to temp file {TempFile}", blobName, tempFile);
                    blobClient.DownloadTo(tempFile);
                }
                else if (mode == FileMode.Open)
                {
                    throw new FileNotFoundException($"Blob not found: {blobName}", path);
                }
            }

            // Open temp file with specified mode and access
            var fileStream = File.Open(tempFile, mode, access);

            // Wrap in AzureBlobFileStream for upload-on-close behavior
            var azureStream = new AzureBlobFileStream(fileStream, blobClient, tempFile, access, _logger);

            _logger.LogDebug("Opened temp file {TempFile} for blob {BlobName}", tempFile, blobName);

            return azureStream;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error opening file: {Path}", path);

            // Clean up temp file on error
            if (File.Exists(tempFile))
            {
                try { File.Delete(tempFile); } catch { }
            }

            throw;
        }
    }

    /// <summary>
    /// Replaces the whole content of a file with one blob upload that replaces the whole blob.
    /// </summary>
    /// <remarks>
    /// A single upload of a block blob is one step in Azure: a reader gets the old blob until the new
    /// one is complete, then the new one, never a half-written blob. The bytes go straight from memory,
    /// with no temporary file. The old way (<see cref="OpenFile"/> with <see cref="FileMode.Create"/>)
    /// wrote a temporary file and uploaded it when the stream closed, so a write that failed half way
    /// still uploaded the half it had.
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
    public void WriteWholeFile(ISecurityContext caller, string path, ReadOnlySpan<byte> content)
    {
        BlobClient blobClient = _containerClient.GetBlobClient(NormalizePath(path));
        using MemoryStream bytes = new MemoryStream(content.ToArray(), false);
        blobClient.Upload(bytes, overwrite: true);
    }

    /// <summary>
    /// Get the full path (normalized)
    /// </summary>
    public string GetFullPath(string path)
    {
        // Normalize to Azure blob path format
        var normalized = NormalizePath(path);
        return "/" + normalized;
    }

    /// <summary>
    /// Combine path segments
    /// </summary>
    public string CombinePath(params string[] paths)
    {
        if (paths == null || paths.Length == 0)
            return "/";

        // Use Path.Combine then normalize to forward slashes
        var combined = Path.Combine(paths);
        return combined.Replace('\\', '/');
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
