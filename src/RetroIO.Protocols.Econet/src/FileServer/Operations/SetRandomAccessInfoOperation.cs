//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using RetroIO.Protocols.Econet.Common;
using System;
using RetroIO.Protocols.Econet.FileServer.Dispatch;
using RetroIO.Protocols.Econet.FileServer.Handles;
using RetroIO.Protocols.Econet.Protocol.FileServer;

namespace RetroIO.Protocols.Econet.FileServer.Operations;

/// <summary>
/// <c>SetRandomAccessInfo</c> (fsop 0x0D) — sets a channel's pointer or its extent, as Level 3 CPSTAR
/// (Uade19) and RDSTAR (Rman02) do. Fewer than 5 parameter bytes is <c>0xFE "Bad Command"</c>; an
/// unknown channel is <c>0xDE</c>.
/// </summary>
/// <remarks>
/// The request, as CPSTAR copies it to RDSTAR: byte 0 the handle, byte 1 what to set (0 the pointer,
/// 1 the extent), bytes 2 to 4 the value, low byte first, and byte 5 a fourth byte RDSTAR does not use.
/// Until 2026-12-01 RetroIO read bytes 1 to 4 as a 32-bit pointer, so the extent was never set.
/// </remarks>
public sealed class SetRandomAccessInfoOperation : IFileServerOperation
{
    /// <summary>
    /// Gets the fsop byte this operation serves: <see cref="FileServerOpcodes.SetRandomAccessInfo"/> (0x0D).
    /// The dispatcher uses it directly as the table index.
    /// </summary>
    public byte Opcode => FileServerOpcodes.SetRandomAccessInfo;

    /// <summary>
    /// Gets <c>true</c>: the operation needs a logged-in caller. The dispatcher answers an
    /// unauthenticated caller with "Who are you?" and never calls <see cref="Execute"/>, so
    /// <see cref="FsOpCall.Session"/> is non-null inside it.
    /// </summary>
    public bool RequiresLogin => true;

    /// <summary>
    /// Gets <c>false</c>: the operation is not limited to system-privileged users.
    /// </summary>
    public bool RequiresSystem => false;

    /// <summary>
    /// Gets <see cref="CommandOrigin.Level3"/>: the function is in Level 3's function table (FNTAB).
    /// </summary>
    public CommandOrigin Origin => CommandOrigin.Level3;

    /// <summary>
    /// Sets the pointer (byte 1 is 0) or the extent (byte 1 is 1) of the channel named by byte 0 to
    /// the 3-byte value in bytes 2 to 4.
    /// </summary>
    /// <param name="call">
    /// Everything the operation needs: the request, the decoded header, the session, and services.
    /// </param>
    /// <returns>
    /// Success; 0xFE "Bad Command" when there are fewer than 5 parameter bytes; 0xDE "Channel" for an
    /// unknown channel; 0x6D for anything but 0 or 1 in byte 1; 0xB7 "Outside file" for a pointer past
    /// the end of a file open for reading; 0xC1 "File read only" for an extent of a file open for
    /// reading; or 0x5C "Insufficient space" when the file has to grow and the user's space is too small.
    /// </returns>
    public byte[] Execute(in FsOpCall call)
    {
        ReadOnlySpan<byte> parameters = call.FsRequest.Parameters;
        if (parameters.Length < 5)
            return FileServerReply.Error(FileServerErrors.BadCommand, FileServerErrors.BadCommandText);

        // The handle byte on the wire is a bit mask unless ManyHandle is set.
        byte handle = AcornFileHandles.DivHandle(parameters[0], call.Context.Configuration.ManyHandles);
        byte what = parameters[1];
        long value = parameters[2] | (parameters[3] << 8) | (parameters[4] << 16);
        OpenFileHandle? open = call.Context.Handles.Get(call.Request.ClientNet, call.Request.ClientStation, handle);
        if (open == null)
            return FileServerReply.Error(FileServerErrors.BadChannel, FileServerErrors.BadChannelText);

        // RDSTAR: "LSRA / BEQ #20", so 0 sets the pointer, 1 the extent, and anything else is RDERRM,
        // which has no text in ERRTAB and goes out as "F.S. Error 6D" (LOOKER in Uade20).
        if (what == 0)
            return SetPointer(open, value);

        if (what == 1)
            return SetExtent(open, value);

        return FileServerReply.Error(FileServerErrors.BadSetArgs, "F.S. Error 6D");
    }

    // RDSTAR label 20: the pointer.
    private static byte[] SetPointer(OpenFileHandle open, long pointer)
    {
        // The size RDSTAR compares with is RTFSZE, the space the file holds (open.Space); with no space
        // counted (reading only) it is the file's length.
        long size = open.Space != null ? open.Space.Size : open.Stream.Length;
        if (pointer >= size)
        {
            // Not open for update: only a pointer equal to the size is allowed, otherwise RDERRL 0xB7
            // "Outside file".
            if (open.ReadOnly)
            {
                if (pointer != size)
                    return FileServerReply.Error(FileServerErrors.OutsideFile, "Outside file");
            }
            else if (open.Space != null && !open.Space.TryChangeSize(pointer))
            {
                // Label 30: open for update, so RDCHSZ resizes the file to exactly the pointer
                // (MAPMAN.CHANGESIZE); 0x5C "Insufficient space" when it does not fit, and the pointer stays.
                return FileServerReply.Error(FileServerErrors.InsufficientSpace, "Insufficient space");
            }
        }

        // Label 35: the pointer is set, and RDSHWM raises the high water mark to it when it is past
        // it. The high water mark is the file's length here, so the file grows to the pointer; the new
        // part is zeros, as RDCHSZ has MAPMAN zero the new area (function 13 of MAPMAN).
        if (!open.ReadOnly && pointer > open.Stream.Length)
            open.Stream.SetLength(pointer);

        open.Stream.Position = pointer;
        open.SyncCursorFromStream();
        return FileServerReply.Success();
    }

    // RDSTAR label 50: the extent.
    private static byte[] SetExtent(OpenFileHandle open, long extent)
    {
        // Not open for update: RDERRN 0xC1 "File read only".
        if (open.ReadOnly)
            return FileServerReply.Error(FileServerErrors.FileReadOnly, "File read only");

        // Labels 55 to 65: the same as the high water mark does nothing.
        if (extent == open.Stream.Length)
            return FileServerReply.Success();

        // Label 75: RDCHSZ makes the space exactly the new extent (MAPMAN.CHANGESIZE), 0x5C when it
        // does not fit, and the file is left as it was.
        if (open.Space != null && !open.Space.TryChangeSize(extent))
            return FileServerReply.Error(FileServerErrors.InsufficientSpace, "Insufficient space");

        // Label 80: the high water mark becomes the extent. A larger file gets zeros (MAPMAN 13 in
        // RDCHSZ). The pointer is not changed.
        long pointer = open.Stream.Position;
        open.Stream.SetLength(extent);
        open.Stream.Position = pointer;
        return FileServerReply.Success();
    }
}
