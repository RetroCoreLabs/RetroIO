//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using RetroIO.Storage.Core.FileSources;

namespace RetroIO.Management.Api.Controllers;

/// <summary>
/// The volumes folder the volume browser shows: its path on this computer, as the API names it to
/// its clients, and the file source it is read from.
/// </summary>
/// <remarks>
/// The API has always given and taken paths on this computer (for example
/// <c>...\RetroFS\volumes\DISK.d64</c>), so they stay its paths. Each one under
/// <see cref="HostFolder"/> is the same place under <see cref="Root"/> in <see cref="Source"/>.
/// </remarks>
public sealed class VolumeFolder : IDisposable
{
    /// <summary>
    /// Initializes a new instance of the <see cref="VolumeFolder"/> class.
    /// </summary>
    /// <param name="hostFolder">
    /// The volumes folder as the API names it.
    /// </param>
    /// <param name="source">
    /// The source the folder is read from; it is closed with this object.
    /// </param>
    /// <param name="root">
    /// The folder in <paramref name="source"/> that <paramref name="hostFolder"/> is.
    /// </param>
    public VolumeFolder(string hostFolder, IFileSource source, string root)
    {
        HostFolder = hostFolder ?? throw new ArgumentNullException(nameof(hostFolder));
        Source = source ?? throw new ArgumentNullException(nameof(source));
        Root = root ?? throw new ArgumentNullException(nameof(root));
    }

    /// <summary>
    /// Gets the volumes folder as the API names it.
    /// </summary>
    public string HostFolder { get; }

    /// <summary>
    /// Gets the source the folder is read from.
    /// </summary>
    public IFileSource Source { get; }

    /// <summary>
    /// Gets the folder in <see cref="Source"/> that <see cref="HostFolder"/> is.
    /// </summary>
    public string Root { get; }

    /// <summary>
    /// Closes the source.
    /// </summary>
    public void Dispose()
    {
        Source.Dispose();
    }
}
