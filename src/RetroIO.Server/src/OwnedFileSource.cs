//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;

namespace RetroIO.Server;

/// <summary>
/// Holds a file source a server reads through, so the service container closes it at shutdown.
/// </summary>
/// <remarks>
/// The container disposes a singleton only when it made it itself, so this is registered with a
/// factory; the source it holds was opened at start-up, before the container existed.
/// </remarks>
internal sealed class OwnedFileSource : IDisposable
{
    private readonly IDisposable _source;

    /// <summary>
    /// Creates the holder.
    /// </summary>
    /// <param name="source">
    /// The source to close at shutdown.
    /// </param>
    public OwnedFileSource(IDisposable source)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
    }

    /// <summary>
    /// Closes the source.
    /// </summary>
    public void Dispose() => _source.Dispose();
}
