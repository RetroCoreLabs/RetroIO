//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using RetroIO.Protocols.Econet.Common;
using RetroIO.Protocols.Econet.FileServer.Configuration;
using RetroIO.Protocols.Econet.FileServer.Dispatch;
using RetroIO.Protocols.Econet.FileServer.Users;
using RetroIO.Protocols.Econet.Protocol.FileServer;

namespace RetroIO.Protocols.Econet.FileServer.Operations;

/// <summary>
/// <c>SetUserFreeSpace</c> (fsop 0x1F) — a system user sets another user's free space.
/// </summary>
/// <remarks>
/// As Acorn's Level 3 file server (WRFREE in Uade18, ATWRIT in Uade0FA of the 1.33 source): the
/// arguments are 4 bytes of free space, low byte first, then the user name ended by CR. The value is
/// stored in the shared user store (metadata <c>econet.freeSpace</c>) and a save that does not fit is
/// refused with 0x5C "Insufficient space".
/// <para>
/// In the Pi Econet Bridge dialect (<see cref="FileServerConfiguration.Dialect"/>) it answers success
/// and stores nothing, as that bridge's manual says: "SETFREE will appear to complete but achieve
/// nothing". RetroIO did the same before 2026-11-30.
/// </para>
/// </remarks>
public sealed class SetUserFreeSpaceOperation : IFileServerOperation
{
    /// <summary>
    /// Gets the fsop byte this operation serves: <see cref="FileServerOpcodes.SetUserFreeSpace"/> (0x1F).
    /// The dispatcher uses it directly as the table index.
    /// </summary>
    public byte Opcode => FileServerOpcodes.SetUserFreeSpace;

    /// <summary>
    /// Gets <c>true</c>: the operation needs a logged-in caller.
    /// </summary>
    public bool RequiresLogin => true;

    /// <summary>
    /// Gets <c>true</c>: only a system user may run this operation; everyone else gets 0xBA
    /// "Insufficient privilege" (CHKPRV in Uade0FA).
    /// </summary>
    public bool RequiresSystem => true;

    /// <summary>
    /// Stores the free space for the named user.
    /// </summary>
    /// <param name="call">
    /// Everything the operation needs: the request, the decoded header, the session, and services.
    /// </param>
    /// <returns>
    /// Success; 0xFE "Bad Command" when the arguments are too short; or 0xBC "User not known".
    /// Always success in the Pi Econet Bridge dialect.
    /// </returns>
    public byte[] Execute(in FsOpCall call)
    {
        if (call.Context.Configuration.Dialect == FileServerDialect.PiEconetBridge)
            return FileServerReply.Success();

        ReadOnlySpan<byte> p = call.FsRequest.Parameters;
        if (p.Length < 5)
            return FileServerReply.Error(FileServerErrors.BadCommand, FileServerErrors.BadCommandText);

        uint space = (uint)(p[0] | (p[1] << 8) | (p[2] << 16) | (p[3] << 24));
        string name = AcornPath.ReadCrTerminatedString(p.Slice(4)).Trim();

        if (!call.Context.Users.TryGetProfileByUsername(name, out EconetUserProfile? profile)
            || profile == null
            || !call.Context.Users.TrySetFreeSpace(profile.UserId, space))
        {
            return FileServerReply.Error(FileServerErrors.UserNotKnown, "User not known");
        }

        return FileServerReply.Success();
    }
}