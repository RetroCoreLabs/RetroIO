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
/// <c>SetRandomAccessInfo</c> (fsop 0x0D) — sets a channel's cursor from a 32-bit little-endian value.
/// Fewer than 5 parameter bytes is <c>0xFE "Bad Command"</c>; an unknown channel is <c>0xDE</c>.
/// </summary>
/// <remarks>
/// Migrated from <c>MiscOpcodeHandler.HandleSetRandomAccessInfo</c>, unchanged.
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
    /// Sets the cursor of the channel named by the first parameter byte to the 32-bit little-endian
    /// value in the next four bytes.
    /// </summary>
    /// <param name="call">
    /// Everything the operation needs: the request, the decoded header, the session, and services.
    /// </param>
    /// <returns>
    /// Success; 0xFE "Bad Command" when there are fewer than 5 parameter bytes; 0xDE "Channel"
    /// for an unknown channel; 0xB7 "Outside file" past the end of a file open for reading; or 0x5C
    /// "Insufficient space" when a file open for update has to grow and the user's space is too small.
    /// </returns>
    public byte[] Execute(in FsOpCall call)
    {
        ReadOnlySpan<byte> parameters = call.FsRequest.Parameters;
        if (parameters.Length < 5)
            return FileServerReply.Error(FileServerErrors.BadCommand, FileServerErrors.BadCommandText);

        // The handle byte on the wire is a bit mask unless ManyHandle is set.
        byte handle = AcornFileHandles.DivHandle(parameters[0], call.Context.Configuration.ManyHandles);
        long cursor = (long)(uint)(parameters[1] | (parameters[2] << 8) | (parameters[3] << 16) | (parameters[4] << 24));
        OpenFileHandle? open = call.Context.Handles.Get(call.Request.ClientNet, call.Request.ClientStation, handle);
        if (open == null)
            return FileServerReply.Error(FileServerErrors.BadChannel, FileServerErrors.BadChannelText);

        // Level 3 RDSTAR (Rman02): a pointer past the end of a file not open for update is RDERRL
        // 0xB7 "Outside file"; a pointer equal to the size is allowed.
        if (open.ReadOnly && cursor > open.Stream.Length)
            return FileServerReply.Error(FileServerErrors.OutsideFile, "Outside file");

        // Level 3 RDSTAR (Rman02): a pointer at or past the size of a file open for update resizes the
        // file to exactly the pointer (RDCHSZ), so the space it holds becomes the pointer; 0x5C
        // "Insufficient space" when the user's space is too small, and the pointer stays.
        if (open.Space != null && cursor >= open.Space.Size && !open.Space.TryChangeSize(cursor))
            return FileServerReply.Error(FileServerErrors.InsufficientSpace, "Insufficient space");

        open.Stream.Position = cursor;
        open.SyncCursorFromStream();
        return FileServerReply.Success();
    }
}
