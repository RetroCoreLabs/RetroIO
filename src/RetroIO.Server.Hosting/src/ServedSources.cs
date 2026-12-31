//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using RetroIO.Storage.Core.FileSources;
using RetroIO.Storage.Formats;
using RetroIO.Storage.Ndfs.Drivers;
using RetroIO.Storage.Providers;
using RetroIO.Storage.Providers.FileSources;

namespace RetroIO.Server.Hosting;

/// <summary>
/// The file sources a server was set up to serve, opened from its settings, closed together.
/// </summary>
/// <remarks>
/// One place turns a server's storage setting (a kind and an address) into an open file source, so
/// the Econet discs and the COSMOS file server read their settings the same way.
/// </remarks>
public sealed class ServedSources : IDisposable
{
    private readonly List<IFileSource> _sources = new List<IFileSource>();

    /// <summary>
    /// Gets how many sources are open.
    /// </summary>
    public int Count => _sources.Count;

    /// <summary>
    /// Opens a source from a storage setting and keeps it, to be closed with the others.
    /// </summary>
    /// <param name="provider">
    /// The kind of storage: <c>native</c> (a host folder), <c>tnfs</c>, or <c>ndfs</c> (a SINTRAN disk image).
    /// </param>
    /// <param name="address">
    /// The folder, the TNFS address, or the image file.
    /// </param>
    /// <param name="readOnly">
    /// True to refuse every change.
    /// </param>
    /// <returns>
    /// The open source.
    /// </returns>
    /// <exception cref="NotSupportedException">
    /// Thrown for another kind of storage.
    /// </exception>
    /// <exception cref="System.IO.IOException">
    /// Thrown, or one of the other .NET file exceptions, when the source cannot be opened; a TNFS
    /// server is reached at once, so an unreachable one fails here with its reason.
    /// </exception>
    public IFileSource Open(string provider, string address, bool readOnly)
    {
        IFileSource source;
        try
        {
            if (provider == "native")
            {
                source = new LocalFolderFileSource(address, readOnly);
            }
            else if (provider == "tnfs")
            {
                Dictionary<string, string> settings = TnfsFileSourceKind.SettingsFromAddress(address);
                settings[ConnectionSettings.ReadOnlyId] = readOnly ? "true" : "false";
                source = new TnfsFileSourceKind().OpenAsync(settings).GetAwaiter().GetResult();
            }
            else if (provider == "ndfs")
            {
                // A SINTRAN disk image (a pack): only the NDFS driver is offered, so nothing else can
                // claim the image. The image's users are the folders at its top.
                DriverFactory factory = new DriverFactory();
                NdfsDriverProvider ndfs = new NdfsDriverProvider();
                factory.Register(ndfs);
                source = DiskImageFileSource.Open(factory, address, readOnly, ndfs.FileSystemType);
            }
            else
            {
                throw new NotSupportedException("The storage '" + provider + "' is not wired into the servers yet (native, tnfs and ndfs are).");
            }
        }
        catch (FileSourceException e)
        {
            throw e.ToIoException();
        }

        lock (_sources)
        {
            _sources.Add(source);
        }

        return source;
    }

    /// <summary>
    /// Closes one source and stops keeping it, when a server stops serving it while it runs (a mounts.json
    /// volume moved to other storage).
    /// </summary>
    /// <param name="source">
    /// A source this set opened.
    /// </param>
    /// <returns>
    /// True when the source was in this set and is closed now.
    /// </returns>
    public bool Close(IFileSource source)
    {
        bool found;
        lock (_sources)
        {
            found = _sources.Remove(source);
        }

        if (found)
        {
            source.Dispose();
        }

        return found;
    }

    /// <summary>
    /// Closes every source.
    /// </summary>
    public void Dispose()
    {
        IFileSource[] all;
        lock (_sources)
        {
            all = _sources.ToArray();
            _sources.Clear();
        }

        for (int i = 0; i < all.Length; i++)
        {
            all[i].Dispose();
        }
    }
}
