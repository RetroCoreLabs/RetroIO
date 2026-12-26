//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

namespace RetroIO.Management.Contracts;

/// <summary>
/// The status of the server.
/// </summary>
public class ServerStatusResponse
{
    /// <summary>
    /// Gets or sets whether the server is running.
    /// </summary>
    public bool IsRunning { get; set; }
    /// <summary>
    /// Gets or sets the uptime as text.
    /// </summary>
    public string Uptime { get; set; } = string.Empty;
    /// <summary>
    /// Gets or sets the version text. The default is <c>1.0.0</c>.
    /// </summary>
    public string Version { get; set; } = "1.0.0";
    /// <summary>
    /// Gets or sets when the server started, or null when it has not.
    /// </summary>
    public DateTime? StartedAt { get; set; }
}

/// <summary>
/// The result of a server action such as start or stop.
/// </summary>
public class ServerActionResponse
{
    /// <summary>
    /// Gets or sets whether the action succeeded.
    /// </summary>
    public bool Success { get; set; }
    /// <summary>
    /// Gets or sets the result text.
    /// </summary>
    public string Message { get; set; } = string.Empty;
}

/// <summary>
/// One protocol server hosted in RetroServer, with its on/off switch and whether it runs now.
/// </summary>
public class ProtocolServerStateDto
{
    /// <summary>
    /// Gets or sets the protocol's short name: tnfs, econet, drivewire, xmsghub, xmsgnode or dialup.
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets whether the protocol's config has it switched on (Enabled in its config file).
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// Gets or sets whether the server is running now.
    /// </summary>
    public bool Running { get; set; }

    /// <summary>
    /// Gets or sets why the server is not running although it was switched on: its last start or run ended with this
    /// error (for example a port another program holds). Empty when the server runs, is switched off, or has not failed.
    /// </summary>
    public string FailureReason { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets where the server is in its life: Stopped, Starting, Running or Failed. The module's own state, as the
    /// switch reads it (the common module structure, 2026-12-26).
    /// </summary>
    public string State { get; set; } = string.Empty;
}

/// <summary>
/// A request to switch one protocol server on or off. The value is saved as Enabled in the protocol's config file and the
/// server is started or stopped at once, without restarting RetroServer.
/// </summary>
public class SetProtocolEnabledRequest
{
    /// <summary>
    /// Gets or sets true to switch the server on, false to switch it off.
    /// </summary>
    public bool Enabled { get; set; }
}
