//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using RetroIO.Identity;

namespace RetroIO.Management.Api.Controllers;

/// <summary>
/// The three words a user's own right setting travels as: allow, refuse, groups.
/// </summary>
/// <remarks>
/// A user's own setting has three states (RetroRights.Has): true grants, false refuses even when a group
/// grants, and unset lets the groups decide. A JSON true/false/null cannot also say "leave it as it is" in an
/// update, so the API uses words, and a field left out keeps the current value.
/// </remarks>
internal static class RightWords
{
    public const string Allow = "allow";
    public const string Refuse = "refuse";
    public const string Groups = "groups";

    /// <summary>
    /// Turns a stored setting into its word.
    /// </summary>
    /// <param name="value">
    /// The setting.
    /// </param>
    /// <returns>
    /// allow, refuse or groups.
    /// </returns>
    public static string Word(bool? value)
    {
        return value == true ? Allow : value == false ? Refuse : Groups;
    }

    /// <summary>
    /// Reads a word.
    /// </summary>
    /// <param name="word">
    /// The word, any case.
    /// </param>
    /// <param name="value">
    /// The setting it names.
    /// </param>
    /// <returns>
    /// False when the word is none of the three.
    /// </returns>
    public static bool TryRead(string word, out bool? value)
    {
        value = null;
        if (string.Equals(word, Allow, StringComparison.OrdinalIgnoreCase))
        {
            value = true;
            return true;
        }

        if (string.Equals(word, Refuse, StringComparison.OrdinalIgnoreCase))
        {
            value = false;
            return true;
        }

        return string.Equals(word, Groups, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Applies the four right words a request carries to a user; a null word leaves that right as it is.
    /// </summary>
    /// <param name="user">
    /// The user to change.
    /// </param>
    /// <param name="fileServer">
    /// The XMSG file server word.
    /// </param>
    /// <param name="console">
    /// The XMSG console word.
    /// </param>
    /// <param name="sync">
    /// The XMSG sync word.
    /// </param>
    /// <param name="x25">
    /// The X.25 call word.
    /// </param>
    /// <param name="ethernetHub">
    /// The Ethernet hub word, or null to keep the value.
    /// </param>
    /// <returns>
    /// Null when applied; otherwise what was wrong, and nothing is changed.
    /// </returns>
    public static string? Apply(RetroUser user, string? fileServer, string? console, string? sync, string? x25, string? ethernetHub = null)
    {
        bool? a = user.AllowXmsgFileServer;
        bool? b = user.AllowXmsgConsole;
        bool? c = user.AllowXmsgSync;
        bool? d = user.AllowX25Call;
        bool? e = user.AllowEthernetHub;
        if ((fileServer != null && !TryRead(fileServer, out a)) || (console != null && !TryRead(console, out b))
            || (sync != null && !TryRead(sync, out c)) || (x25 != null && !TryRead(x25, out d))
            || (ethernetHub != null && !TryRead(ethernetHub, out e)))
        {
            return "A right is allow, refuse or groups.";
        }

        user.AllowXmsgFileServer = a;
        user.AllowXmsgConsole = b;
        user.AllowXmsgSync = c;
        user.AllowX25Call = d;
        user.AllowEthernetHub = e;
        return null;
    }
}
