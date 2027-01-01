//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Globalization;
using RetroIO.Protocols.Econet.FileServer.Dispatch;
using RetroIO.Protocols.Econet.FileServer.Users;
using RetroIO.Protocols.Econet.Protocol.FileServer;

namespace RetroIO.Protocols.Econet.FileServer.Commands;

/// <summary>
/// <c>*DISCMASK</c> (a.k.a. <c>*DISKMASK</c>) — a System user sets which discs a user can see.
/// </summary>
/// <remarks>
/// <para>
/// RetroSrv extension: Level 3 has no such command. A system user sets which discs a user may see.
/// It changes the same stored value as the user's EconetDiscs setting in the admin tool
/// (econet.discMask). It behaves as the public Pi Econet Bridge user manual describes, so users of
/// that system find it familiar.
/// </para>
/// <para>
/// System-only, abbreviation 5. Argument is
/// <c>username discs</c> where <c>discs</c> is <c>ALL</c> (0xFFFF), <c>NONE</c> (0x0000),
/// or up to four hex digits. Fewer than two tokens is <c>0xFF "Bad parameters"</c>; an unknown user is
/// <c>0xFF "Unknown user"</c>; a value that leaves the mask unchanged (including an unparseable one) is
/// <c>0xFF "Bad parameter or mask unchanged"</c>. Otherwise the new mask is persisted and takes effect
/// at the user's next login (read back by <see cref="EconetUserProfile.DiscMask"/> /
/// <c>DiscCatalog.IsDiscVisible</c>). Persist-only — the live session is untouched.
/// </para>
/// </remarks>
public sealed class SetDiscMaskCommand : IOsCliCommand
{
    private readonly string _name;

    /// <summary>
    /// Creates the command under one spelling (<c>DISCMASK</c> or <c>DISKMASK</c>).
    /// </summary>
    public SetDiscMaskCommand(string name)
    {
        _name = name;
    }

    /// <summary>
    /// Gets the spelling given to the constructor: <c>DISCMASK</c> or <c>DISKMASK</c>.
    /// </summary>
    public string Name => _name;

    /// <summary>
    /// Gets the shortest accepted dot abbreviation, in characters: 5, so <c>*DISCM.</c> or
    /// <c>*DISKM.</c> selects this command.
    /// </summary>
    public int MinimumAbbreviation => 5;

    /// <summary>
    /// Gets <c>true</c>: the command needs a logged-in caller. The dispatcher answers an
    /// unauthenticated caller with "Who are you?" and never calls <see cref="Execute"/>, so
    /// <see cref="OsCliCall.Session"/> is non-null inside it.
    /// </summary>
    public bool RequiresLogin => true;

    /// <summary>
    /// Gets <c>true</c>: only a system-privileged user may run this command. The dispatcher answers
    /// everyone else with "Insufficient access".
    /// </summary>
    public bool RequiresSystem => true;

    /// <summary>
    /// Gets <see cref="CommandOrigin.Extension"/>: a RetroSrv extension, not in Level 3's command table.
    /// </summary>
    public CommandOrigin Origin => CommandOrigin.Extension;

    /// <summary>
    /// Sets which discs a named user can see, from the argument <c>username discs</c>, where
    /// <c>discs</c> is <c>ALL</c> (0xFFFF), <c>NONE</c> (0x0000) or a hex number.
    /// </summary>
    /// <remarks>
    /// The new mask is stored for the user's next login; the live session is not changed. When the
    /// user store refuses the change (the user was removed after it was found) the reply is 0xFF
    /// "Unknown user", the answer for a user that cannot be found.
    /// </remarks>
    /// <param name="call">
    /// Everything the command needs, including the already-split argument.
    /// </param>
    /// <returns>
    /// Success; or 0xFF with "Bad parameters" when fewer than two words are given, "Unknown user"
    /// for an unknown user or a refused store call, or "Bad parameter or mask unchanged" when the value does not parse or
    /// equals the current mask.
    /// </returns>
    public byte[] Execute(in OsCliCall call)
    {
        string[] words = call.Argument.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length < 2)
            return FileServerReply.Error(FileServerErrors.Unsupported, "Bad parameters");

        if (!call.Context.Users.TryGetProfileByUsername(words[0], out EconetUserProfile? profile) || profile == null)
            return FileServerReply.Error(FileServerErrors.Unsupported, "Unknown user");

        if (!TryReadMask(words[1], out ushort mask) || mask == profile.DiscMask)
            return FileServerReply.Error(FileServerErrors.Unsupported, "Bad parameter or mask unchanged");

        if (!call.Context.Users.TrySetDiscMask(profile.UserId, mask))
            return FileServerReply.Error(FileServerErrors.Unsupported, "Unknown user");

        return FileServerReply.Success();
    }

    // One bit for each disc: a word for all or none of them, or the bits as a hex number.
    private static bool TryReadMask(string text, out ushort mask)
    {
        bool all = text.Equals("ALL", StringComparison.OrdinalIgnoreCase);
        mask = all ? ushort.MaxValue : (ushort)0;
        return all
            || text.Equals("NONE", StringComparison.OrdinalIgnoreCase)
            || ushort.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out mask);
    }
}
