//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using Azure.Identity;
using Azure.Storage.Blobs;

namespace RetroIO.Storage.Azure;

/// <summary>
/// Opens the blob container that <see cref="AzureBlobOptions"/> names, by the one rule every Azure
/// storage in RetroIO uses.
/// </summary>
public static class AzureBlobContainers
{
    /// <summary>
    /// Opens the container, and makes it when the options ask for that.
    /// </summary>
    /// <param name="options">
    /// The storage account, the way to sign in, and the container.
    /// </param>
    /// <returns>
    /// The container client.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="options"/> is null.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the managed identity is used without a storage account URI, or when the
    /// connection string is used and it is empty.
    /// </exception>
    public static BlobContainerClient Open(AzureBlobOptions options)
    {
        if (options == null)
        {
            throw new ArgumentNullException(nameof(options));
        }

        BlobServiceClient blobServiceClient;
        if (options.UseManagedIdentity)
        {
            if (string.IsNullOrEmpty(options.StorageAccountUri))
            {
                throw new InvalidOperationException("StorageAccountUri is required when using Managed Identity");
            }

            blobServiceClient = new BlobServiceClient(new Uri(options.StorageAccountUri), new DefaultAzureCredential());
        }
        else
        {
            if (string.IsNullOrEmpty(options.ConnectionString))
            {
                throw new InvalidOperationException("ConnectionString is required when not using Managed Identity");
            }

            blobServiceClient = new BlobServiceClient(options.ConnectionString);
        }

        BlobContainerClient container = blobServiceClient.GetBlobContainerClient(options.ContainerName);
        if (options.CreateContainerIfNotExists)
        {
            container.CreateIfNotExists();
        }

        return container;
    }
}
