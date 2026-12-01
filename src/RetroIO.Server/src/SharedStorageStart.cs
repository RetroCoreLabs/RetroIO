//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using RetroIO.Server.Core.FileSystem;

namespace RetroIO.Server;

/// <summary>
/// Makes the shared storage when the server starts, before any server takes a call.
/// </summary>
/// <remarks>
/// The shared storage is made by the service container the first time something asks for it. A COSMOS
/// pack on the shared layout holds a <see cref="FileSystemBackendSlot"/> that is filled at that moment.
/// TNFS, Econet and the management API ask for the storage themselves, but a server that runs only the
/// COSMOS file server would not, so this is registered before every server and asks for it.
/// </remarks>
internal sealed class SharedStorageStart : IHostedService
{
    /// <summary>
    /// Creates the starter. Asking the container for the storage is what makes it (and fills the slot).
    /// </summary>
    /// <param name="storage">
    /// The shared storage.
    /// </param>
    public SharedStorageStart(IFileSystemBackend storage)
    {
        _ = storage;
    }

    /// <inheritdoc/>
    public Task StartAsync(CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task StopAsync(CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }
}
