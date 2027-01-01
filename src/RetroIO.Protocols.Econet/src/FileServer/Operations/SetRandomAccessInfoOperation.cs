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
/// So bytes 1 to 4 are not one 32-bit pointer.
/// <para>
/// What each request does, and the error numbers, are those of Level 3. The code is our own.
/// </para>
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

        switch (what)
        {
            case 0:
                return SetPointer(open, value);
            case 1:
                return SetExtent(open, value);
            default:
                // Level 3 has a number for this error but no text (RDERRM), so the client sees the number.
                return FileServerReply.Error(FileServerErrors.BadSetArgs, "F.S. Error 6D");
        }
    }

    // A pointer may go to any place up to the end of the file. Further on, a file open for update grows
    // to it, and for a file open for reading it is an error.
    private static byte[] SetPointer(OpenFileHandle open, long pointer)
    {
        // The end is that of the space the file holds, which can be more than the bytes written so far.
        // A file whose space is not counted ends where its data ends.
        long end = open.Space?.Size ?? open.Stream.Length;
        if (open.ReadOnly)
        {
            if (pointer > end)
                return FileServerReply.Error(FileServerErrors.OutsideFile, "Outside file");
        }
        else
        {
            if (pointer > end && !TryHold(open, pointer))
                return FileServerReply.Error(FileServerErrors.InsufficientSpace, "Insufficient space");

            // The length is the high water mark of Level 3, which a pointer past it moves. The bytes
            // between are zeros.
            if (pointer > open.Stream.Length)
                open.Stream.SetLength(pointer);
        }

        open.Stream.Position = pointer;
        open.SyncCursorFromStream();
        return FileServerReply.Success();
    }

    // The file becomes exactly as long as asked: cut, or filled up with zeros. The pointer stays where it
    // is, also when that is now past the end.
    private static byte[] SetExtent(OpenFileHandle open, long extent)
    {
        if (open.ReadOnly)
            return FileServerReply.Error(FileServerErrors.FileReadOnly, "File read only");

        // The length it has already is no change, and then the space held in advance is kept too.
        if (extent != open.Stream.Length)
        {
            if (!TryHold(open, extent))
                return FileServerReply.Error(FileServerErrors.InsufficientSpace, "Insufficient space");

            long pointer = open.Stream.Position;
            open.Stream.SetLength(extent);
            open.Stream.Position = pointer;
        }

        return FileServerReply.Success();
    }

    // Makes the file hold exactly this much of the user's space. False, and nothing changed, when the user
    // has too little; true when the space of the file is not counted.
    private static bool TryHold(OpenFileHandle open, long bytes) => open.Space?.TryChangeSize(bytes) ?? true;
}
