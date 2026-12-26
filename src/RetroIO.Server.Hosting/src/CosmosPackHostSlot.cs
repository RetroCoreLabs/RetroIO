//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using RetroIO.Protocols.Xmsg.Ndfs;

namespace RetroIO.Server.Hosting;

/// <summary>
/// Makes the COSMOS file server's packs when they are asked for and the file server is switched on, so the pack list
/// follows FileServerEnabled in xmsgnode-config.json while RetroServer runs.
/// </summary>
/// <remarks>
/// <para>
/// Found 2026-12-25: the packs were made once, when RetroServer started, and only when the file server was on at that
/// moment. Switched on later from RetroAdmin, the pack list answered "not running ... restart" for good. The management
/// API's controllers and the XMSG node now ask this slot each time instead of being handed the packs at start.
/// </para>
/// <para>
/// The packs are made the first time they are asked for while the file server is on. Switched off, <see cref="Current"/>
/// answers null at once, but the packs stay open: an XMSG node started with them may still serve them until it is
/// started again. Switched on again, the same packs come back. A change to where the file server's own files are (the
/// storage setting) is therefore read the first time only, as before; it still needs a restart of RetroServer.
/// Everything made is closed when the slot is disposed, at shutdown.
/// </para>
/// <para>
/// A make that fails (a setting that cannot be used) gives null and is tried again on the next ask, so a setting fixed
/// later is picked up without a restart.
/// </para>
/// </remarks>
public sealed class CosmosPackHostSlot : IDisposable
{
    private readonly object _gate = new object();
    private readonly Func<bool> _isOn;
    private readonly Builder? _build;
    private readonly bool _owns;
    private CosmosPackHost? _host;
    private IDisposable? _extra;
    private bool _disposed;
    private string _problem = string.Empty;

    /// <summary>
    /// Creates a slot that makes the packs itself.
    /// </summary>
    /// <param name="isOn">
    /// Reads whether the file server is switched on now (FileServerEnabled).
    /// </param>
    /// <param name="build">
    /// Makes the pack host from the settings as they are now, or gives null when they cannot be used.
    /// </param>
    public CosmosPackHostSlot(Func<bool> isOn, Builder build)
    {
        _isOn = isOn ?? throw new ArgumentNullException(nameof(isOn));
        _build = build ?? throw new ArgumentNullException(nameof(build));
        _owns = true;
    }

    private CosmosPackHostSlot(CosmosPackHost? host)
    {
        _host = host;
        _isOn = () => host != null;
        _owns = false;
    }

    /// <summary>
    /// Makes the pack host and anything else it needs kept open.
    /// </summary>
    /// <param name="extra">
    /// Another thing to close at shutdown (the file server's own file source), or null.
    /// </param>
    /// <returns>
    /// The pack host, or null when the settings cannot be used.
    /// </returns>
    public delegate CosmosPackHost? Builder(out IDisposable? extra);

    /// <summary>
    /// Gets the pack host while the file server is switched on, made the first time it is asked for; null while it is
    /// switched off or its settings cannot be used.
    /// </summary>
    public CosmosPackHost? Current
    {
        get
        {
            if (!_isOn())
            {
                return null;
            }

            lock (_gate)
            {
                if (_host == null && _build != null && !_disposed)
                {
                    _host = _build(out IDisposable? extra);
                    if (_host == null)
                    {
                        // Nothing to serve: whatever the failed make opened is closed now, not kept.
                        extra?.Dispose();
                    }
                    else
                    {
                        SetProblem(string.Empty);
                        _extra = extra;
                    }
                }

                return _host;
            }
        }
    }

    /// <summary>
    /// Gets the pack host if it was made already, whether the file server is switched on now or not; never makes it.
    /// </summary>
    public CosmosPackHost? Existing
    {
        get
        {
            lock (_gate)
            {
                return _host;
            }
        }
    }

    /// <summary>
    /// Gets why the last make of the packs failed, or empty. Set by the make (<see cref="SetProblem"/>); cleared when a
    /// make succeeds. The XMSG node logs it into its telemetry once each time it changes, so a make retried every
    /// second does not write the same line every second.
    /// </summary>
    public string Problem => Volatile.Read(ref _problem);

    /// <summary>
    /// Records why the make of the packs failed.
    /// </summary>
    /// <param name="problem">
    /// The reason in plain words.
    /// </param>
    public void SetProblem(string problem)
    {
        Volatile.Write(ref _problem, problem ?? string.Empty);
    }
    /// <summary>
    /// Gets the packs the file server serves while it is switched on, for the XMSG node at its start; null otherwise.
    /// </summary>
    public FaPackSet? Packs
    {
        get { return Current?.Packs; }
    }

    /// <summary>
    /// Makes a slot that always gives one pack host made elsewhere, for tests and callers that build their own. The slot
    /// does not close it.
    /// </summary>
    /// <param name="host">
    /// The pack host, or null for a file server that is off.
    /// </param>
    /// <returns>
    /// The slot.
    /// </returns>
    public static CosmosPackHostSlot Fixed(CosmosPackHost? host)
    {
        return new CosmosPackHostSlot(host);
    }

    /// <summary>
    /// Closes the packs and the file source this slot made, at shutdown.
    /// </summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (_owns)
            {
                _host?.Dispose();
                _extra?.Dispose();
            }

            _host = null;
            _extra = null;
        }
    }
}
