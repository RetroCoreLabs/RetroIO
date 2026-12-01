//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Text;
using RetroIO.Protocols.Econet.Common;
using RetroIO.Protocols.Econet.FileServer.Sessions;
using RetroIO.Protocols.Econet.FileServer.Users;
using RetroIO.Protocols.Econet.Protocol.Aun;
using RetroIO.Protocols.Econet.Protocol.FileServer;
using RetroIO.Protocols.Econet.Server;

namespace RetroIO.Protocols.Econet.FileServer.Handlers;

/// <summary>
/// Function 0x60, remote management: a system user reads and changes the file server from a BBC.
/// </summary>
/// <remarks>
/// <para>
/// RetroSrv extension: Level 3 has no such function (its function table, FNTAB in Uade15 of the 1.33
/// source, ends at 34). It lets a system user read the server's version, look up a user, read and
/// set the server's parameters, shut the file server down and log stations off. It is off unless
/// the server setting RemoteManagement is on (econet-config.json, --Econet:RemoteManagement, or the
/// admin tool's Econet settings); when off, the dispatcher answers 0x85 as Level 3 does for a
/// function it does not have. It behaves as the public Pi Econet Bridge user manual describes, so
/// users of that system, and its BBC program for these calls, find it familiar.
/// </para>
/// <para>
/// Every sub-code needs a logged-on system user, 0 to 15 included: 0xBF "Who are you?" without a
/// session, 0xBA "Insufficient privilege" for any other user (Level 3's CHKPRV answer). Sub-code 20
/// logs off through <see cref="EconetLogOff"/>, the routine <c>*FLOG</c> and the admin tool use.
/// </para>
/// </remarks>
public sealed class ExtensionsOperationHandler
{
    /// <summary>
    /// The version text sub-code 0 answers.
    /// </summary>
    public const string VersionText = "RetroSrv 1.0";

    private readonly FileServerContext _context;

    /// <summary>
    /// Creates the handler.
    /// </summary>
    /// <param name="context">
    /// The shared file server context.
    /// </param>
    public ExtensionsOperationHandler(FileServerContext context)
    {
        _context = context;
    }

    /// <summary>
    /// Runs the sub-code selected by the first parameter byte, for a logged-on system user.
    /// </summary>
    /// <param name="request">
    /// The inbound message.
    /// </param>
    /// <param name="fsRequest">
    /// The decoded file server request.
    /// </param>
    /// <returns>
    /// The reply message.
    /// </returns>
    public EconetMessage Handle(EconetMessage request, FileServerRequest fsRequest)
    {
        byte arg = fsRequest.Parameters.Length > 0 ? fsRequest.Parameters[0] : (byte)0;
        FileServerSession? session = _context.Sessions.GetSession(request.ClientNet, request.ClientStation);

        if (session == null)
            return Reply(request, fsRequest.ReplyPort, FileServerReply.Error(FileServerErrors.WhoAreYou, FileServerErrors.WhoAreYouText));

        if (!session.IsAdmin)
            return Reply(request, fsRequest.ReplyPort, FileServerReply.Error(FileServerErrors.InsufficientPrivilege, "Insufficient privilege"));

        switch (arg)
        {
            case 0:
                return Reply(request, fsRequest.ReplyPort, FileServerReply.Version(VersionText));
            case 1:
                // "Shut down the computer the bridge runs on." A file server running inside RetroServer
                // must never switch off the machine it runs on, and stopping the server is the admin
                // tool's job, so this answers success and does nothing.
                return Reply(request, fsRequest.ReplyPort, FileServerReply.Success());
            case 16:
                return HandleUserLookup(request, fsRequest);
            case 17:
                return Reply(request, fsRequest.ReplyPort, FileServerReply.WithReturnCode(0, _context.Configuration.ToConfigReplyBytes()));
            case 18:
                // The server answers 0xFF "Bad filename length" and changes nothing.
                if (fsRequest.Parameters.Length > 1 && !_context.Configuration.ApplyConfigBytes(fsRequest.Parameters.Slice(1)))
                    return Reply(request, fsRequest.ReplyPort, FileServerReply.Error(FileServerErrors.Unsupported, "Bad filename length"));
                return Reply(request, fsRequest.ReplyPort, FileServerReply.Success());
            case 19:
                // The server answers with the text "Fileserver at net.stn shutting down" and a carriage return,
                // then logs off every station.
                string shutdownText = "Fileserver at " + _context.ServerNet + "." + _context.ServerStation + " shutting down";
                EconetMessage shutdownReply = Reply(request, fsRequest.ReplyPort, FileServerReply.Version(shutdownText));
                EconetLogOff.LogOffAll(_context);
                return shutdownReply;
            case 20:
                return HandleForceLogoff(request, fsRequest);
            default:
                return Reply(request, fsRequest.ReplyPort, FileServerReply.Success());
        }
    }

    private EconetMessage HandleUserLookup(EconetMessage request, FileServerRequest fsRequest)
    {
        if (fsRequest.Parameters.Length < 2)
            return Reply(request, fsRequest.ReplyPort, FileServerReply.Error(FileServerErrors.BadCommand, FileServerErrors.BadCommandText));

        string username = AcornPath.ReadCrTerminatedString(fsRequest.Parameters.Slice(1));
        if (!_context.Users.TryGetProfileByUsername(username, out EconetUserProfile? profile) || profile == null)
            return Reply(request, fsRequest.ReplyPort, FileServerReply.Error(FileServerErrors.NotFound, "Not found"));

        byte[] reply =
        [
            0,
            0,
            (byte)profile.UserIndex,
            (byte)(profile.UserIndex >> 8),
            profile.Privilege,
            profile.Privilege2,
        ];
        return Reply(request, fsRequest.ReplyPort, reply);
    }

    private EconetMessage HandleForceLogoff(EconetMessage request, FileServerRequest fsRequest)
    {
        if (fsRequest.Parameters.Length < 2)
            return Reply(request, fsRequest.ReplyPort, FileServerReply.Error(FileServerErrors.BadCommand, FileServerErrors.BadCommandText));

        byte secArg = fsRequest.Parameters[1];
        int count = secArg switch
        {
            0 => LogoffByUsername(fsRequest),
            1 => LogoffByUserIndex(fsRequest),
            2 => LogoffByStation(fsRequest),
            _ => 0,
        };

        return Reply(request, fsRequest.ReplyPort, FileServerReply.LogoffCount(count));
    }

    private int LogoffByUsername(FileServerRequest fsRequest)
    {
        if (fsRequest.Parameters.Length < 3)
            return 0;

        string username = AcornPath.ReadCrTerminatedString(fsRequest.Parameters.Slice(2));
        return EconetLogOff.LogOffUser(_context, username);
    }

    private int LogoffByUserIndex(FileServerRequest fsRequest)
    {
        if (fsRequest.Parameters.Length < 4)
            return 0;

        ushort userIndex = (ushort)(fsRequest.Parameters[2] | (fsRequest.Parameters[3] << 8));
        return EconetLogOff.LogOffUserIndex(_context, userIndex);
    }

    private int LogoffByStation(FileServerRequest fsRequest)
    {
        if (fsRequest.Parameters.Length < 4)
            return 0;

        return EconetLogOff.LogOffStation(_context, fsRequest.Parameters[2], fsRequest.Parameters[3]);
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
