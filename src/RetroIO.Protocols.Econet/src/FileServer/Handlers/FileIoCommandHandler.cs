//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using RetroIO.Protocols.Econet.Common;
using RetroIO.Protocols.Econet.FileServer.Bulk;
using RetroIO.Protocols.Econet.FileServer.Configuration;
using RetroIO.Protocols.Econet.FileServer.Handles;
using RetroIO.Protocols.Econet.FileServer.Metadata;
using RetroIO.Protocols.Econet.FileServer.Paths;
using RetroIO.Protocols.Econet.FileServer.Sessions;
using RetroIO.Protocols.Econet.Protocol.Aun;
using RetroIO.Protocols.Econet.Protocol.FileServer;
using RetroIO.Protocols.Econet.Server;
using RetroIO.Security.Implementation.Auditing;
using RetroIO.Storage.Core;

namespace RetroIO.Protocols.Econet.FileServer.Handlers;

/// <summary>
/// Handles the file opcodes Load, LoadAs, Save, CreateFile, Open, Close, Delete, CreateDir and Bye.
/// </summary>
public sealed class FileIoCommandHandler
{
    private readonly FileServerContext _context;

    /// <summary>
    /// Creates the handler.
    /// </summary>
    /// <param name="context">
    /// The shared file server context.
    /// </param>
    public FileIoCommandHandler(FileServerContext context)
    {
        _context = context;
    }

    /// <summary>
    /// Runs the handler for the opcode of the request.
    /// </summary>
    /// <param name="request">
    /// The inbound message.
    /// </param>
    /// <param name="fsRequest">
    /// The decoded file server request.
    /// </param>
    /// <returns>
    /// The reply message, or null when the opcode is not one this handler serves.
    /// </returns>
    public EconetMessage? Handle(EconetMessage request, FileServerRequest fsRequest)
    {
        switch (fsRequest.Opcode)
        {
            case FileServerOpcodes.Load:
            case FileServerOpcodes.LoadAs:
                return HandleLoad(request, fsRequest);
            case FileServerOpcodes.Save:
            case FileServerOpcodes.CreateFile:
                return HandleSave(request, fsRequest);
            case FileServerOpcodes.Open:
                return HandleOpen(request, fsRequest);
            case FileServerOpcodes.Close:
                return HandleClose(request, fsRequest);
            case FileServerOpcodes.Delete:
                return HandleDelete(request, fsRequest);
            case FileServerOpcodes.CreateDir:
                return HandleCreateDir(request, fsRequest);
            case FileServerOpcodes.Bye:
                return HandleBye(request, fsRequest);
            default:
                return null;
        }
    }

    private EconetMessage HandleLoad(EconetMessage request, FileServerRequest fsRequest)
    {
        FileServerSession? session = _context.Sessions.GetSession(request.ClientNet, request.ClientStation);
        if (session == null)
            return Reply(request, fsRequest.ReplyPort, FileServerReply.Error(FileServerErrors.WhoAreYou, FileServerErrors.WhoAreYouText));

        if (!FileServerBulkPacketLayout.TryParseLoad(fsRequest.Raw, out byte dataPort, out byte relativeTo, out string filename))
            return Reply(request, fsRequest.ReplyPort, FileServerReply.Error(FileServerErrors.BadCommand, FileServerErrors.BadCommandText));

        // fsop 0x05 (*RUN / load-and-run): BBCs send the whole command line — truncate at the first space,
        // then search the library if the file is not found in the current directory.
        bool loadAsCommand = fsRequest.Opcode == FileServerOpcodes.LoadAs;
        if (loadAsCommand)
        {
            int space = filename.IndexOf(' ');
            if (space >= 0)
                filename = filename.Substring(0, space);
        }

        // The directory handle in the request is a bit mask unless ManyHandle is set.
        relativeTo = AcornFileHandles.DivHandle(relativeTo, _context.Configuration.ManyHandles);
        // Owner or public by the path the file is reached through (from $ even the owner is public).
        ISecurityContext caller = PathResolver.CallerFor(session, filename, relativeTo);
        bool found = _context.Paths.TryResolve(session, filename, relativeTo, out string unixPath, out _, out _) &&
            _context.FileSystem.FileExists(caller, unixPath);
        // The library is searched when the file is not in the current directory, for a
        // *RUN (load as command) and also for every load when the MdfsFunctions flag is set.
        if (!found && (loadAsCommand || _context.Configuration.MdfsFunctions))
        {
            caller = PathResolver.CallerFor(session, filename, session.LibHandle);
            found = _context.Paths.TryResolve(session, filename, session.LibHandle, out unixPath, out _, out _) &&
                _context.FileSystem.FileExists(caller, unixPath);
        }

        // A load of a folder: Level 3 LODERA 0xB5 "Is a directory" (Uade01; the TYPDIR check in Uade16A).
        if (!found && _context.Paths.TryResolve(session, filename, relativeTo, out string folderPath, out _, out _) &&
            _context.FileSystem.DirectoryExists(caller, folderPath))
        {
            return Reply(request, fsRequest.ReplyPort, FileServerReply.Error(FileServerErrors.IsADirectory, "Is a directory"));
        }

        if (!found)
        {
            EconetSecurityAudit.EmitFileAccessAsync(
                _context.SecurityEvents, session, SecurityEventType.FileRead, filename,
                request.ClientAddress?.ToString() ?? "UNKNOWN", false, "Not found").AsTask().GetAwaiter().GetResult();
            return Reply(request, fsRequest.ReplyPort, FileServerReply.Error(FileServerErrors.NotFound, "Not found"));
        }

        EconetSecurityAudit.EmitFileAccessAsync(
            _context.SecurityEvents, session, SecurityEventType.FileRead, unixPath,
            request.ClientAddress?.ToString() ?? "UNKNOWN", true).AsTask().GetAwaiter().GetResult();

        RetroIO.Server.Core.FileSystem.BackendFileInfo? info = _context.FileSystem.GetFileInfo(caller, unixPath);
        int length = (int)(info?.Length ?? 0);
        byte[] fileBytes = new byte[length];
        using (FileStream stream = _context.FileSystem.OpenFile(caller, unixPath, FileMode.Open, FileAccess.Read))
        {
            int read = stream.Read(fileBytes, 0, length);
            if (read != length)
                length = read;
        }

        Queue<BulkPacket> queue = new Queue<BulkPacket>();
        int offset = 0;
        while (offset < length)
        {
            int chunkSize = Math.Min(BulkTransferManager.MaxChunkSize, length - offset);
            byte[] chunk = new byte[chunkSize];
            fileBytes.AsSpan(offset, chunkSize).CopyTo(chunk);
            queue.Enqueue(new BulkPacket
            {
                EconetPort = dataPort,
                Control = 0x80,
                Sequence = request.Sequence + (uint)(offset / BulkTransferManager.MaxChunkSize) + 1,
                Payload = chunk,
            });
            offset += chunkSize;
        }

        queue.Enqueue(new BulkPacket
        {
            EconetPort = fsRequest.ReplyPort,
            Control = 0x80,
            Sequence = request.Sequence + 1000,
            Payload = [0, 0],
        });

        _context.BulkTransfers.RegisterLoadTransfer(new OutboundLoadTransfer
        {
            ClientNet = request.ClientNet,
            ClientStation = request.ClientStation,
            DataPort = dataPort,
            ReplyPort = fsRequest.ReplyPort,
            TriggerSequence = request.Sequence,
            Queue = queue,
            FilePath = filename.Length > 0 ? filename : unixPath,
            TotalBytes = length,
            Username = session.Username,
        });

        // Load: the metadata reply carries the file's real load/exec/length/access/date so the
        // BBC can place the image and (for CHAIN/*RUN) obtain the execution address.
        AcornAttributeStore.TryReadAttributes(_context.FileSystem, caller, unixPath, out uint load, out uint exec, out _, out byte access);
        byte day = 0;
        byte monthYear = 0;
        if (info?.LastWriteTimeUtc != null)
            AcornPath.EncodeFileDate(info.LastWriteTimeUtc.Value, out day, out monthYear);

        byte[] metadata = FileServerReply.LoadMetadata(load, exec, length, access, day, monthYear);
        return Reply(request, fsRequest.ReplyPort, metadata);
    }

    private EconetMessage HandleSave(EconetMessage request, FileServerRequest fsRequest)
    {
        FileServerSession? session = _context.Sessions.GetSession(request.ClientNet, request.ClientStation);
        if (session == null)
            return Reply(request, fsRequest.ReplyPort, FileServerReply.Error(FileServerErrors.WhoAreYou, FileServerErrors.WhoAreYouText));

        if (!FileServerBulkPacketLayout.TryParseSave(
                fsRequest.Raw,
                out byte ackPort,
                out uint load,
                out uint exec,
                out int length,
                out string filename))
        {
            return Reply(request, fsRequest.ReplyPort, FileServerReply.Error(FileServerErrors.BadCommand, FileServerErrors.BadCommandText));
        }

        if (!_context.Paths.TryResolve(session, filename, out string unixPath, out _, out _))
            unixPath = _context.FileSystem.CombinePath(session.CurrentDirectoryUnix, AcornPath.AcornToUnixRelative(filename));

        // Owner or public by the path the file is saved through (from $ even the owner is public).
        ISecurityContext caller = PathResolver.CallerFor(session, filename);
        // A saved file gets owner read and write only: Acorn's Level 3 file server 1.25 gave a newly
        // saved file the Examine access 0Ch, WR/ (measured under BeebEm, 2026-11-30, fixture
        // level3-1.25-examine.bin), which is the default file access of the configuration.
        byte defaultAccess = _context.Configuration.DefaultFilePerm;

        // Saving over a locked file: Level 3 RETAIN (Uade0EA) runs DELCHK on an entry that already
        // exists, which gives DRERRG 0xC3 "Entry locked". This covers Save (1) and Create (29).
        if (_context.FileSystem.FileExists(caller, unixPath) && AcornAttributeStore.IsLocked(_context.FileSystem, caller, unixPath))
            return Reply(request, fsRequest.ReplyPort, FileServerReply.Error(FileServerErrors.EntryLocked, "Entry locked"));

        // The user's space: Level 3 MPCRSP (Uade10) takes the new length from the saver's free space
        // and answers MPERRN 0x5C "Insufficient space" when it does not fit. That check comes before
        // RETAIN gives back the space of a file saved over, so the old file does not help the new one fit.
        long oldLength = 0;
        if (_context.FileSystem.FileExists(caller, unixPath))
            oldLength = _context.FileSystem.GetFileInfo(caller, unixPath)?.Length ?? 0;

        // The Pi Econet Bridge dialect keeps no per-user space (its manual: "One function not
        // implemented is user quotas"), so nothing is taken or given back there.
        bool countSpace = _context.Configuration.Dialect == FileServerDialect.Level3;
        if (countSpace && !_context.Users.TryTakeSpace(session.RetroUserId, length < 0 ? 0 : length))
            return Reply(request, fsRequest.ReplyPort, FileServerReply.Error(FileServerErrors.InsufficientSpace, "Insufficient space"));

        if (countSpace)
            _context.Users.GiveBackSpace(session.RetroUserId, oldLength);

        if (length <= 0)
        {
            using (FileStream stream = _context.FileSystem.OpenFile(caller, unixPath, FileMode.Create, FileAccess.Write))
            {
            }

            // The user who saves a file becomes its owner.
            AcornAttributeStore.WriteAttributes(_context.FileSystem, caller, unixPath, load, exec, defaultAccess, session.UserIndex);
            AcornPath.EncodeFileDate(_context.ServerClock.UtcNow, out byte day, out byte monthYear);

            // Create (function 29) sends one short reply with return code 0 (Level 3 source,
            // FileServer 1.33, SAVE: a create clears the command code and goes to the final reply).
            if (fsRequest.Opcode == FileServerOpcodes.CreateFile)
            {
                return Reply(
                    request,
                    fsRequest.ReplyPort,
                    FileServerReply.SaveCreateComplete(defaultAccess, day, monthYear));
            }

            // A Save of no bytes gets the first reply and then the final reply, with no data in
            // between: measured on Level 3 1.25 (final reply 03 00 70 3C 6D) and in its source
            // (SAVE, "Check if zero length file ... send final reply"). The data port in the first
            // reply is not used, so it is not kept.
            byte unusedPort = 0;
            if (_context.BulkTransfers.TryAllocatePort(out byte freePort))
            {
                unusedPort = freePort;
                _context.BulkTransfers.ReleasePort(freePort);
            }

            EconetMessage final = Reply(request, fsRequest.ReplyPort, FileServerReply.SaveZeroLengthComplete(defaultAccess, day, monthYear));
            EconetMessage first = Reply(request, fsRequest.ReplyPort, FileServerReply.SaveSetup(unusedPort, _context.Configuration.SaveWindow));
            return new EconetMessage
            {
                PacketType = first.PacketType,
                EconetPort = first.EconetPort,
                Control = first.Control,
                Sequence = first.Sequence,
                Payload = first.Payload,
                ClientAddress = first.ClientAddress,
                ClientPort = first.ClientPort,
                ClientNet = first.ClientNet,
                ClientStation = first.ClientStation,
                Transport = first.Transport,
                FollowUp = final,
            };
        }

        if (!_context.BulkTransfers.TryAllocatePort(out byte bulkPort))
            return Reply(request, fsRequest.ReplyPort, FileServerReply.Error(FileServerErrors.TooManyOpenFiles, "Too many open files"));

        FileStream saveStream = _context.FileSystem.OpenFile(caller, unixPath, FileMode.Create, FileAccess.Write);
        _context.BulkTransfers.RegisterSaveTransfer(new InboundSaveTransfer
        {
            Caller = caller,
            ClientNet = request.ClientNet,
            ClientStation = request.ClientStation,
            BulkPort = bulkPort,
            AckPort = ackPort,
            ReplyPort = fsRequest.ReplyPort,
            Stream = saveStream,
            Remaining = length,
            ExpectedBytes = length,
            UnixPath = unixPath,
            AcornFilename = filename,
            LoadAddress = load,
            ExecAddress = exec,
            Username = session.Username,
            OwnerId = session.UserIndex,
        });

        return Reply(request, fsRequest.ReplyPort, FileServerReply.SaveSetup(bulkPort, _context.Configuration.SaveWindow));
    }

    private EconetMessage HandleOpen(EconetMessage request, FileServerRequest fsRequest)
    {
        FileServerSession? session = _context.Sessions.GetSession(request.ClientNet, request.ClientStation);
        if (session == null)
            return Reply(request, fsRequest.ReplyPort, FileServerReply.Error(FileServerErrors.WhoAreYou, FileServerErrors.WhoAreYouText));

        ReadOnlySpan<byte> parameters = fsRequest.Parameters;
        bool mustExist = parameters.Length > 0 && parameters[0] != 0;
        bool readOnly = parameters.Length > 1 && parameters[1] != 0;
        string filename = parameters.Length > 2 ? AcornPath.ReadCrTerminatedString(parameters.Slice(2)) : string.Empty;

        bool resolved = _context.Paths.TryResolve(session, filename, out string unixPath, out _, out _);

        // Owner or public by the path the file is reached through (from $ even the owner is public).
        ISecurityContext caller = PathResolver.CallerFor(session, filename);

        // With the MdfsFunctions flag set, a file that has to exist and is not in the
        // current directory is looked for in the library.
        if (mustExist && _context.Configuration.MdfsFunctions &&
            (!resolved || !_context.FileSystem.FileExists(caller, unixPath)) &&
            _context.Paths.TryResolve(session, filename, session.LibHandle, out string libraryPath, out _, out _) &&
            _context.FileSystem.FileExists(caller, libraryPath))
        {
            unixPath = libraryPath;
            resolved = true;
            caller = PathResolver.CallerFor(session, filename, session.LibHandle);
        }

        if (!resolved)
            return Reply(request, fsRequest.ReplyPort, FileServerReply.Error(FileServerErrors.NotFound, "Not found"));

        if (mustExist && !_context.FileSystem.FileExists(caller, unixPath))
            return Reply(request, fsRequest.ReplyPort, FileServerReply.Error(FileServerErrors.NotFound, "Not found"));

        FileMode mode = mustExist ? FileMode.Open : FileMode.Create;
        FileAccess access = readOnly ? FileAccess.Read : FileAccess.ReadWrite;

        // The server answers 0xC0 "Too many open files" when no handle is free.
        byte handle = _context.Handles.AllocateHandle(request.ClientNet, request.ClientStation, _context.Configuration.ManyHandles);
        if (handle == 0)
            return Reply(request, fsRequest.ReplyPort, FileServerReply.Error(FileServerErrors.TooManyOpenFiles, "Too many open files"));

        FileStream stream = _context.FileSystem.OpenFile(caller, unixPath, mode, access);
        if (!_context.Handles.TryOpen(handle, unixPath, stream, readOnly, request.ClientNet, request.ClientStation, out _))
        {
            stream.Dispose();
            return Reply(request, fsRequest.ReplyPort, FileServerReply.Error(FileServerErrors.AlreadyOpen, "Already open"));
        }

        // The reply carries the handle as a bit mask unless ManyHandle is set.
        byte[] payload = [0, 0, AcornFileHandles.MulHandle(handle, _context.Configuration.ManyHandles)];
        return Reply(request, fsRequest.ReplyPort, payload);
    }

    private EconetMessage HandleClose(EconetMessage request, FileServerRequest fsRequest)
    {
        // The handle byte on the wire is a bit mask unless ManyHandle is set.
        byte handle = AcornFileHandles.DivHandle(fsRequest.Parameters.Length > 0 ? fsRequest.Parameters[0] : (byte)0, _context.Configuration.ManyHandles);
        if (handle == 0)
        {
            _context.Handles.CloseAllForStation(request.ClientNet, request.ClientStation);
            return Reply(request, fsRequest.ReplyPort, FileServerReply.Success());
        }

        if (!_context.Handles.Close(request.ClientNet, request.ClientStation, handle))
            return Reply(request, fsRequest.ReplyPort, FileServerReply.Error(FileServerErrors.BadChannel, FileServerErrors.BadChannelText));

        return Reply(request, fsRequest.ReplyPort, FileServerReply.Success());
    }

    private EconetMessage HandleDelete(EconetMessage request, FileServerRequest fsRequest)
    {
        FileServerSession? session = _context.Sessions.GetSession(request.ClientNet, request.ClientStation);
        if (session == null)
            return Reply(request, fsRequest.ReplyPort, FileServerReply.Error(FileServerErrors.WhoAreYou, FileServerErrors.WhoAreYouText));

        string filename = fsRequest.Parameters.Length > 0
            ? AcornPath.ReadCrTerminatedString(fsRequest.Parameters)
            : string.Empty;

        if (!_context.Paths.TryResolve(session, filename, out string unixPath, out _, out _))
            return Reply(request, fsRequest.ReplyPort, FileServerReply.Error(FileServerErrors.NotFound, "Not found"));

        // Owner or public by the path the object is reached through (from $ even the owner is public).
        ISecurityContext caller = PathResolver.CallerFor(session, filename);

        // Level 3 DELCHK (Uade0DA) checks the lock first: a locked entry is DRERRG 0xC3 "Entry locked".
        if (AcornAttributeStore.IsLocked(_context.FileSystem, caller, unixPath))
            return Reply(request, fsRequest.ReplyPort, FileServerReply.Error(FileServerErrors.EntryLocked, "Entry locked"));

        // Through the backend: the path belongs to it and need not be a path on the host disk.
        if (_context.FileSystem.FileExists(caller, unixPath))
        {
            // Level 3 MPFRAD (Uade11A) adds the size of the deleted object to UTFREE of the user
            // table entry it works on, taken here as the user who deletes.
            long length = _context.FileSystem.GetFileInfo(caller, unixPath)?.Length ?? 0;
            _context.FileSystem.DeleteFile(caller, unixPath);
            if (_context.Configuration.Dialect == FileServerDialect.Level3)
                _context.Users.GiveBackSpace(session.RetroUserId, length);
        }
        else if (_context.FileSystem.DirectoryExists(caller, unixPath))
        {
            // Level 3 DELCHK (Uade0DA): a folder with entries in it is DRERRJ 0xB4 "Dir. not empty".
            if (HasEntries(caller, unixPath))
                return Reply(request, fsRequest.ReplyPort, FileServerReply.Error(FileServerErrors.DirNotEmpty, "Dir. not empty"));

            _context.FileSystem.DeleteDirectory(caller, unixPath);
        }
        else
            return Reply(request, fsRequest.ReplyPort, FileServerReply.Error(FileServerErrors.NotFound, "Not found"));

        // The attribute file goes with the object, so a new object of the same name does not get the old owner.
        AcornAttributeStore.DeleteAttributes(_context.FileSystem, caller, unixPath);

        return Reply(request, fsRequest.ReplyPort, FileServerReply.Success());
    }

    private EconetMessage HandleCreateDir(EconetMessage request, FileServerRequest fsRequest)
    {
        FileServerSession? session = _context.Sessions.GetSession(request.ClientNet, request.ClientStation);
        if (session == null)
            return Reply(request, fsRequest.ReplyPort, FileServerReply.Error(FileServerErrors.WhoAreYou, FileServerErrors.WhoAreYouText));

        string dirname = fsRequest.Parameters.Length > 1
            ? AcornPath.ReadCrTerminatedString(fsRequest.Parameters.Slice(1))
            : string.Empty;

        string unixPath = _context.FileSystem.CombinePath(session.CurrentDirectoryUnix, AcornPath.AcornToUnixRelative(dirname));
        // Go through the backend, not raw System.IO — the raw call never worked on non-local
        // backends (e.g. Azure blob storage).
        // The name is taken in the current directory, so the current directory's standing decides.
        ISecurityContext caller = session.CwdOwnerStanding ? session.Caller : session.PublicCaller;
        bool existed = _context.FileSystem.DirectoryExists(caller, unixPath);
        _context.FileSystem.CreateDirectory(caller, unixPath);

        // A new directory is owned by the user who made it, and is locked as Level 3 makes it (MAKDIR
        // in Uade0E stores TYPDIR+LOCKED; measured on 1.25 as access 30h). A directory that was there
        // keeps its owner and access.
        if (!existed)
            ObjectOwnership.SetOwnerOfNewFolder(_context, session, unixPath);

        return Reply(request, fsRequest.ReplyPort, FileServerReply.Success());
    }

    private EconetMessage HandleBye(EconetMessage request, FileServerRequest fsRequest)
    {
        return Reply(request, fsRequest.ReplyPort, FileServerLogout.Execute(_context, request.ClientNet, request.ClientStation));
    }

    // True when the folder holds an Acorn object; the helper file that keeps a property bag does not count.
    private bool HasEntries(ISecurityContext caller, string unixPath)
    {
        return CatalogueEnumerator.CountEntries(_context.FileSystem, caller, unixPath) > 0;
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
