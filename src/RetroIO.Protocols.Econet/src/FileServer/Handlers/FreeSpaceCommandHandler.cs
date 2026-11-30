//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.IO;
using RetroIO.Protocols.Econet.Common;
using RetroIO.Protocols.Econet.FileServer.Configuration;
using RetroIO.Protocols.Econet.FileServer.Discs;
using RetroIO.Protocols.Econet.FileServer.Sessions;
using RetroIO.Protocols.Econet.Protocol.Aun;
using RetroIO.Protocols.Econet.Protocol.FileServer;
using RetroIO.Protocols.Econet.Server;
using RetroIO.Storage.Core;

namespace RetroIO.Protocols.Econet.FileServer.Handlers;

/// <summary>
/// Free space (0x1A) and user free-space stub (0x1E) per protocol analysis §6.3.
/// </summary>
public sealed class FreeSpaceCommandHandler
{
    private readonly FileServerContext _context;

    /// <summary>
    /// Creates the handler.
    /// </summary>
    /// <param name="context">
    /// The shared file server context.
    /// </param>
    public FreeSpaceCommandHandler(FileServerContext context)
    {
        _context = context;
    }

    /// <summary>
    /// Answers the FreeSpace and UserFreeSpace opcodes.
    /// </summary>
    /// <param name="request">
    /// The inbound message.
    /// </param>
    /// <param name="fsRequest">
    /// The decoded file server request.
    /// </param>
    /// <returns>
    /// The reply message, or null for any other opcode.
    /// </returns>
    public EconetMessage? Handle(EconetMessage request, FileServerRequest fsRequest)
    {
        return fsRequest.Opcode switch
        {
            FileServerOpcodes.FreeSpace => HandleDiscFreeSpace(request, fsRequest),
            FileServerOpcodes.UserFreeSpace => HandleUserFreeSpace(request, fsRequest),
            _ => null,
        };
    }

    // Function 30, read a user's free space: Level 3 RDFREE (Uade18). Any logged-in user may ask; the
    // argument is the user name ended by CR, and the reply is the 4 bytes of free space, low byte first.
    // In the Pi Econet Bridge dialect the answer is the fixed one RetroIO gave before 2026-11-30: that
    // bridge's manual says "READFREE will return something, but it will be erroneous".
    private EconetMessage HandleUserFreeSpace(EconetMessage request, FileServerRequest fsRequest)
    {
        FileServerSession? session = _context.Sessions.GetSession(request.ClientNet, request.ClientStation);
        if (session == null)
            return Reply(request, fsRequest.ReplyPort, FileServerReply.Error(FileServerErrors.WhoAreYou, FileServerErrors.WhoAreYouText));

        if (_context.Configuration.Dialect == FileServerDialect.PiEconetBridge)
            return Reply(request, fsRequest.ReplyPort, FileServerReply.UserFreeSpaceFixed());

        string name = fsRequest.Parameters.Length > 0
            ? AcornPath.ReadCrTerminatedString(fsRequest.Parameters).Trim()
            : string.Empty;

        if (!_context.Users.TryGetProfileByUsername(name, out Users.EconetUserProfile? profile)
            || profile == null
            || !_context.Users.TryGetFreeSpace(profile.UserId, out uint free))
        {
            return Reply(request, fsRequest.ReplyPort, FileServerReply.Error(FileServerErrors.UserNotKnown, "User not known"));
        }

        return Reply(request, fsRequest.ReplyPort, FileServerReply.UserFreeSpace(free));
    }
    private EconetMessage HandleDiscFreeSpace(EconetMessage request, FileServerRequest fsRequest)
    {
        FileServerSession? session = _context.Sessions.GetSession(request.ClientNet, request.ClientStation);
        if (session == null)
            return Reply(request, fsRequest.ReplyPort, FileServerReply.Error(FileServerErrors.WhoAreYou, FileServerErrors.WhoAreYouText));

        string discReference = fsRequest.Parameters.Length > 0
            ? AcornPath.ReadCrTerminatedString(fsRequest.Parameters)
            : string.Empty;

        DiscEntry? disc;
        if (string.IsNullOrWhiteSpace(discReference))
            disc = _context.Discs.GetByIndex(session.CurrentDisc);
        else if (!_context.Discs.TryFind(discReference, out disc))
            return Reply(request, fsRequest.ReplyPort, FileServerReply.Error(FileServerErrors.Unsupported, "No such disc"));

        if (disc == null)
            return Reply(request, fsRequest.ReplyPort, FileServerReply.Error(FileServerErrors.Unsupported, "No such disc"));

        string discPath = _context.Discs.GetDiscDirectoryPath(disc.Index);
        if (!TryQueryDiscSpace(session.Caller, discPath, out uint free, out uint extent))
        {
            free = UnknownSpaceSectors;
            extent = UnknownSpaceSectors;
        }

        // Wire-format divergence (task 0.4): the later FS returns free + total-extent (8 bytes); the
        // 1983 AUG returned ONLY the 3-byte free-block count. Default (LaterFS) keeps the verified
        // 8-byte frame; a client pinned to Classic1983 gets the 5-byte free-only frame.
        Configuration.WireProfile profile = _context.WireProfiles.Resolve(request.ClientNet, request.ClientStation);
        byte[] payload = profile == Configuration.WireProfile.Classic1983
            ? FileServerReply.DiscFreeSpaceClassic1983(free)
            : FileServerReply.DiscFreeSpace(free, extent);
        return Reply(request, fsRequest.ReplyPort, payload);
    }

    /// <summary>
    /// The space given, free and in all, when the disc's storage cannot tell its own: 100 MB in
    /// sectors of 256 bytes.
    /// </summary>
    /// <remarks>
    /// Ronny, 2026-11-29: a size that looks big for a 1980s file server, so a save is not refused
    /// for want of room. Storage that cannot tell today: a remote source that has no call for it
    /// (FTP, SFTP, TNFS, Econet, a ZIP file), and a few disk formats not yet counted (FILE-SOURCES.md
    /// item 7).
    /// </remarks>
    public const uint UnknownSpaceSectors = 100 * 1024 * 1024 / 256;

    private bool TryQueryDiscSpace(ISecurityContext caller, string discPath, out uint free, out uint extent)
    {
        free = 0;
        extent = 0;
        try
        {
            // The disc's own storage answers (a host folder's drive, a disk image, a TNFS share), not
            // the drive this computer runs on.
            if (!_context.FileSystem.TryGetSpace(caller, discPath, out long freeBytes, out long totalBytes))
                return false;

            long freeUnits = freeBytes / 256;
            long extentUnits = totalBytes / 256;
            if (freeUnits > 0x7FFFFF)
                freeUnits = 0x7FFFFF;
            if (extentUnits > 0x7FFFFF)
                extentUnits = 0x7FFFFF;

            free = (uint)freeUnits;
            extent = (uint)extentUnits;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static EconetMessage Reply(EconetMessage request, byte replyPort, byte[] payload)
    {
        return new EconetMessage
        {
            PacketType = AunPacketType.Unicast,
            EconetPort = replyPort,
            Control = 0x80,
            Sequence = request.Sequence,
            Payload = payload,
            ClientAddress = request.ClientAddress,
            ClientPort = request.ClientPort,
            ClientNet = request.ClientNet,
            ClientStation = request.ClientStation,
            Transport = request.Transport,
        };
    }
}
