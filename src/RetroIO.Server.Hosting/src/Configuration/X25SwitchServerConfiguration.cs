//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

namespace RetroIO.Server.Hosting.Configuration;

/// <summary>
/// Settings of the X.25 switch RetroServer runs, as saved in x25switch-config.json.
/// </summary>
/// <remarks>
/// <para>
/// The switch itself (its ports, routes, users, call record file, management console port and monitoring
/// stream port) is described by an x25switch configuration file, the same file the x25switch program in
/// RetroX25 reads. This file only says whether RetroServer runs it, which file it is, and where the
/// management console and the monitoring stream listen.
/// </para>
/// <para>
/// OFF by default, as every protocol is (Ronny, 2026-11-08). Added 2026-12-20 (Ronny: RetroServer gets the
/// X.25 switch with its management and monitor hosts).
/// </para>
/// </remarks>
public sealed class X25SwitchServerConfiguration
{
    /// <summary>
    /// Gets or sets whether the switch runs. The default is false.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// Gets or sets the x25switch configuration file. A relative path is taken from the RetroFS data folder.
    /// The default is empty: no switch to run, and the switch says so at start. When it is switched on through the
    /// management API with no file set, the API sets x25switch.conf in the data folder and makes a starter switch there
    /// if that file is missing (X25SwitchController, 2026-12-25).
    /// </summary>
    public string ConfigFile { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the address the management console and the monitoring stream listen on. The default is
    /// 127.0.0.1, this computer only. The switch's X.25 ports listen where its configuration file says.
    /// </summary>
    public string BindAddress { get; set; } = "127.0.0.1";

    /// <summary>
    /// Creates the default configuration.
    /// </summary>
    /// <returns>
    /// A new configuration: switched off, no configuration file, this computer only.
    /// </returns>
    public static X25SwitchServerConfiguration GetDefault()
    {
        return new X25SwitchServerConfiguration();
    }
}
