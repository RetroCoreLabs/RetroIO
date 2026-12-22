//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using RetroIO.Management.Contracts;
using RetroIO.Server.Hosting.Configuration;

namespace RetroIO.Management.Api.Services;

/// <summary>
/// What the management API needs from RetroServer's running X.25 switch: what it was started from, and what it is
/// doing now.
/// </summary>
/// <remarks>
/// RetroServer's switch service (in RetroIO.Server, which builds on this project) implements it; the API finds it
/// as the server behind the <see cref="ProtocolServerSwitches.X25Switch"/> on/off switch. This keeps the API free of
/// the switch's own types, the same way the other protocols' status reaches the API.
/// </remarks>
public interface IX25SwitchControl
{
    /// <summary>
    /// Gets the settings the running switch was started with, or null when it is not running.
    /// </summary>
    X25SwitchServerConfiguration? RunningSettings { get; }

    /// <summary>
    /// Gets when the configuration file the running switch was started from was last written (UTC), or null when it
    /// is not running.
    /// </summary>
    DateTime? RunningFileWriteTimeUtc { get; }

    /// <summary>
    /// Gets what the switch is doing now.
    /// </summary>
    /// <param name="logAfter">
    /// Only log lines with a higher number than this are returned; 0 for every line kept.
    /// </param>
    /// <returns>
    /// The live state; <see cref="X25SwitchLiveDto.Running"/> is false when the switch is not running.
    /// </returns>
    X25SwitchLiveDto GetLive(long logAfter);
}
