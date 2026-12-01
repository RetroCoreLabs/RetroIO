//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using Microsoft.Extensions.Logging;
using RetroIO.Protocols.Econet.FileServer.Discs;
using RetroIO.Protocols.Econet.FileServer.Handlers;
using RetroIO.Protocols.Econet.FileServer.Sessions;
using RetroIO.Protocols.Econet.FileServer.Users;
using RetroIO.Protocols.Econet.Protocol.Aun;
using RetroIO.Protocols.Econet.Protocol.FileServer;
using RetroIO.Protocols.Econet.Server;

namespace RetroIO.Protocols.Econet.FileServer;

/// <summary>
/// Handles Level-3 file server operations on Econet port 0x99.
/// </summary>
/// <remarks>
/// The file server aims to answer as Acorn's Level 3 file server 1.33 does: where the Level 3
/// source has a rule, that rule wins. Commands and functions Level 3 does not have are RetroSrv
/// extensions, kept in the Extensions folders and marked with <see cref="Dispatch.CommandOrigin"/>.
/// </remarks>
public sealed class FileServerCommandHandler
{
    /// <summary>
    /// The version text the server reports when none is configured.
    /// </summary>
    public const string DefaultVersionString = "3 RetroSrv 1.0";

    private readonly FileServerContext _context;
    private readonly OsCliCommandHandler _osCli;
    private readonly ExamineCommandHandler _examine;
    private readonly FsOpCommandHandler _fsOp;
    private readonly FileIoCommandHandler _fileIo;
    private readonly ExtensionsOperationHandler _extensions;
    private readonly SjOpcodeHandler _sj;
    private readonly FreeSpaceCommandHandler _freeSpace;
    private readonly ILogger<FileServerCommandHandler> _logger;

    /// <summary>
    /// Creates the handler and the handlers for the individual opcodes.
    /// </summary>
    /// <param name="context">
    /// The shared file server context.
    /// </param>
    /// <param name="logger">
    /// The logger.
    /// </param>
    public FileServerCommandHandler(FileServerContext context, ILogger<FileServerCommandHandler> logger)
    {
        _context = context;
        _logger = logger;
        _osCli = new OsCliCommandHandler(context);
        _examine = new ExamineCommandHandler(context);
        _fsOp = new FsOpCommandHandler(context);
        _fileIo = new FileIoCommandHandler(context);
        _extensions = new ExtensionsOperationHandler(context);
        _sj = new SjOpcodeHandler(context);
        _freeSpace = new FreeSpaceCommandHandler(context);
    }

    /// <summary>
    /// Handles a file server request: a request that is too short is recorded as malformed and gets no reply, a station that is not logged in is refused for opcodes that need a login, and any other request goes to the handler for its opcode. The command is recorded in the activity log and the result is logged.
    /// </summary>
    /// <param name="request">
    /// The inbound message.
    /// </param>
    /// <returns>
    /// The reply message, or null when the request is too short to parse or no reply is built.
    /// </returns>
    public EconetMessage? Handle(EconetMessage request)
    {
        if (!FileServerRequest.TryParse(request.Payload, out FileServerRequest fsRequest))
        {
            _logger.LogWarning(
                "Rejected malformed file server request from {Net}.{Station} ({Length} bytes)",
                request.ClientNet,
                request.ClientStation,
                request.Payload.Length);
            EconetActivityRecorder.RecordMalformedCommand(
                _context.ActivityLog,
                request.ClientNet,
                request.ClientStation,
                request.Payload);
            return null;
        }

        EconetMessage? response;

        // Function 0x60, remote management (a RetroSrv extension), is decided by its own setting
        // before anything else. Off (the default), it is a function Level 3 does not have: Level 3
        // checks the function code against FCMAX before the login and answers COERRA 0x85 (Uade15).
        if (fsRequest.Opcode == FileServerOpcodes.RemoteManagement)
        {
            response = _context.Configuration.RemoteManagement
                ? _extensions.Handle(request, fsRequest)
                : BuildReply(request, fsRequest.ReplyPort, FileServerReply.Error(FileServerErrors.InvalidFunction, "F.S. Error 85"));
        }
        // With the MdfsFunctions flag clear every other operation from 64 up is answered with
        // error 0xFF "Unsupported" before anything else is looked at.
        else if (fsRequest.Opcode >= 64 && !_context.Configuration.MdfsFunctions)
            response = BuildReply(request, fsRequest.ReplyPort, FileServerReply.Error(FileServerErrors.Unsupported, "Unsupported"));
        else if (fsRequest.Opcode >= 64 && !FileServerOpcodes.IsSjOpcode(fsRequest.Opcode))
            response = BuildReply(request, fsRequest.ReplyPort, FileServerReply.Error(FileServerErrors.Unsupported, "Unsupported"));
        else if (!FileServerOpcodes.IsAllowedWithoutLogin(fsRequest.Opcode) &&
                 !_context.Sessions.IsLoggedIn(request.ClientNet, request.ClientStation))
            response = BuildReply(request, fsRequest.ReplyPort, FileServerReply.Error(FileServerErrors.WhoAreYou, FileServerErrors.WhoAreYouText));
        else
        {
            FileServerSession? session = _context.Sessions.GetSession(request.ClientNet, request.ClientStation);
            session?.ApplyWireHandles(fsRequest, _context.Configuration.ManyHandles);
            try
            {
                response = DispatchLoggedIn(request, fsRequest);
            }
            catch (UnauthorizedAccessException)
            {
                // The rights check in front of the storage refused the call: the Acorn answer is 0xBD.
                response = BuildReply(request, fsRequest.ReplyPort, FileServerReply.Error(FileServerErrors.InsufficientAccess, "Insufficient access"));
            }
            catch (RetroIO.Storage.Core.StorageNameRuleException)
            {
                // A name in a folder every protocol sees that breaks the name rule (docfx storage/name-rules.md):
                // Level 3's 0xCC "Bad file name" (DRERRA).
                response = BuildReply(request, fsRequest.ReplyPort, FileServerReply.Error(FileServerErrors.BadPath, "Bad file name"));
            }
            catch (System.IO.IOException ex) when (FileServerErrors.IsDiscFull(ex))
            {
                // The storage is out of room: Level 3's MPERRB 0xC6 "Disc full" (Uade01, ERRTAB).
                response = BuildReply(request, fsRequest.ReplyPort, FileServerReply.Error(FileServerErrors.DiscFull, "Disc full"));
            }
        }

        RecordCommand(request, fsRequest, response);

        if (response?.Payload != null)
        {
            FileServerSession? logSession = _context.Sessions.GetSession(request.ClientNet, request.ClientStation);
            bool success = EconetProtocolDiagnostics.EvaluateReplySuccess(fsRequest, response.Payload);

            // Normal operation: one short, redacted line — enough to see who did what and how it
            // ended, with no hex and no private detail. Failures log at Warning so they stand out.
            _logger.Log(
                success ? LogLevel.Information : LogLevel.Warning,
                "Econet FS {ClientNet}.{ClientStation} {OpcodeName} {Summary} -> {Result}",
                request.ClientNet,
                request.ClientStation,
                FileServerOpcodeNames.GetName(fsRequest.Opcode),
                EconetProtocolDiagnostics.FormatShortSummary(fsRequest),
                EconetProtocolDiagnostics.FormatShortResult(response.Payload, success));

            // Deep debugging only: the full byte-level request/reply trace, still redacted. Guarded
            // so the (expensive) hex formatting is skipped entirely unless Debug is enabled.
            if (_logger.IsEnabled(LogLevel.Debug))
            {
                _logger.LogDebug(
                    "Econet FS {ClientNet}.{ClientStation} {OpcodeName} detail\n  REQUEST: {RequestTrace}\n  REPLY: {ReplyTrace}",
                    request.ClientNet,
                    request.ClientStation,
                    FileServerOpcodeNames.GetName(fsRequest.Opcode),
                    EconetProtocolDiagnostics.FormatRequestTrace(fsRequest, logSession),
                    EconetProtocolDiagnostics.FormatReplyTrace(fsRequest, response.Payload, success));
            }
        }

        return response;
    }

    private EconetMessage? DispatchLoggedIn(EconetMessage request, FileServerRequest fsRequest)
    {
        switch (fsRequest.Opcode)
        {
            case FileServerOpcodes.OsCli:
                return _osCli.Handle(request, fsRequest);

            case FileServerOpcodes.ReadVersion:
                return BuildReply(request, fsRequest.ReplyPort, FileServerReply.Version(_context.VersionString));

            case FileServerOpcodes.ReadDiscNames:
                return HandleReadDiscNames(request, fsRequest);

            case FileServerOpcodes.Examine:
                return _examine.Handle(request, fsRequest);

            case FileServerOpcodes.SjOperation:
            case FileServerOpcodes.SjOperationReply:
                return _sj.Handle(request, fsRequest)!;

            case FileServerOpcodes.FreeSpace:
            case FileServerOpcodes.UserFreeSpace:
                return _freeSpace.Handle(request, fsRequest)!;

            default:
                // The indexed fsop table serves every opcode that was migrated out of the old
                // MiscOpcodeHandler (now gone). Empty slots return null and fall through to the
                // FileIo handler, which owns the open/close/save/load channel opcodes. The two sets
                // are disjoint, so table lookup can never steal a FileIo opcode; anything neither
                // handles is a genuine "unsupported" opcode.
                EconetMessage? fsOpResponse = _fsOp.Handle(request, fsRequest);
                if (fsOpResponse != null)
                    return fsOpResponse;

                EconetMessage? fileIoResponse = _fileIo.Handle(request, fsRequest);
                if (fileIoResponse != null)
                    return fileIoResponse;

                // Level 3 answers a function code it does not have with COERRA 0x85 (Uade01). The
                // number is not in ERRTAB, so the text is "F.S. Error 85" (EXTERR, ERRMSG in Uade20).
                return BuildReply(
                    request,
                    fsRequest.ReplyPort,
                    FileServerReply.Error(FileServerErrors.InvalidFunction, "F.S. Error 85"));
        }
    }

    private void RecordCommand(EconetMessage request, FileServerRequest fsRequest, EconetMessage? response)
    {
        if (_context.ActivityLog == null || response == null)
            return;

        FileServerSession? session = _context.Sessions.GetSession(request.ClientNet, request.ClientStation);
        string username = session?.Username ?? string.Empty;
        EconetActivityRecorder.RecordCommand(
            _context.ActivityLog,
            request.ClientNet,
            request.ClientStation,
            username,
            fsRequest,
            response.Payload,
            session,
            request.Sequence);
    }

    private EconetMessage HandleReadDiscNames(EconetMessage request, FileServerRequest fsRequest)
    {
        ReadOnlySpan<byte> parameters = fsRequest.Parameters;
        byte start = parameters.Length > 0 ? parameters[0] : (byte)0;
        byte count = parameters.Length > 1 ? parameters[1] : (byte)1;

        EconetUserProfile? profile = null;
        FileServerSession? session = _context.Sessions.GetSession(request.ClientNet, request.ClientStation);
        if (session != null)
            profile = _context.Users.GetProfile(session.RetroUserId);

        ushort discMask = profile?.DiscMask ?? 0xFFFF;
        IReadOnlyList<DiscEntry> visible = _context.Discs.GetVisibleDiscs(discMask, start, count);
        DiscNameEntry[] discs = new DiscNameEntry[visible.Count];
        for (int i = 0; i < visible.Count; i++)
            discs[i] = new DiscNameEntry((byte)visible[i].Index, visible[i].AcornName);

        return BuildReply(request, fsRequest.ReplyPort, FileServerReply.DiscNames(discs));
    }

    private static EconetMessage BuildReply(EconetMessage request, byte replyPort, byte[] payload)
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
