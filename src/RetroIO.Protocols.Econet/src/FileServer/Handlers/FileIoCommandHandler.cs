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
using RetroIO.Protocols.Econet.FileServer.Users;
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
        // OBJCLR gives back the space of a file saved over, which happens only after PRESERVE at the
        // end (SAVE in Uade16), so the old file does not help the new one fit.

        // The Pi Econet Bridge dialect keeps no per-user space (its manual: "One function not
        // implemented is user quotas"), so nothing is taken or given back there.
        bool countSpace = _context.Configuration.Dialect == FileServerDialect.Level3;
        if (countSpace && !_context.Users.TryTakeSpace(session.RetroUserId, length < 0 ? 0 : length))
            return Reply(request, fsRequest.ReplyPort, FileServerReply.Error(FileServerErrors.InsufficientSpace, "Insufficient space"));

        // The disc's room: after the user's space, MPCRSP takes the whole length from the disc's free
        // count before the first reply and answers MPERRB 0xC6 "Disc full" when the disc has too
        // little, so a full disc is told at the start, never during the data. The storage's free space
        // stands for the free count here; a storage that cannot tell it is not checked. Nothing is
        // charged on that answer (MPSETF in Uade11A updates the user only when MPCRSP succeeds).
        if (length > 0 && TryGetFolderFreeSpace(caller, unixPath, out long discFree) && length > discFree)
        {
            if (countSpace)
                _context.Users.GiveBackSpace(session.RetroUserId, length);

            return Reply(request, fsRequest.ReplyPort, FileServerReply.Error(FileServerErrors.DiscFull, "Disc full"));
        }

        Guid? spaceUser = countSpace ? session.RetroUserId : null;
        if (length <= 0)
        {
            // No data: SAVE goes straight to PRESERVE (label 70), so the empty file takes its name now.
            // A new name needs a free entry in its folder (RETAIN, CHZSZE); an old file is replaced
            // and its length given back (OBJCLR).
            string emptyWork = PreserveFile.WorkPathOf(unixPath);
            using (FileStream stream = _context.FileSystem.OpenFile(caller, emptyWork, FileMode.Create, FileAccess.Write))
            {
            }

            byte preserveError = PreserveFile.Preserve(_context, caller, emptyWork, unixPath, spaceUser);
            if (preserveError != 0)
            {
                _context.FileSystem.DeleteFile(caller, emptyWork);
                return Reply(request, fsRequest.ReplyPort, FileServerReply.Error(preserveError, FolderSpace.ErrorText(preserveError)));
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

        // The data goes to a work file beside the file; PRESERVE moves it to the name when all of it
        // is in (SAVE label 70), so an old file of the name stays as it was until then.
        string workPath = PreserveFile.WorkPathOf(unixPath);
        FileStream saveStream = _context.FileSystem.OpenFile(caller, workPath, FileMode.Create, FileAccess.Write);
        FileServerContext context = _context;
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
            SpaceUser = spaceUser,
            WorkPath = workPath,
            Abandoned = dropped => BulkTransferHandler.DropSave(context, dropped),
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

        // A file that is not there yet does not resolve, but the resolver still gives its path; an open
        // that may create the file uses it, as Level 3 FIND makes a missing file (FICRFL in Uade18).
        if (!resolved && !mustExist && !string.IsNullOrEmpty(unixPath))
            resolved = true;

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

        // The user's space for a file open for update (Level 3 RANDTB RTFSZE, see RandomAccessSpace).
        // A file the open makes is FICRFL (Uade18): MAPMAN.CREATESPACE of FIFLSZ, 0x400 bytes, taken
        // from the user's space, 0x5C "Insufficient space" when it does not fit. A file that is there
        // holds its length. Reading only, or the Pi Econet Bridge dialect, counts nothing.
        // An open for update that need not find the file always makes a new one (FIND in Uade18 calls
        // FICRFL whenever both request bytes are 0), and its PRESERVE puts it in the folder at once,
        // so an old file of that name is replaced here and OBJCLR gives its length back to the user
        // of the call. A new name needs a free entry in the folder (RETAIN, CHZSZE).
        RandomAccessSpace? space = null;
        bool madeByTheOpen = false;
        long replacedLength = 0;
        if (!readOnly && _context.Configuration.Dialect == FileServerDialect.Level3)
        {
            bool exists = _context.FileSystem.FileExists(caller, unixPath);
            if (mustExist && exists)
            {
                space = new RandomAccessSpace(_context.Users, session.RetroUserId, _context.FileSystem.GetFileInfo(caller, unixPath)?.Length ?? 0);
            }
            else
            {
                space = new RandomAccessSpace(_context.Users, session.RetroUserId, 0);
                if (!space.TryChangeSize(RandomAccessSpace.NewFileSize))
                    return Reply(request, fsRequest.ReplyPort, FileServerReply.Error(FileServerErrors.InsufficientSpace, "Insufficient space"));

                if (exists)
                {
                    replacedLength = _context.FileSystem.GetFileInfo(caller, unixPath)?.Length ?? 0;
                }
                else
                {
                    byte roomError = FolderSpace.MakeRoomForEntry(_context, session.Caller, PreserveFile.FolderOf(unixPath), session.RetroUserId);
                    if (roomError != 0)
                    {
                        // FICRFL frees the space it took when its PRESERVE fails.
                        space.TryChangeSize(0);
                        return Reply(request, fsRequest.ReplyPort, FileServerReply.Error(roomError, FolderSpace.ErrorText(roomError)));
                    }
                }

                madeByTheOpen = true;
            }
        }

        FileStream stream;
        try
        {
            stream = _context.FileSystem.OpenFile(caller, unixPath, mode, access);
        }
        catch (Exception) when (madeByTheOpen)
        {
            // The storage refused (a full disc is answered C6 further up): the space taken for the new
            // file goes back before the error goes on, as FICRFL frees it when a later step fails.
            space!.TryChangeSize(0);
            throw;
        }

        if (!_context.Handles.TryOpen(handle, unixPath, stream, readOnly, request.ClientNet, request.ClientStation, out OpenFileHandle opened))
        {
            stream.Dispose();

            // The open failed, so the space taken for a new file goes back (as FICRFL frees it when
            // its preserve fails).
            if (madeByTheOpen)
                space!.TryChangeSize(0);

            return Reply(request, fsRequest.ReplyPort, FileServerReply.Error(FileServerErrors.AlreadyOpen, "Already open"));
        }

        opened.Space = space;
        if (replacedLength > 0)
            _context.Users.GiveBackSpace(session.RetroUserId, replacedLength);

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
            // Level 3 MPFRAD (Uade11A) adds the size of the deleted object to UTFREE of the user info
            // it is given, and DELB (Uade0EA) gives it the call's user info (JUSING in Uade0E), so the
            // space goes back to the user who deletes, whoever made the file.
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

            // Level 3 DELB (Uade0EA) frees a folder's chain with MAPMAN.FREESPACE like a file's, so the
            // folder's size goes back to the user who deletes (JUSING passes the call's user info).
            int folderSize = AcornAttributeStore.ReadFolderSize(_context.FileSystem, caller, unixPath);
            _context.FileSystem.DeleteDirectory(caller, unixPath);
            if (_context.Configuration.Dialect == FileServerDialect.Level3)
                _context.Users.GiveBackSpace(session.RetroUserId, folderSize);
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

        // The first byte is the number of blocks. CDIRFN (Uade17A) refuses 0 ("zero is a silly
        // number") and 27 or more (CMPIM (:MSB:MAXDIR)+1) with DRERRP 0x41, before anything is made;
        // ERRTAB has no text for it, so LOOKER (Uade20) sends "F.S. Error 41". Only in the Level 3
        // dialect: the Pi Econet Bridge one makes the folder whatever the size, as RetroIO did before.
        int blocks = fsRequest.Parameters.Length > 0 ? fsRequest.Parameters[0] : 0;
        bool level3 = _context.Configuration.Dialect == FileServerDialect.Level3;
        if (level3 && !FolderSpace.IsLevel3Size(blocks))
            return Reply(request, fsRequest.ReplyPort, FileServerReply.Error(FileServerErrors.CdirTooBig, "F.S. Error 41"));

        // The maker's space: MAKDIR takes the blocks and FORMAT keeps the formatted size (see
        // FolderSpace), 0x5C "Insufficient space" when they do not fit. Then the new folder's entry
        // goes into its parent, which may have to grow (RETAIN, CHZSZE); when that fails MAKDIR frees
        // the new folder's space (DELB). The Pi Econet Bridge dialect counts no space.
        bool countSpace = !existed && level3;
        int folderSize = 0;
        if (countSpace && !FolderSpace.TryTakeForNewFolder(_context.Users, session.RetroUserId, blocks, out folderSize))
            return Reply(request, fsRequest.ReplyPort, FileServerReply.Error(FileServerErrors.InsufficientSpace, "Insufficient space"));

        if (countSpace)
        {
            byte roomError = FolderSpace.MakeRoomForEntry(_context, session.Caller, PreserveFile.FolderOf(unixPath), session.RetroUserId);
            if (roomError != 0)
            {
                _context.Users.GiveBackSpace(session.RetroUserId, folderSize);
                return Reply(request, fsRequest.ReplyPort, FileServerReply.Error(roomError, FolderSpace.ErrorText(roomError)));
            }
        }

        try
        {
            _context.FileSystem.CreateDirectory(caller, unixPath);
        }
        catch (Exception) when (countSpace)
        {
            // Not made: the space goes back before the error goes on (DELB in Uade0EA frees it).
            _context.Users.GiveBackSpace(session.RetroUserId, folderSize);
            throw;
        }

        // A new directory is owned by the user who made it, and is locked as Level 3 makes it (MAKDIR
        // in Uade0E stores TYPDIR+LOCKED; measured on 1.25 as access 30h). A directory that was there
        // keeps its owner and access.
        if (!existed)
            ObjectOwnership.SetOwnerOfNewFolder(_context, session, unixPath);

        if (countSpace)
            AcornAttributeStore.WriteFolderSize(_context.FileSystem, session.Caller, unixPath, folderSize);

        return Reply(request, fsRequest.ReplyPort, FileServerReply.Success());
    }

    private EconetMessage HandleBye(EconetMessage request, FileServerRequest fsRequest)
    {
        return Reply(request, fsRequest.ReplyPort, FileServerLogout.Execute(_context, request.ClientNet, request.ClientStation));
    }

    // The free space of the storage the folder of an object is on; false when the storage cannot tell.
    private bool TryGetFolderFreeSpace(ISecurityContext caller, string unixPath, out long freeBytes)
    {
        int cut = unixPath.LastIndexOfAny(['/', '\\']);
        string folder = cut > 0 ? unixPath.Substring(0, cut) : unixPath;
        return _context.FileSystem.TryGetSpace(caller, folder, out freeBytes, out _);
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
