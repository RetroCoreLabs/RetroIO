//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using RetroIO.Protocols.Econet.FileServer;
using RetroIO.Protocols.Econet.FileServer.Sessions;
using RetroIO.Server.Core.FileSystem;

namespace RetroIO.Protocols.Econet.Server;

/// <summary>
/// What the Econet file server serves in one run: its file system (the one root, or the discs of econet-config.json
/// opened for this run), the discs' folder settings, and what to undo when the run ends.
/// </summary>
public sealed class EconetFileServerBackend : IDisposable
{
    private Action? _release;

    /// <summary>
    /// Creates the backend of one run.
    /// </summary>
    /// <param name="backend">
    /// The file system the file server reads and writes through.
    /// </param>
    /// <param name="discFolders">
    /// The folder settings of each disc, or null when the server serves one root.
    /// </param>
    /// <param name="release">
    /// Closes what was opened for this run (the discs' storages) and takes it off the lists it was put on; null when
    /// nothing was opened.
    /// </param>
    public EconetFileServerBackend(IFileSystemBackend backend, EconetDiscFolders? discFolders, Action? release)
    {
        Backend = backend ?? throw new ArgumentNullException(nameof(backend));
        DiscFolders = discFolders;
        _release = release;
    }

    /// <summary>
    /// Gets the file system the file server reads and writes through.
    /// </summary>
    public IFileSystemBackend Backend { get; }

    /// <summary>
    /// Gets the folder settings of each disc, or null.
    /// </summary>
    public EconetDiscFolders? DiscFolders { get; }

    /// <summary>
    /// Closes what was opened for the run; a second call does nothing.
    /// </summary>
    public void Dispose()
    {
        Action? release = Interlocked.Exchange(ref _release, null);
        release?.Invoke();
    }
}

/// <summary>
/// The settings of one Econet run, read at its start: the server's settings, and how to open what it serves.
/// </summary>
public sealed class EconetRunSettings
{
    /// <summary>
    /// Creates the settings of one run.
    /// </summary>
    /// <param name="options">
    /// The server's settings as read now.
    /// </param>
    /// <param name="openBackend">
    /// Opens what the run serves (the discs, when there are any); it fills <see cref="EconetDiscStates"/> as it goes.
    /// </param>
    public EconetRunSettings(EconetFileServerOptions options, Func<EconetFileServerBackend> openBackend)
    {
        Options = options ?? throw new ArgumentNullException(nameof(options));
        OpenBackend = openBackend ?? throw new ArgumentNullException(nameof(openBackend));
    }

    /// <summary>
    /// Gets the server's settings as read at the start.
    /// </summary>
    public EconetFileServerOptions Options { get; }

    /// <summary>
    /// Gets how to open what the run serves.
    /// </summary>
    public Func<EconetFileServerBackend> OpenBackend { get; }
}

/// <summary>
/// The parts of the running Econet file server, for the management API: null while it is stopped. With the settings
/// read at each start every run has its own parts (2026-12-26), so the API asks here instead of holding parts from
/// RetroServer's start.
/// </summary>
public sealed class EconetFileServerRun
{
    private volatile EconetFileServerParts? _current;

    /// <summary>
    /// Gets the parts of the run, or null while the file server is stopped.
    /// </summary>
    public EconetFileServerParts? Current => _current;

    /// <summary>
    /// Gets the session manager of the run, or null while the file server is stopped.
    /// </summary>
    public FileServerSessionManager? Sessions => _current?.Sessions;

    /// <summary>
    /// Gets the file server of the run, or null while the file server is stopped.
    /// </summary>
    public FileServerContext? Context => _current?.Context;

    /// <summary>
    /// Sets the parts of the run that has started, or null when it has stopped.
    /// </summary>
    /// <param name="parts">
    /// The parts, or null.
    /// </param>
    public void Set(EconetFileServerParts? parts)
    {
        _current = parts;
    }
}
