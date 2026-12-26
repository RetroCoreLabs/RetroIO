//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace RetroIO.Telemetry;

/// <summary>
/// Where a RetroServer module is in its life: stopped, starting, running or failed.
/// </summary>
public enum RetroModuleState
{
    /// <summary>
    /// Not running, and nothing of it is open.
    /// </summary>
    Stopped = 0,

    /// <summary>
    /// The start is going on.
    /// </summary>
    Starting = 1,

    /// <summary>
    /// Running and serving.
    /// </summary>
    Running = 2,

    /// <summary>
    /// The last start failed, or the run ended with an error. <see cref="IRetroModule.FailureReason"/> says why.
    /// </summary>
    Failed = 3,
}

/// <summary>
/// One RetroServer module (TNFS, Econet, DriveWire, the XMSG hub, the XMSG node, dial-up, the X.25 switch), in the one
/// shape the on/off switch and the management API use for all of them.
/// </summary>
/// <remarks>
/// <para>
/// The common structure Ronny approved on 2026-12-26. A module can be started, stopped and started again any number of
/// times in one process:
/// </para>
/// <list type="bullet">
/// <item>
/// <description>
/// Starting reads the module's settings at that moment, so a saved change is used at the next start.
/// </description>
/// </item>
/// <item>
/// <description>
/// A start that fails throws, closes whatever it had opened, and leaves the module <see cref="RetroModuleState.Failed"/>
/// with the reason.
/// </description>
/// </item>
/// <item>
/// <description>
/// Stopping closes everything the run opened, waits for it, and resets what belongs to one run only.
/// </description>
/// </item>
/// <item>
/// <description>
/// The module owns its <see cref="Telemetry"/> for its whole life; its metrics and log survive a restart.
/// </description>
/// </item>
/// </list>
/// <para>
/// It is an <see cref="IHostedService"/> too, so a module's registration still adds exactly one hosted service, which the
/// switch takes out and drives.
/// </para>
/// </remarks>
public interface IRetroModule : IHostedService
{
    /// <summary>
    /// Gets the module's name in words, for log lines and messages, such as "DriveWire".
    /// </summary>
    string Name { get; }

    /// <summary>
    /// Gets the name of the module in metrics and logs, which is also its meter name, such as "RetroIO.DriveWire".
    /// </summary>
    string TelemetryName { get; }

    /// <summary>
    /// Gets the module's metrics and log. The same object for the module's whole life.
    /// </summary>
    RetroTelemetry Telemetry { get; }

    /// <summary>
    /// Gets where the module is in its life now.
    /// </summary>
    RetroModuleState State { get; }

    /// <summary>
    /// Gets why the module is <see cref="RetroModuleState.Failed"/>, in one line with no stack trace. Empty in every other
    /// state.
    /// </summary>
    string FailureReason { get; }
}

/// <summary>
/// The base of every RetroServer module: keeps the state and the failure reason, lets one start or stop run at a time,
/// and cleans up after a start that fails.
/// </summary>
/// <remarks>
/// A module puts its work in <see cref="StartModuleAsync"/> and <see cref="StopModuleAsync"/>. The base calls
/// <see cref="StopModuleAsync"/> after a start that threw, so a stop must be safe to run on a start that got only part
/// of the way, and safe to run twice.
/// </remarks>
public abstract class RetroModule : IRetroModule, IDisposable
{
    private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);
    private int _state;
    private string _failureReason = string.Empty;
    private bool _disposed;

    /// <summary>
    /// Creates the base.
    /// </summary>
    /// <param name="name">
    /// The module's name in words.
    /// </param>
    /// <param name="telemetry">
    /// The module's metrics and log, owned by the module from now on and disposed with it.
    /// </param>
    protected RetroModule(string name, RetroTelemetry telemetry)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
        Telemetry = telemetry ?? throw new ArgumentNullException(nameof(telemetry));
    }

    /// <inheritdoc/>
    public string Name { get; }

    /// <inheritdoc/>
    public string TelemetryName => Telemetry.Name;

    /// <inheritdoc/>
    public RetroTelemetry Telemetry { get; }

    /// <inheritdoc/>
    public RetroModuleState State => (RetroModuleState)Volatile.Read(ref _state);

    /// <inheritdoc/>
    public string FailureReason => Volatile.Read(ref _failureReason);

    /// <summary>
    /// Starts the module. Does nothing when it runs already.
    /// </summary>
    /// <param name="cancellationToken">
    /// Stops the start; the module is then cleaned up and left stopped.
    /// </param>
    /// <returns>
    /// A task that completes when the module runs.
    /// </returns>
    /// <exception cref="Exception">
    /// The start's own error is passed on unchanged, after the module has been cleaned up and marked failed.
    /// </exception>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (State == RetroModuleState.Running)
            {
                return;
            }

            SetState(RetroModuleState.Starting, string.Empty);
            try
            {
                await StartModuleAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Called off, not failed: clean up and go back to stopped.
                await CleanUpAfterFailedStartAsync().ConfigureAwait(false);
                SetState(RetroModuleState.Stopped, string.Empty);
                throw;
            }
            catch (Exception ex)
            {
                string reason = DescribeFailure(ex);
                Telemetry.Log(LogLevel.Error, ex, "could not start: " + reason);
                await CleanUpAfterFailedStartAsync().ConfigureAwait(false);
                SetState(RetroModuleState.Failed, reason);
                throw;
            }

            SetState(RetroModuleState.Running, string.Empty);
            Telemetry.Log(LogLevel.Information, "started");
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Stops the module: closes everything its run opened and waits for it. Does nothing when it is stopped already.
    /// </summary>
    /// <param name="cancellationToken">
    /// Cuts the wait short.
    /// </param>
    /// <returns>
    /// A task that completes when the module has stopped.
    /// </returns>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_disposed)
        {
            return;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (State == RetroModuleState.Stopped)
            {
                return;
            }

            // A failed module is stopped too: a run that ended with an error may still hold what it opened.
            await StopModuleAsync(cancellationToken).ConfigureAwait(false);
            SetState(RetroModuleState.Stopped, string.Empty);
            Telemetry.Log(LogLevel.Information, "stopped");
        }
        finally
        {
            _gate.Release();
        }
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
        ArgumentNullException.ThrowIfNull(ex);
        Exception? current = ex;
        if (current is AggregateException aggregate && aggregate.InnerExceptions.Count == 1)
        {
            current = aggregate.InnerExceptions[0];
        }

        System.Text.StringBuilder text = new System.Text.StringBuilder();
        while (current != null)
        {
            string message = current.Message;

            // An outer message that already holds the inner one (the bind sites write "...: " + inner message) is not
            // repeated.
            if (text.Length == 0 || text.ToString().IndexOf(message, StringComparison.Ordinal) < 0)
            {
                if (text.Length > 0)
                {
                    text.Append(": ");
                }

                text.Append(message);
            }

            current = current.InnerException;
        }

        return text.ToString();
    }

    /// <summary>
    /// Stops the module if it runs and lets go of its metrics and log.
    /// </summary>
    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Does the module's own start: reads the settings now, opens what the run needs, and returns when it serves.
    /// </summary>
    /// <param name="cancellationToken">
    /// Stops the start.
    /// </param>
    /// <returns>
    /// A task that completes when the module serves.
    /// </returns>
    protected abstract Task StartModuleAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Does the module's own stop: closes everything the run opened, waits for it, and resets what belongs to one run.
    /// Must be safe after a start that got only part of the way, and safe to run twice.
    /// </summary>
    /// <param name="cancellationToken">
    /// Cuts the wait short.
    /// </param>
    /// <returns>
    /// A task that completes when everything is closed.
    /// </returns>
    protected abstract Task StopModuleAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Marks a running module failed because its run ended with an error after the start had finished (for example the
    /// accept loop of a listener). Nothing happens when the module is not running, so the end of a normal stop is never
    /// reported as a failure.
    /// </summary>
    /// <param name="ex">
    /// The error the run ended with.
    /// </param>
    protected void ReportRunFailed(Exception ex)
    {
        ArgumentNullException.ThrowIfNull(ex);
        string reason = DescribeFailure(ex);
        if (Interlocked.CompareExchange(ref _state, (int)RetroModuleState.Failed, (int)RetroModuleState.Running)
            == (int)RetroModuleState.Running)
        {
            Volatile.Write(ref _failureReason, reason);
            Telemetry.Log(LogLevel.Error, ex, "stopped with an error and is not running: " + reason);
        }
    }

    /// <summary>
    /// Stops the module if it runs, then lets go of the gate and the module's metrics and log.
    /// </summary>
    /// <param name="disposing">
    /// True when called from <see cref="Dispose()"/>.
    /// </param>
    protected virtual void Dispose(bool disposing)
    {
        if (_disposed)
        {
            return;
        }

        if (disposing)
        {
            if (State != RetroModuleState.Stopped)
            {
                StopAsync(CancellationToken.None).GetAwaiter().GetResult();
            }

            _disposed = true;
            _gate.Dispose();
            Telemetry.Dispose();
        }

        _disposed = true;
    }

    private async Task CleanUpAfterFailedStartAsync()
    {
        try
        {
            await StopModuleAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception cleanup)
        {
            // The start's own error is the one passed on; this one is kept in the log so it is not lost.
            Telemetry.Log(LogLevel.Error, cleanup, "cleaning up after the failed start also failed");
        }
    }

    private void SetState(RetroModuleState state, string reason)
    {
        Volatile.Write(ref _failureReason, reason);
        Volatile.Write(ref _state, (int)state);
    }
}
