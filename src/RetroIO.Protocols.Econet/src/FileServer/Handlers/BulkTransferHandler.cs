//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using RetroIO.Protocols.Econet.Common;
using RetroIO.Protocols.Econet.FileServer.Bulk;
using RetroIO.Protocols.Econet.FileServer.Metadata;
using RetroIO.Protocols.Econet.Protocol.Aun;
using RetroIO.Protocols.Econet.Protocol.FileServer;
using RetroIO.Protocols.Econet.Server;
using RetroIO.Storage.Core;

namespace RetroIO.Protocols.Econet.FileServer.Handlers;

/// <summary>
/// Handles the data, acknowledgement and negative acknowledgement packets of file loads and saves in progress.
/// </summary>
public sealed class BulkTransferHandler
{
    private readonly FileServerContext _context;

    /// <summary>
    /// Creates the handler.
    /// </summary>
    /// <param name="context">
    /// The shared file server context.
    /// </param>
    public BulkTransferHandler(FileServerContext context)
    {
        _context = context;
    }

    /// <summary>
    /// Writes a data packet of a save to its file. When the last byte has arrived, completes the save and builds the final reply.
    /// </summary>
    /// <param name="request">
    /// The inbound data packet. Its port selects the save transfer.
    /// </param>
    /// <returns>
    /// The acknowledgement for the packet, the final reply when the save is complete, or null when no save is registered on the port.
    /// </returns>
    public EconetMessage? HandleData(EconetMessage request)
    {
        InboundSaveTransfer? transfer = _context.BulkTransfers.GetSaveTransfer(request.EconetPort);
        if (transfer == null)
            return null;

        if (request.Payload.Length > 0)
        {
            // A random access write grows the file's space block by block before writing, as Level 3
            // PBYTES (Uade19) calls RNDMAN.PUTBYTES for each block it receives and RDPBTS (Rman04)
            // extends a file the block reaches past (RDEXSZ). The first refusal is kept (DSCERR) and
            // the rest of the data is taken without being written.
            if (transfer.ErrorCode == 0
                && transfer.Space != null
                && !transfer.Space.TryGrowForWrite(transfer.Stream.Position, request.Payload.Length))
            {
                transfer.ErrorCode = FileServerErrors.InsufficientSpace;
            }

            if (transfer.ErrorCode == 0)
            {
                try
                {
                    transfer.Stream.Write(request.Payload, 0, request.Payload.Length);
                }
                catch (IOException ex) when (FileServerErrors.IsDiscFull(ex))
                {
                    // Level 3 SAVE and PBYTES (Uade16, Uade19): a failed disc write is kept in DSCERR,
                    // the rest of the data is still taken, and the error is the final reply. Level 3
                    // itself cannot run out of room here, since a save takes its whole length at the
                    // start (MPCRSP); a storage that could not tell its free space beforehand can.
                    transfer.ErrorCode = FileServerErrors.DiscFull;
                }
            }

            transfer.Remaining -= request.Payload.Length;
        }

        if (transfer.Remaining <= 0 && transfer.ErrorCode != 0)
            return FailTransfer(request, transfer, transfer.ErrorCode);

        if (transfer.Remaining <= 0 && transfer.Handle != null)
            return CompleteRandomAccessWrite(request, transfer);

        if (transfer.Remaining <= 0)
        {
            // The default file access of the configuration, as on Acorn's Level 3 file server 1.25 (see FileIoCommandHandler.HandleSave).
            byte defaultAccess = _context.Configuration.DefaultFilePerm;
            long bytes = transfer.ExpectedBytes - transfer.Remaining;
            InboundSaveTransfer? completed = _context.BulkTransfers.CompleteSave(request.EconetPort);
            if (completed != null)
            {
                // Level 3 SAVE label 70: all the data is in, so PRESERVE puts the file in its folder
                // now, and an old file of the name is replaced only here. A folder that cannot take
                // the new entry fails the save (label 85) and its space is freed (label 90).
                if (completed.WorkPath != null)
                {
                    // A file already there keeps its access and the final reply carries it (Level 3
                    // RETAIN, "KEEP OLD ACCESS FIELD"; DRPRES returns it for SAVE label 70).
                    defaultAccess = PreserveFile.AccessAfterPreserve(_context, completed.Caller, completed.UnixPath, defaultAccess);
                    byte error = PreserveFile.Preserve(_context, completed.Caller, completed.WorkPath, completed.UnixPath, completed.SpaceUser);
                    if (error != 0)
                        return FailTransfer(request, completed, error);
                }

                AcornAttributeStore.WriteAttributes(
                    _context.FileSystem, completed.Caller,
                    completed.UnixPath,
                    completed.LoadAddress,
                    completed.ExecAddress,
                    defaultAccess,
                    completed.OwnerId);

                EconetActivityRecorder.RecordFileTransfer(
                    _context.ActivityLog,
                    completed.ClientNet,
                    completed.ClientStation,
                    completed.Username,
                    EconetFileTransferDirection.Receive,
                    completed.UnixPath,
                    bytes,
                    success: true,
                    status: "OK");
            }

            AcornPath.EncodeFileDate(_context.ServerClock.UtcNow, out byte day, out byte monthYear);
            string acornName = completed?.AcornFilename ?? string.Empty;
            if (_context.Configuration.SaveCloseDelayMs > 0)
                Thread.Sleep(_context.Configuration.SaveCloseDelayMs);

            return BuildReply(request, transfer.ReplyPort, FileServerReply.SaveComplete(defaultAccess, day, monthYear, acornName));
        }

        return BuildReply(request, transfer.AckPort, FileServerReply.Success());
    }

    /// <summary>
    /// Takes the next queued packet of the load transfer of the sending station.
    /// </summary>
    /// <param name="request">
    /// The inbound acknowledgement.
    /// </param>
    /// <returns>
    /// The next packet to send, or null when the station has no packet left.
    /// </returns>
    public EconetMessage? HandleAck(EconetMessage request)
    {
        BulkPacket? packet = _context.BulkTransfers.DequeueLoadPacket(
            request.ClientNet,
            request.ClientStation,
            request.Sequence,
            out OutboundLoadTransfer? completedTransfer);

        if (completedTransfer != null)
        {
            EconetActivityRecorder.RecordFileTransfer(
                _context.ActivityLog,
                completedTransfer.ClientNet,
                completedTransfer.ClientStation,
                completedTransfer.Username,
                EconetFileTransferDirection.Send,
                completedTransfer.FilePath,
                completedTransfer.TotalBytes,
                success: true,
                status: "OK");
        }

        if (packet == null)
            return null;

        return new EconetMessage
        {
            PacketType = AunPacketType.Unicast,
            EconetPort = packet.EconetPort,
            Control = packet.Control,
            Sequence = packet.Sequence,
            Payload = packet.Payload,
            ClientAddress = request.ClientAddress,
            ClientPort = request.ClientPort,
            ClientNet = request.ClientNet,
            ClientStation = request.ClientStation,
            Transport = request.Transport,
        };
    }

    /// <summary>
    /// Aborts the load transfer of the sending station and records it as aborted in the activity log.
    /// </summary>
    /// <param name="request">
    /// The inbound negative acknowledgement.
    /// </param>
    public void HandleNak(EconetMessage request)
    {
        OutboundLoadTransfer? transfer = _context.BulkTransfers.GetLoadTransfer(request.ClientNet, request.ClientStation);
        if (transfer != null)
        {
            EconetActivityRecorder.RecordFileTransfer(
                _context.ActivityLog,
                transfer.ClientNet,
                transfer.ClientStation,
                transfer.Username,
                EconetFileTransferDirection.Send,
                transfer.FilePath,
                transfer.TotalBytes,
                success: false,
                status: "Aborted");
        }

        _context.BulkTransfers.AbortLoad(request.ClientNet, request.ClientStation);
    }

    // All the data of a random access write (function 11) is in and written. Level 3 PBYTES label 70:
    // the reply is return code 0 and the count; the file's directory entry (load, exec, owner) is not
    // touched, since PBYTES only writes data (RNDMAN.PUTBYTES), and the pointer has moved past the
    // data (RDPBTS moves RTCSFP), which the handle takes from its stream.
    private EconetMessage CompleteRandomAccessWrite(EconetMessage request, InboundSaveTransfer transfer)
    {
        _context.BulkTransfers.CompleteSave(request.EconetPort);
        transfer.Handle!.SyncCursorFromStream();

        EconetActivityRecorder.RecordFileTransfer(
            _context.ActivityLog,
            transfer.ClientNet,
            transfer.ClientStation,
            transfer.Username,
            EconetFileTransferDirection.Receive,
            transfer.UnixPath,
            transfer.ExpectedBytes,
            success: true,
            status: "OK");

        return BuildReply(request, transfer.ReplyPort, FileServerReply.PutBytesComplete(transfer.ExpectedBytes));
    }

    // All the data is in and it could not be kept: Level 3 sends the error as the final reply (SAVE
    // label 85 and PBYTES label 90). A save then frees the space it took (SAVE label 90,
    // MAPMAN.FREESPACE) and never makes the new entry, so the part written is removed here; an old
    // file of the name was never touched (PRESERVE did not run). A random access write keeps what it
    // wrote and its pointer stays where the writing stopped.
    private EconetMessage FailTransfer(EconetMessage request, InboundSaveTransfer transfer, byte errorCode)
    {
        _context.BulkTransfers.CompleteSave(request.EconetPort);
        if (transfer.Handle != null)
            transfer.Handle.SyncCursorFromStream();

        if (!transfer.StreamBelongsToHandle)
            DropSave(transfer);

        return BuildReply(request, transfer.ReplyPort, FileServerReply.Error(errorCode, ErrorText(errorCode)));
    }

    /// <summary>
    /// Removes the data of a save that did not complete and gives its space back, as Level 3 SAVE
    /// label 90 frees the space it took. An old file of the name is left as it is.
    /// </summary>
    /// <param name="context">
    /// The file server context.
    /// </param>
    /// <param name="transfer">
    /// The save; its stream is already closed.
    /// </param>
    internal static void DropSave(FileServerContext context, InboundSaveTransfer transfer)
    {
        string written = transfer.WorkPath ?? transfer.UnixPath;
        if (context.FileSystem.FileExists(transfer.Caller, written))
            context.FileSystem.DeleteFile(transfer.Caller, written);

        if (transfer.SpaceUser != null)
            context.Users.GiveBackSpace(transfer.SpaceUser.Value, transfer.ExpectedBytes);
    }

    private void DropSave(InboundSaveTransfer transfer) => DropSave(_context, transfer);

    // The ERRTAB text of the errors a save or a random access write can end with.
    private static string ErrorText(byte errorCode)
    {
        if (errorCode == FileServerErrors.DiscFull)
            return "Disc full";

        if (errorCode == FileServerErrors.DirFull)
            return "Dir. full";

        return "Insufficient space";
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
