//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using Microsoft.Extensions.Logging;
using RetroIO.Identity;
using RetroIO.Server.Hosting.Configuration;
using RetroIO.Telemetry;

namespace RetroIO.Server.DialUp;

/// <summary>
/// Runs the <see cref="DialUpServer"/> as a RetroServer module: started and stopped by its on/off switch, as often as
/// the admin tool asks, for as long as RetroServer runs.
/// </summary>
/// <remarks>
/// The common module structure (2026-12-26): each start reads the dial-up settings at that moment, so a saved change is
/// used at the next start or Restart; a start that fails leaves the module failed with the reason and nothing
/// listening. The server and its metrics and log are made once and kept for the module's whole life.
/// </remarks>
public sealed class DialUpHostedService : RetroModule
{
    private readonly DialUpServer _server;
    private readonly Func<DialUpServerConfiguration> _readSettings;

    /// <summary>
    /// Initialises the service with fixed settings, used at every start.
    /// </summary>
    /// <param name="config">
    /// The dial-up settings.
    /// </param>
    /// <param name="idp">
    /// RetroServer's users.
    /// </param>
    /// <param name="logger">
    /// Receives the server's log lines.
    /// </param>
    public DialUpHostedService(DialUpServerConfiguration config, IRetroIDP idp, ILogger<DialUpHostedService> logger)
        : this(Fixed(config), idp, logger)
    {
    }

    /// <summary>
    /// Initialises the service with settings read again at each start.
    /// </summary>
    /// <param name="readSettings">
    /// Reads the dial-up settings now; called once at each start.
    /// </param>
    /// <param name="idp">
    /// RetroServer's users.
    /// </param>
    /// <param name="logger">
    /// Receives the server's log lines.
    /// </param>
    public DialUpHostedService(Func<DialUpServerConfiguration> readSettings, IRetroIDP idp, ILogger<DialUpHostedService> logger)
        : this(new DialUpServer(DialUpServerConfiguration.GetDefault(), idp, logger), readSettings)
    {
    }

    private DialUpHostedService(DialUpServer server, Func<DialUpServerConfiguration> readSettings)
        : base("Dial-up", server.Telemetry)
    {
        _server = server;
        _readSettings = readSettings ?? throw new ArgumentNullException(nameof(readSettings));
    }

    /// <summary>
    /// Gets the server, for its counters.
    /// </summary>
    public DialUpServer Server => _server;

    /// <inheritdoc />
    protected override Task StartModuleAsync(CancellationToken cancellationToken)
    {
        DialUpServerConfiguration config = _readSettings() ?? throw new InvalidOperationException("The dial-up settings could not be read.");
        _server.Start(config);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    protected override Task StopModuleAsync(CancellationToken cancellationToken)
    {
        // Stop, not Dispose: the admin tool can switch dial-up on again in the same process, and a disposed server
        // cannot start. Dispose (at the end of the process) lets it go for good.
        _server.Stop();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            _server.Dispose();
        }
    }

    private static Func<DialUpServerConfiguration> Fixed(DialUpServerConfiguration config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return () => config;
    }
}
