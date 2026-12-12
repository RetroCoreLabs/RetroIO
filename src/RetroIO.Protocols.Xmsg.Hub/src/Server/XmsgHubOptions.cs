//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

namespace RetroIO.Protocols.Xmsg.Hub.Server
{
    /// <summary>
    /// Settings of the hosted COSMOS Ethernet hub.
    /// </summary>
    public sealed class XmsgHubOptions
    {
        /// <summary>
        /// Gets or sets the TCP port machines join on. The default is 5010, the port the
        /// standalone xmsghub and every RetroCore setup note use.
        /// </summary>
        /// <remarks>
        /// Zero picks a free port (tests use that). On some Windows machines ASUS Armoury Crate is
        /// known to take 5010 after a reboot; the service then reports Failed with the reason
        /// rather than stopping the whole server.
        /// </remarks>
        public int Port { get; set; } = 5010;

        /// <summary>
        /// Gets or sets the local address to listen on. The default is 127.0.0.1, this computer
        /// only. Use 0.0.0.0 to let machines on other computers join.
        /// </summary>
        public string BindAddress { get; set; } = "127.0.0.1";

        /// <summary>
        /// Gets or sets a remote hub to join, as host:port, or null for none.
        /// </summary>
        /// <remarks>
        /// May end with the link security, as a dial-out entry of the XMSG node does: <c>host:port tls</c> runs TLS and
        /// checks the far hub's certificate with the operating system; <c>host:port tls:PIN</c> accepts exactly the
        /// certificate whose SHA-256 thumbprint is PIN, for a self-signed one. See <see cref="HubUplink"/>.
        /// </remarks>
        public string? Uplink { get; set; }

        /// <summary>
        /// Gets or sets the user this hub logs in as on a TLS uplink (a user on the FAR server), or null for no login.
        /// </summary>
        /// <remarks>
        /// Without a login the far hub takes the uplink only when it comes from its own 127.0.0.1.
        /// </remarks>
        public string? UplinkLoginUser { get; set; }

        /// <summary>
        /// Gets or sets the password of <see cref="UplinkLoginUser"/>, or null for none.
        /// </summary>
        public string? UplinkLoginPassword { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the hub also listens on its TLS port. The default is false.
        /// </summary>
        /// <remarks>
        /// The TLS port is a port of its own (<see cref="TlsPort"/> on <see cref="TlsBindAddress"/>), beside the plain
        /// port, which is not changed by it. A member on the TLS port speaks the same hello and frames inside TLS, and one
        /// from another computer must log in first (<see cref="HubLogin"/>). Needs <see cref="TlsCertificatePath"/>; an
        /// address other than loopback also needs <see cref="LoginCheck"/>.
        /// </remarks>
        public bool TlsEnabled { get; set; }

        /// <summary>
        /// Gets or sets the TLS port. The default is 5012 (5010 is the plain port, 5011 the XMSG node's program port).
        /// Zero picks a free port (tests use that).
        /// </summary>
        public int TlsPort { get; set; } = 5012;

        /// <summary>
        /// Gets or sets the local address the TLS port listens on. The default is 127.0.0.1, this computer only. Use
        /// 0.0.0.0 to let machines and hubs on other computers join; they must then log in.
        /// </summary>
        public string TlsBindAddress { get; set; } = "127.0.0.1";

        /// <summary>
        /// Gets or sets the hub's TLS certificate with its private key, a .pfx file, or null for none.
        /// </summary>
        /// <remarks>
        /// The hub logs its SHA-256 thumbprint at start: that is the PIN a far hub gives in <c>host:port tls:PIN</c> to
        /// accept a self-signed one.
        /// </remarks>
        public string? TlsCertificatePath { get; set; }

        /// <summary>
        /// Gets or sets the password of <see cref="TlsCertificatePath"/>, or null for none.
        /// </summary>
        public string? TlsCertificatePassword { get; set; }

        /// <summary>
        /// Gets or sets the check of a member's login on the TLS port, or null when there are no users to check against.
        /// </summary>
        /// <remarks>
        /// Not a saved setting: RetroServer fills it with its own user check. With none, the TLS port is allowed only on a
        /// loopback address, and a member that sends a login is refused.
        /// </remarks>
        public HubLoginCheck? LoginCheck { get; set; }

        /// <summary>
        /// Gets or sets a login check that gives the answer code itself (for example "not allowed" for a user without
        /// the Ethernet hub right), or null. When set it is used instead of <see cref="LoginCheck"/>.
        /// </summary>
        public HubLoginAnswerCheck? LoginAnswerCheck { get; set; }

        /// <summary>
        /// Gets or sets a pcap file that receives every frame, or null for no capture file.
        /// </summary>
        /// <remarks>
        /// An existing file is replaced each time the hub starts. The buffer of recent frames
        /// (<see cref="FrameBufferSize"/>) is kept either way; this file is for a complete record.
        /// </remarks>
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
        /// Gets or sets the seconds between status lines in the log. The default is 10. A line is
        /// written only when a number in it changed, so an idle hub stays quiet.
        /// </summary>
        public int StatusIntervalSeconds { get; set; } = 10;
    }
}
