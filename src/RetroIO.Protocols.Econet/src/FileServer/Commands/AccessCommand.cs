//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using RetroIO.Protocols.Econet.FileServer.Dispatch;
using RetroIO.Protocols.Econet.FileServer.Metadata;
using RetroIO.Protocols.Econet.FileServer.Paths;
using RetroIO.Protocols.Econet.Protocol.FileServer;
using RetroIO.Storage.Core;

namespace RetroIO.Protocols.Econet.FileServer.Commands;

/// <summary>
/// <c>*ACCESS object [perms]</c> — sets a file or directory's access permissions.
/// </summary>
/// <remarks>
/// <para>
/// The permission string is
/// <c>owner-perms[/other-perms]</c>: before the slash the letters <c>W R H/P L</c> set the
/// owner bits plus hidden/locked; after the slash only <c>W</c> and <c>R</c> are legal and set the
/// public bits. An empty string clears every bit (<c>perm = 0</c>). An unrecognised letter is
/// <c>0xCF "Bad attribute"</c>; a malformed argument is <c>0xFF</c>; an object that will not resolve is
/// <c>0xD6 "Not found"</c>.
/// </para>
/// <para><b>Ownership divergence (deliberate).</b></para>
/// Access is meant to need "caller owns the object, or owns the parent with write, or is system".
/// RetroFS has no per-object MDFS owner model (see the <c>isOwner = true</c> note in
/// <c>HandleGetObjectInfo</c>), so the gate collapses to "a logged-in session may set access on any
/// object it can resolve" — the dispatcher already enforces the login via <see cref="RequiresLogin"/>.
/// The new access byte is persisted through <see cref="AcornAttributeStore"/> (the property bag of the object is the
/// Acorn attribute system of record) and round-trips back to <c>*INFO</c>/<c>*EX</c>/GetObjectInfo.
/// </remarks>
public sealed class AccessCommand : IOsCliCommand
{
    /// <summary>
    /// Gets the full command name in upper case: <c>ACCESS</c>.
    /// </summary>
    public string Name => "ACCESS";

    /// <summary>
    /// Gets the shortest accepted dot abbreviation, in characters: 3, so <c>*ACC.</c> selects
    /// this command.
    /// </summary>
    public int MinimumAbbreviation => 3;

    /// <summary>
    /// Gets <c>true</c>: the command needs a logged-in caller. The dispatcher answers an
    /// unauthenticated caller with "Who are you?" and never calls <see cref="Execute"/>, so
    /// <see cref="OsCliCall.Session"/> is non-null inside it.
    /// </summary>
    public bool RequiresLogin => true;

    /// <summary>
    /// Gets <c>false</c>: the command is not limited to system-privileged users.
    /// </summary>
    public bool RequiresSystem => false;

    /// <summary>
    /// Gets <see cref="CommandOrigin.Level3"/>: the command is in Level 3's command table (COMTAB).
    /// </summary>
    public CommandOrigin Origin => CommandOrigin.Level3;

    /// <summary>
    /// Sets the access byte of the object named in the argument from the permission string that
    /// follows it, and writes the byte to the property bag of the object.
    /// </summary>
    /// <param name="call">
    /// Everything the command needs, including the already-split argument.
    /// </param>
    /// <returns>
    /// Success; 0xFF "Bad parms" when there is no argument or the permission string has more than
    /// one slash; 0xCF "Bad attribute" for an unknown permission letter; or 0xD6 "Not found" when the
    /// object does not resolve.
    /// </returns>
    public byte[] Execute(in OsCliCall call)
    {
        // Argument is "<object> [<access-string>]"; the access string is optional (empty => clear all).
        string[] parts = call.Argument.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
            return FileServerReply.Error(FileServerErrors.Unsupported, "Bad parms");

        string fsp = parts[0];
        string accessSpec = parts.Length > 1 ? parts[1] : string.Empty;

        // Parse before resolving the object: a bad permission letter is reported
        // even for an object that does not exist.
        byte parseError = TryParseAccess(accessSpec, out byte newAccess);
        if (parseError != 0)
        {
            string message = parseError == FileServerErrors.BadAttribute ? "Bad attribute" : "Bad parms";
            return FileServerReply.Error(parseError, message);
        }

        // No per-object owner model: resolving the object IS the access check (see remarks).
        if (!call.Context.Paths.TryResolve(call.Session!, fsp, out string unixPath, out _, out _))
            return FileServerReply.Error(FileServerErrors.NotFound, "Not found");

        // Read-modify-write the property bag: keep load/exec, replace only the access byte.
        // Owner or public by the path typed: through $ even the owner is public, and public may not set access.
        ISecurityContext caller = PathResolver.CallerFor(call.Session!, fsp);
        AcornAttributeStore.TryReadAttributes(call.Context.FileSystem, caller, unixPath, out uint load, out uint exec, out _, out _);
        AcornAttributeStore.WriteAttributes(call.Context.FileSystem, caller, unixPath, load, exec, newAccess);

        // Success is a plain completion (return code 0) — the same payload the stub always returned.
        return FileServerReply.Success();
    }

    /// <summary>
    /// Parses an Acorn permission string into the access byte.
    /// </summary>
    /// <param name="spec">
    /// The permission text, e.g. <c>"WR/R"</c>, <c>"L"</c>, <c>"H"</c>, or empty.
    /// </param>
    /// <param name="access">
    /// Receives the parsed access byte; 0 when <paramref name="spec"/> is empty.
    /// </param>
    /// <returns>
    /// 0 on success, <see cref="FileServerErrors.BadAttribute"/> (0xCF) for an unrecognised letter, or
    /// <see cref="FileServerErrors.Unsupported"/> (0xFF) for a malformed string (more than one slash).
    /// </returns>
    private static byte TryParseAccess(string spec, out byte access)
    {
        access = 0;

        // One slash at most: the owner's letters before it, everybody else's after it.
        string letters = spec.Trim();
        int slash = letters.IndexOf('/');
        if (slash != letters.LastIndexOf('/'))
            return FileServerErrors.Unsupported;

        // No letters at all clears every bit.
        EconetAccess bits = 0;
        for (int i = 0; i < letters.Length; i++)
        {
            if (i == slash)
                continue;

            EconetAccess bit = BitOf(letters[i], isOwner: slash < 0 || i < slash);
            if (bit == 0)
                return FileServerErrors.BadAttribute;

            bits |= bit;
        }

        access = (byte)bits;
        return 0;
    }

    // The bit a letter stands for, or 0 when it is none. Everybody else can only get read and write.
    private static EconetAccess BitOf(char letter, bool isOwner) => (char.ToUpperInvariant(letter), isOwner) switch
    {
        ('R', true) => EconetAccess.OwnerRead,
        ('W', true) => EconetAccess.OwnerWrite,
        ('L', true) => EconetAccess.Locked,
        ('H' or 'P', true) => EconetAccess.Hidden,
        ('R', false) => EconetAccess.PublicRead,
        ('W', false) => EconetAccess.PublicWrite,
        _ => 0,
    };
}
