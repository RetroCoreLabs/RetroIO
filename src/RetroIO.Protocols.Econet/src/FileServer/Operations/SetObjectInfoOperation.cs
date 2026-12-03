//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using RetroIO.Protocols.Econet.Common;
using RetroIO.Protocols.Econet.FileServer.Dispatch;
using RetroIO.Protocols.Econet.FileServer.Metadata;
using RetroIO.Protocols.Econet.FileServer.Sessions;
using RetroIO.Protocols.Econet.Protocol.FileServer;

namespace RetroIO.Protocols.Econet.FileServer.Operations;

/// <summary>
/// <c>SetObjectInfo</c> (fsop 0x13) — writes load/exec/access metadata (the length bytes are skipped) for an existing file to
/// its property bag (the Acorn attribute system of record). A missing object is
/// <c>0xD6 "Not found"</c>; a malformed path is <c>0xCC "Bad filename"</c>.
/// </summary>
/// <remarks>
/// Migrated from <c>MiscOpcodeHandler.HandleSetObjectInfo</c>, unchanged. This is the write half that
/// pairs with <c>GetObjectInfo</c> (0x12) and with the <c>*ACCESS</c> command — all three round-trip
/// the access byte through <see cref="AcornAttributeStore"/>.
/// </remarks>
public sealed class SetObjectInfoOperation : IFileServerOperation
{
    /// <summary>
    /// Gets the fsop byte this operation serves: <see cref="FileServerOpcodes.SetObjectInfo"/> (0x13).
    /// The dispatcher uses it directly as the table index.
    /// </summary>
    public byte Opcode => FileServerOpcodes.SetObjectInfo;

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
    /// Writes load, exec and access to the property bag of the existing file named in
    /// the request.
    /// </summary>
    /// <remarks>
    /// Only info commands 2, 5 and the canonical form write anything, and only when at least 12
    /// parameter bytes are present (the skipped length field ends at byte 11); with fewer the reply is still
    /// success and nothing is written, and the same holds for every other command. The attribute bytes
    /// are read from parameter offset 1 onwards, the same bytes the path is read from. The access byte
    /// takes the configured default file permission when the parameters end before it.
    /// </remarks>
    /// <param name="call">
    /// Everything the operation needs: the request, the decoded header, the session, and services.
    /// </param>
    /// <returns>
    /// Success; 0xCC "Bad filename" when there are fewer than 2 parameter bytes; or 0xD6 "Not found"
    /// when the path does not resolve to an existing file.
    /// </returns>
    public byte[] Execute(in FsOpCall call)
    {
        FileServerSession session = call.Session!;
        FileServerContext context = call.Context;

        ReadOnlySpan<byte> parameters = call.FsRequest.Parameters;
        if (parameters.Length < 2)
            return FileServerReply.Error(FileServerErrors.BadPath, "Bad file name");

        // RISC OS PRM, file server protocol, "Set object attributes" (function 19): byte 6 is the
        // argument, then the values it sets, then the file name ended by CR. The values are as long
        // as Read object information returns them: load 4, execute 4, attributes 1, date 2.
        //  - 1 sets load, execute and attributes.
        //  - 2 sets the load address, 3 the execute address, 4 the attributes.
        //  - 5 sets the creation date.
        // The canonical form (96) keeps the layout this server used before: the name first, then
        // load, execute, length and access. No source for it has been read.
        byte command = parameters[0];
        int valueBytes;
        switch (command)
        {
            case 1:
                valueBytes = 9;
                break;
            case 2:
            case 3:
                valueBytes = 4;
                break;
            case 4:
                valueBytes = 1;
                break;
            case FileServerOpcodes.GetObjectInfoCanonical:
                valueBytes = 0;
                break;
            default:
                // 5 (creation date) is not kept by this server, and no other argument is listed.
                return FileServerReply.Error(FileServerErrors.Unsupported, "Not supported");
        }

        if (parameters.Length < 1 + valueBytes + 1)
            return FileServerReply.Error(FileServerErrors.BadPath, "Bad file name");

        ReadOnlySpan<byte> values = parameters.Slice(1, valueBytes);
        string path = AcornPath.ReadCrTerminatedString(parameters.Slice(1 + valueBytes));
        if (!context.Paths.TryResolve(session, path, call.FsRequest.ResolvedCwd(session, context.Configuration.ManyHandles), out string unixPath, out _, out _) ||
            !context.FileSystem.FileExists(session.Caller, unixPath))
        {
            return FileServerReply.Error(FileServerErrors.NotFound, "Not found");
        }

        if (command == FileServerOpcodes.GetObjectInfoCanonical)
        {
            if (parameters.Length >= 12)
            {
                uint canonicalLoad = (uint)(parameters[1] | (parameters[2] << 8) | (parameters[3] << 16) | (parameters[4] << 24));
                uint canonicalExec = (uint)(parameters[5] | (parameters[6] << 8) | (parameters[7] << 16) | (parameters[8] << 24));
                // Bytes 9 to 11 are the length. They are skipped: the length of a file is the size of the file (no length is stored).
                byte canonicalAccess = parameters.Length > 12 ? parameters[12] : context.Configuration.DefaultFilePerm;
                AcornAttributeStore.WriteAttributes(context.FileSystem, session.Caller, unixPath, canonicalLoad, canonicalExec, canonicalAccess);
            }

            return FileServerReply.Success();
        }

        // Start from what the file has, so each argument changes only its own value.
        AcornAttributeStore.TryReadAttributes(context.FileSystem, session.Caller, unixPath, out uint load, out uint exec, out _, out byte access);
        if (command == 1 || command == 2)
            load = (uint)(values[0] | (values[1] << 8) | (values[2] << 16) | (values[3] << 24));
        if (command == 1)
            exec = (uint)(values[4] | (values[5] << 8) | (values[6] << 16) | (values[7] << 24));
        if (command == 3)
            exec = (uint)(values[0] | (values[1] << 8) | (values[2] << 16) | (values[3] << 24));
        if (command == 1)
            access = values[8];
        if (command == 4)
            access = values[0];

        AcornAttributeStore.WriteAttributes(context.FileSystem, session.Caller, unixPath, load, exec, access);

        return FileServerReply.Success();
    }
}
