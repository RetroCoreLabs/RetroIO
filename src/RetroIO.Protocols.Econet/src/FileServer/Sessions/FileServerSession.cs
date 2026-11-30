//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using RetroIO.Storage.Core;

namespace RetroIO.Protocols.Econet.FileServer.Sessions;

using RetroIO.Protocols.Econet.Common;
using RetroIO.Protocols.Econet.Protocol.FileServer;

/// <summary>
/// The state of one logged in station: its user, its directory handles and its directories.
/// </summary>
public sealed class FileServerSession
{
    /// <summary>
    /// Gets the network number of the station.
    /// </summary>
    public byte ClientNet { get; init; }
    /// <summary>
    /// Gets the station number of the station.
    /// </summary>
    public byte ClientStation { get; init; }
    /// <summary>
    /// Gets the identifier of the user account.
    /// </summary>
    public Guid RetroUserId { get; init; }

    /// <summary>
    /// Who is asking, passed with every call to the storage: the user ID, the user name and the groups of
    /// the user who logged in with *I AM. Made once at login. A session made without a login (only
    /// tests do that) carries the anonymous context.
    /// </summary>
    public ISecurityContext Caller
    {
        get => _caller;
        init
        {
            _caller = value;
            _publicCaller = new PublicStandingSecurityContext(value);
        }
    }

    /// <summary>
    /// The same user as <see cref="Caller"/>, but one the rights check treats as public only. It is
    /// passed instead of <see cref="Caller"/> for a call on a path that starts at <c>$</c> or a disc
    /// name: on an Acorn such a path gives public access only, even to the user's own folder. Made
    /// once with the caller, so picking one of the two allocates nothing.
    /// </summary>
    public ISecurityContext PublicCaller => _publicCaller;

    /// <summary>
    /// True when the current directory was reached through the home folder (so a path relative to
    /// it keeps owner standing), false when it was set by a path from <c>$</c>. True after login,
    /// where the current directory is the home folder.
    /// </summary>
    public bool CwdOwnerStanding { get; set; } = true;

    /// <summary>
    /// True when the library was reached through the home folder, false when it was set by a path
    /// from <c>$</c>.
    /// </summary>
    public bool LibOwnerStanding { get; set; } = true;

    private ISecurityContext _caller = AnonymousSecurityContext.Instance;
    private ISecurityContext _publicCaller = new PublicStandingSecurityContext(AnonymousSecurityContext.Instance);
    /// <summary>
    /// Gets the user number of the account, the number stored as the owner of the objects the user makes.
    /// </summary>
    /// <remarks>
    /// This is EconetUserProfile.UserIndex, the same number the server already reports for the user in its user information replies. The user number of the logged-on user is the owner.
    /// </remarks>
    public ushort UserIndex { get; init; }
    /// <summary>
    /// Gets the user name.
    /// </summary>
    public string Username { get; init; } = string.Empty;
    /// <summary>
    /// Gets a value indicating whether the user is an administrator.
    /// </summary>
    public bool IsAdmin { get; init; }
    /// <summary>
    /// Gets a value indicating whether the user has Level 3's low privilege, read at login as Level 3
    /// copies it into its user table (UTPRIV): the password and the boot option may not be changed.
    /// </summary>
    public bool IsLowPrivilege { get; init; }
    /// <summary>
    /// Gets or sets the handle of the user root directory. The default is 1.
    /// </summary>
    public byte UrdHandle { get; set; } = 1;
    /// <summary>
    /// Gets or sets the handle of the current directory. The default is 2.
    /// </summary>
    public byte CwdHandle { get; set; } = 2;
    /// <summary>
    /// Gets or sets the handle of the library directory. The default is 3.
    /// </summary>
    public byte LibHandle { get; set; } = 3;
    /// <summary>
    /// Gets or sets the boot option of the user.
    /// </summary>
    public byte BootOpt { get; set; }
    /// <summary>
    /// Gets or sets the index of the current disc.
    /// </summary>
    public int CurrentDisc { get; set; }
    /// <summary>
    /// Gets or sets the host path of the current directory.
    /// </summary>
    public string CurrentDirectoryUnix { get; set; } = string.Empty;
    /// <summary>
    /// Gets or sets the host path of the home directory.
    /// </summary>
    public string HomeDirectoryUnix { get; set; } = string.Empty;
    /// <summary>
    /// Gets or sets the host path of the library directory.
    /// </summary>
    public string LibraryDirectoryUnix { get; set; } = string.Empty;
    /// <summary>
    /// Gets or sets the PutByte sequence value. The default is 2.
    /// </summary>
    public byte PutByteSequence { get; set; } = 2;

    /// <summary>
    /// Gets or sets the Acorn path of the home directory. The default is the dollar sign.
    /// </summary>
    public string AcornHomePath { get; set; } = "$";
    /// <summary>
    /// Gets or sets the Acorn path of the current directory. The default is the dollar sign.
    /// </summary>
    public string AcornCwdPath { get; set; } = "$";
    /// <summary>
    /// Gets or sets the Acorn path of the library directory. The default is the dollar sign.
    /// </summary>
    public string AcornLibPath { get; set; } = "$";

    /// <summary>
    /// Updates the three directory handles from the wire handles in a request. A wire handle that converts to 0 is ignored.
    /// </summary>
    /// <param name="request">
    /// The request. GetByte and PutByte requests do not change any handle, and the opcodes that skip the user root conversion do not change UrdHandle.
    /// </param>
    /// <param name="manyHandles">
    /// True when FileServerConfiguration.FlagManyHandle is set: the wire handles are plain numbers. False: they are bit masks.
    /// </param>
    public void ApplyWireHandles(FileServerRequest request, bool manyHandles)
    {
        if (AcornFileHandles.SkipsWireHandleUpdate(request.Opcode))
            return;

        if (!AcornFileHandles.SkipsUrdDivHandle(request.Opcode))
        {
            byte urd = AcornFileHandles.DivHandle(request.Urd, manyHandles);
            if (urd != 0)
                UrdHandle = urd;
        }

        byte cwd = AcornFileHandles.DivHandle(request.Cwd, manyHandles);
        if (cwd != 0)
            CwdHandle = cwd;

        byte lib = AcornFileHandles.DivHandle(request.Lib, manyHandles);
        if (lib != 0)
            LibHandle = lib;
    }
}
