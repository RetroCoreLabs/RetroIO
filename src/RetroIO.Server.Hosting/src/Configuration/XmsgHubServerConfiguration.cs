//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

namespace RetroIO.Server.Hosting.Configuration;

/// <summary>
/// Settings of the COSMOS Ethernet hub (XMSG over Ethernet), as saved in xmsghub-config.json.
/// </summary>
/// <remarks>
/// <para>
/// The hub is a virtual Ethernet segment: ND machines join it over TCP (in RetroCore,
/// <c>device add ETH 0 --net=tcp:HOST:PORT</c>) and every frame one sends reaches all the others.
/// </para>
/// <para>
/// It is OFF by default: a new protocol starts switched off (RetroServer's rule for protocols from
/// 2026-11-08). The other defaults are those of the standalone xmsghub, except the address, which
/// is this computer only until it is changed.
/// </para>
/// </remarks>
public sealed class XmsgHubServerConfiguration
{
    /// <summary>
    /// Gets or sets whether the hub runs. The default is false.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// Gets or sets the TCP port machines join on. The default is 5010.
    /// </summary>
    public int Port { get; set; } = 5010;

    /// <summary>
    /// Gets or sets the address to listen on. The default is 127.0.0.1, this computer only; 0.0.0.0
    /// lets machines on other computers join.
    /// </summary>
    public string BindAddress { get; set; } = "127.0.0.1";

    /// <summary>
    /// Gets or sets another hub to join, as <c>host:port</c>, or null for none. It may end with <c>tls</c> (TLS, the far
    /// hub's certificate checked by the operating system) or <c>tls:PIN</c> (accept exactly the certificate whose SHA-256
    /// thumbprint is PIN, 64 hex digits, for a self-signed one).
    /// </summary>
    public string? Uplink { get; set; }

    /// <summary>
    /// Gets or sets the user this hub logs in as on a TLS uplink (a user on the FAR server), or null for no login.
    /// </summary>
    public string? UplinkLoginUser { get; set; }

    /// <summary>
    /// Gets or sets the password of <see cref="UplinkLoginUser"/>, or null for none.
    /// </summary>
    public string? UplinkLoginPassword { get; set; }

    /// <summary>
    /// Gets or sets whether the hub also listens on its TLS port. The default is false. The plain port is not changed by
    /// it.
    /// </summary>
    public bool TlsEnabled { get; set; }

    /// <summary>
    /// Gets or sets the TLS port. The default is 5012.
    /// </summary>
    public int TlsPort { get; set; } = 5012;

    /// <summary>
    /// Gets or sets the address the TLS port listens on. The default is 127.0.0.1, this computer only. Another address,
    /// such as 0.0.0.0, is taken only when RetroServer has users: a member from another computer must then log in with a
    /// RetroServer user that has the XMSG console right before its hello.
    /// </summary>
    public string TlsBindAddress { get; set; } = "127.0.0.1";

    /// <summary>
    /// Gets or sets the hub's TLS certificate with its private key, a .pfx file, or null for none. Needed when
    /// <see cref="TlsEnabled"/> is on.
    /// </summary>
    public string? TlsCertificatePath { get; set; }

    /// <summary>
    /// Gets or sets the password of <see cref="TlsCertificatePath"/>, or null for none.
    /// </summary>
    public string? TlsCertificatePassword { get; set; }

    /// <summary>
    /// Gets or sets a pcap file that receives every frame, or null for none. Replaced each time the hub starts.
    /// </summary>
    public string? CaptureFile { get; set; }

    /// <summary>
    /// Gets or sets how many recent frames are kept for the frame list. The default is 4096.
    /// </summary>
    public int FrameBufferSize { get; set; } = 4096;

    /// <summary>
    /// Gets or sets how many recent log lines are kept for the log view. The default is 1000.
    /// </summary>
    public int LogBufferSize { get; set; } = 1000;

    /// <summary>
    /// Gets or sets the seconds between status lines; one is written only when a number changed. The default is 10.
    /// </summary>
    public int StatusIntervalSeconds { get; set; } = 10;

    /// <summary>
    /// Creates the default configuration.
    /// </summary>
    /// <returns>
    /// A new configuration with the default values: switched off, port 5010, this computer only.
    /// </returns>
    public static XmsgHubServerConfiguration GetDefault()
    {
        return new XmsgHubServerConfiguration();
    }
}
