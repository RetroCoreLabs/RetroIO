//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using RetroIO.Telemetry;

namespace RetroIO.Management.Api.Services;

/// <summary>
/// The on/off switch of one protocol server (TNFS, Econet, DriveWire, the XMSG hub, the XMSG node, dial-up).
/// </summary>
/// <remarks>
/// Ronny decided on 2026-12-03 that each protocol's Enabled in its own config file is the one switch: at start only the
/// enabled ones run, and turning one off or on from the admin tool stops or starts that server in the running process,
/// without restarting RetroServer (as an exe or as a Windows service). This class is that switch.
///
/// The host starts and stops this object instead of the protocol server itself. At start it reads Enabled and starts the
/// server only when it is on. Later the management API calls <see cref="SetEnabledAsync"/>, which saves the value into
/// the protocol's config file and then starts or stops the server to match.
///
/// A server that is switched on live is started with the settings it was built with when RetroServer started. Its other
/// settings (ports, folders) still need a restart of RetroServer, as before. A server built as a RetroServer module
/// (<see cref="IRetroModule"/>, from 2026-12-26) is the exception: it reads its settings at each start, so
/// <see cref="RestartAsync"/> is enough, and the switch shows the module's own state and failure reason.
///
/// A server the host started itself used to stop the whole host when its run failed (for example a port in use). A server
/// started by this switch does not: the failure is written to the log and the switch reports the server as not running,
/// so the management API stays up to show it and to try again.
/// </remarks>
public sealed class ProtocolServerSwitch : IHostedService, IDisposable
{
    private readonly Func<bool> _readEnabled;
    private readonly Action<bool> _saveEnabled;
    private readonly Func<IServiceProvider, IHostedService> _makeServer;
    private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);

    private IHostedService? _server;
    private ILogger? _logger;
    private readonly bool _enabledAtStart;
    private bool _firstStartDone;
    private bool _running;
    private bool _disposed;
    private string _failureReason = string.Empty;

    /// <summary>
    /// Creates the switch. The server itself is made later, by <see cref="Attach"/>, when the container is built.
    /// </summary>
    /// <param name="name">
    /// The protocol's short name, as the management API uses it: tnfs, econet, drivewire, xmsghub, xmsgnode or dialup.
    /// </param>
    /// <param name="enabledAtStart">
    /// Enabled as RetroServer read it at start, a command-line override included. Used for the host's first start only;
    /// after that the config file is the switch.
    /// </param>
    /// <param name="readEnabled">
    /// Reads Enabled from the protocol's config file.
    /// </param>
    /// <param name="saveEnabled">
    /// Writes Enabled into the protocol's config file, keeping every other setting in it.
    /// </param>
    /// <param name="makeServer">
    /// Makes the protocol server, the hosted service its registration added.
    /// </param>
    public ProtocolServerSwitch(
        string name,
        bool enabledAtStart,
        Func<bool> readEnabled,
        Action<bool> saveEnabled,
        Func<IServiceProvider, IHostedService> makeServer)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
        _enabledAtStart = enabledAtStart;
        _readEnabled = readEnabled ?? throw new ArgumentNullException(nameof(readEnabled));
        _saveEnabled = saveEnabled ?? throw new ArgumentNullException(nameof(saveEnabled));
        _makeServer = makeServer ?? throw new ArgumentNullException(nameof(makeServer));
    }

    /// <summary>
    /// Gets the protocol's short name: tnfs, econet, drivewire, xmsghub, xmsgnode or dialup.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// Gets a value indicating whether the server is running now.
    /// </summary>
    /// <remarks>
    /// Goes back to false by itself when the server's run ends with an error.
    /// </remarks>
    public bool IsRunning => _server is IRetroModule module ? module.State == RetroModuleState.Running : Volatile.Read(ref _running);

    /// <summary>
    /// Gets where the server is in its life: stopped, starting, running or failed.
    /// </summary>
    /// <remarks>
    /// For a server built as a RetroServer module (<see cref="IRetroModule"/>) this is the module's own state, and the
    /// switch keeps no second copy. For the others it is worked out from whether it runs and its failure reason.
    /// </remarks>
    public RetroModuleState State
    {
        get
        {
            if (_server is IRetroModule module)
            {
                return module.State;
            }

            if (Volatile.Read(ref _running))
            {
                return RetroModuleState.Running;
            }

            return Volatile.Read(ref _failureReason).Length > 0 ? RetroModuleState.Failed : RetroModuleState.Stopped;
        }
    }

    /// <summary>
    /// Gets a value indicating whether the protocol's config file has it switched on.
    /// </summary>
    public bool IsEnabled => _readEnabled();

    /// <summary>
    /// Gets why the server is not running although it was switched on: the error its last start or run ended with, for
    /// example a port another program holds. Empty when it runs, is switched off, or has not failed.
    /// </summary>
    public string FailureReason => _server is IRetroModule module ? module.FailureReason : Volatile.Read(ref _failureReason);

    /// <summary>
    /// Gets the protocol server, or null before the container has made it.
    /// </summary>
    public IHostedService? Server => _server;

    /// <summary>
    /// Makes the protocol server from the container. Called once, by the registration that hands this switch to the host.
    /// </summary>
    /// <param name="services">
    /// The container.
    /// </param>
    public void Attach(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (_server != null)
        {
            return;
        }

        _logger = services.GetService<ILoggerFactory>()?.CreateLogger("RetroIO.Server." + Name);
        _server = _makeServer(services);
    }

    /// <summary>
    /// Starts the server when its config has it switched on. Called by the host at start, and by the management API's
    /// start of all servers.
    /// </summary>
    /// <remarks>
    /// The first call uses Enabled as RetroServer read it at start; every later call reads the config file.
    /// </remarks>
    /// <param name="cancellationToken">
    /// Stops the start.
    /// </param>
    /// <returns>
    /// A task that completes when the server has started, or at once when it is switched off.
    /// </returns>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        bool enabled;
        if (!_firstStartDone)
        {
            _firstStartDone = true;
            enabled = _enabledAtStart;
        }
        else
        {
            enabled = _readEnabled();
        }

        if (!enabled)
        {
            _logger?.LogInformation("{Name} is switched off (Enabled is false in its config); not started", Name);
            return;
        }

        try
        {
            await ApplyAsync(true, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // C7 (Ronny, 2026-12-12): one server that cannot start (a taken port) must not stop RetroServer. It is marked
            // failed with the reason, already logged by ApplyAsync, and every other server and the management API go on.
        }
    }

    /// <summary>
    /// Called by the host at shutdown: stops the server when it runs.
    /// </summary>
    /// <param name="cancellationToken">
    /// Cuts the stop short.
    /// </param>
    /// <returns>
    /// A task that completes when the server has stopped.
    /// </returns>
    public Task StopAsync(CancellationToken cancellationToken)
    {
        return ApplyAsync(false, cancellationToken);
    }

    /// <summary>
    /// Saves Enabled into the protocol's config file, then starts or stops the server to match.
    /// </summary>
    /// <param name="enabled">
    /// True to switch the server on, false to switch it off.
    /// </param>
    /// <param name="cancellationToken">
    /// Stops the wait.
    /// </param>
    /// <returns>
    /// A task that completes when the file is written and the server has started or stopped.
    /// </returns>
    public async Task SetEnabledAsync(bool enabled, CancellationToken cancellationToken)
    {
        _saveEnabled(enabled);
        await ApplyAsync(enabled, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Starts the server when it should run and does not, or stops it when it should not run and does. Nothing is saved.
    /// </summary>
    /// <param name="run">
    /// True when the server should run.
    /// </param>
    /// <param name="cancellationToken">
    /// Stops the wait.
    /// </param>
    /// <returns>
    /// A task that completes when the server is in the asked state.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the server should run but the container has not made it yet.
    /// </exception>
    public async Task ApplyAsync(bool run, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_server is IRetroModule module)
            {
                await ApplyToModuleAsync(module, run, cancellationToken).ConfigureAwait(false);
            }
            else if (run && !_running)
            {
                IHostedService server = _server ?? throw new InvalidOperationException(
                    $"The {Name} server has not been made yet, so it cannot be started.");
                try
                {
                    await server.StartAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Volatile.Write(ref _failureReason, DescribeFailure(ex));
                    _logger?.LogError("{Name} could not start: {Reason}", Name, FailureReason);
                    throw;
                }

                Volatile.Write(ref _failureReason, string.Empty);
                Volatile.Write(ref _running, true);
                WatchRun(server);
                _logger?.LogInformation("{Name} started", Name);
            }
            else if (!run && _running)
            {
                // Marked stopped first, so the watch on the run does not report the end of this stop as a failure.
                Volatile.Write(ref _running, false);
                Volatile.Write(ref _failureReason, string.Empty);
                IHostedService? server = _server;
                if (server != null)
                {
                    await server.StopAsync(cancellationToken).ConfigureAwait(false);
                }

                _logger?.LogInformation("{Name} stopped", Name);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Stops the server and starts it again, so it uses the settings saved since its last start. For an administrator
    /// who wants to force a restart, for example while debugging. RetroServer and its other servers keep running.
    /// </summary>
    /// <param name="cancellationToken">
    /// Stops the wait.
    /// </param>
    /// <returns>
    /// A task that completes when the server runs again.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the server is switched off in its config: it is switched on instead, not restarted.
    /// </exception>
    /// <remarks>
    /// A server that failed is started again too. A start that fails throws; <see cref="FailureReason"/> says why.
    /// </remarks>
    public async Task RestartAsync(CancellationToken cancellationToken)
    {
        if (!_readEnabled())
        {
            throw new InvalidOperationException($"{Name} is switched off, so it is not restarted; switch it on instead.");
        }

        await ApplyAsync(false, cancellationToken).ConfigureAwait(false);
        await ApplyAsync(true, cancellationToken).ConfigureAwait(false);
        _logger?.LogInformation("{Name} restarted", Name);
    }

    /// <summary>
    /// Starts or stops a server built as a RetroServer module. The module keeps its own state and failure reason; a
    /// failed start has already been cleaned up and logged by the module.
    /// </summary>
    /// <param name="module">
    /// The module.
    /// </param>
    /// <param name="run">
    /// True when it should run.
    /// </param>
    /// <param name="cancellationToken">
    /// Stops the wait.
    /// </param>
    /// <returns>
    /// A task that completes when the module is in the asked state.
    /// </returns>
    private async Task ApplyToModuleAsync(IRetroModule module, bool run, CancellationToken cancellationToken)
    {
        if (run && module.State != RetroModuleState.Running)
        {
            try
            {
                await module.StartAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger?.LogError("{Name} could not start: {Reason}", Name, module.FailureReason);
                throw;
            }

            _logger?.LogInformation("{Name} started", Name);
        }
        else if (!run && module.State != RetroModuleState.Stopped)
        {
            await module.StopAsync(cancellationToken).ConfigureAwait(false);
            _logger?.LogInformation("{Name} stopped", Name);
        }
    }

    /// <summary>
    /// Watches a background server's run, so a run that ends with an error is logged and the switch shows it as stopped.
    /// </summary>
    /// <param name="server">
    /// The server just started.
    /// </param>
    private void WatchRun(IHostedService server)
    {
        if (server is not BackgroundService background)
        {
            return;
        }

        Task? run = background.ExecuteTask;
        if (run == null)
        {
            return;
        }

        run.ContinueWith(
            ended =>
            {
                if (ended.IsFaulted && ReferenceEquals(background.ExecuteTask, ended))
                {
                    Volatile.Write(ref _failureReason, DescribeFailure(ended.Exception!));
                    Volatile.Write(ref _running, false);
                    _logger?.LogError("{Name} stopped with an error and is not running: {Reason}", Name, FailureReason);
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    /// <summary>
    /// Makes the one-line reason a failed start or run is shown with: the messages of the exception and every exception
    /// inside it, outermost first, with no stack trace. An aggregate from a task is unwrapped first.
    /// </summary>
    /// <param name="ex">
    /// The exception the start or run ended with.
    /// </param>
    /// <returns>
    /// The reason, for example "TNFS cannot listen on TCP port 16384: Only one usage of each socket address ...".
    /// </returns>
    public static string DescribeFailure(Exception ex)
    {
        // The wording moved to RetroModule.DescribeFailure (2026-12-26), with its comments, so every module and this
        // switch make their reasons the same way.
        return RetroModule.DescribeFailure(ex);
    }

    /// <summary>
    /// Stops the server if it runs and lets the server go.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        (_server as IDisposable)?.Dispose();
        _gate.Dispose();
    }
}
