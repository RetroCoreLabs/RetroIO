//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using RetroIO.Storage.Azure;
using RetroIO.Storage.Core.FileSources;
using RetroIO.Storage.Providers.FileSources;

namespace RetroIO.Server.Hosting;

/// <summary>
/// The storage the FileSystem:Backend setting chose (this computer's disk or an Azure blob
/// container), handed to a server as the file source it serves its root folder from.
/// </summary>
/// <remarks>
/// <para>
/// A server is set up with a root folder (the TNFS root, the Econet root). On this computer's disk
/// the source is that folder itself, and the server serves its top folder <c>/</c>. In an Azure
/// container the source is the whole container and the server serves the root as a folder in it,
/// named the way the Azure storage has always named it: the root path with its backslashes made
/// into slashes, so the blobs a server wrote before are found again.
/// </para>
/// </remarks>
public sealed class ServedStorage
{
    private readonly AzureBlobOptions? _azure;

    /// <summary>
    /// Initializes a new instance of the <see cref="ServedStorage"/> class.
    /// </summary>
    /// <param name="azure">
    /// The Azure container to serve from, or null for this computer's disk.
    /// </param>
    public ServedStorage(AzureBlobOptions? azure)
    {
        _azure = azure;
    }

    /// <summary>
    /// Gets a value indicating whether the storage is an Azure blob container.
    /// </summary>
    public bool IsAzure => _azure != null;

    /// <summary>
    /// Finds the storage that <see cref="RetroServerHostingExtensions.AddRetroFileSystemBackend"/>
    /// put in a service collection.
    /// </summary>
    /// <param name="services">
    /// The service collection.
    /// </param>
    /// <returns>
    /// The storage.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the storage was not added first.
    /// </exception>
    public static ServedStorage From(Microsoft.Extensions.DependencyInjection.IServiceCollection services)
    {
        for (int i = services.Count - 1; i >= 0; i--)
        {
            if (services[i].ServiceType == typeof(ServedStorage) && services[i].ImplementationInstance is ServedStorage storage)
            {
                return storage;
            }
        }

        throw new InvalidOperationException("AddRetroFileSystemBackend must be called before a server is added.");
    }

    /// <summary>
    /// Gives the folder in the source that a server serves.
    /// </summary>
    /// <param name="rootFolder">
    /// The root folder from the server's settings.
    /// </param>
    /// <returns>
    /// <c>/</c> on this computer; the root as a folder of the container in Azure.
    /// </returns>
    public string ServerRoot(string rootFolder)
    {
        return _azure != null ? "/" + (rootFolder ?? string.Empty).Replace('\\', '/').TrimStart('/') : "/";
    }

    /// <summary>
    /// Opens the source a server serves its root folder from; the server serves
    /// <see cref="ServerRoot"/> in it.
    /// </summary>
    /// <param name="rootFolder">
    /// The root folder from the server's settings.
    /// </param>
    /// <returns>
    /// The open source; the caller closes it.
    /// </returns>
    /// <exception cref="System.IO.IOException">
    /// Thrown when the folder on this computer cannot be made.
    /// </exception>
    public IFileSource Open(string rootFolder)
    {
        if (_azure != null)
        {
            return new AzureBlobFileSource(AzureBlobContainers.Open(_azure), false);
        }

        // A folder source needs its folder at once, where the host-path storage looked for it only when
        // a client asked; so a root folder that is not there yet is made empty, rather than the server
        // failing to start.
        System.IO.Directory.CreateDirectory(rootFolder);
        return new LocalFolderFileSource(rootFolder, false);
    }
}
