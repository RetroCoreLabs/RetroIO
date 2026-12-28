//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Net.Sockets;

namespace RetroIO.Network.Nat
{
    /// <summary>
    /// A port of this computer that waits for the data connection of an FTP server to a guest, see <see cref="NatFtpCommands"/>.
    /// </summary>
    /// <param name="Listener">
    /// The listening socket.
    /// </param>
    /// <param name="Control">
    /// The control connection on which the guest asked for it.
    /// </param>
    /// <param name="GuestPort">
    /// The port of the guest.
    /// </param>
    /// <param name="ClosesAt">
    /// When it is given up, in host milliseconds.
    /// </param>
    internal sealed record NatFtpPort(Socket Listener, NatTcpConnection Control, ushort GuestPort, long ClosesAt);
}
