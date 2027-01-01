//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;

namespace RetroIO.Protocols.Econet.FileServer.Dispatch;

/// <summary>
/// Matches a typed OSCLI command against a registered command name, honouring Acorn's dot
/// abbreviations (<c>*CA.</c> for <c>*CAT</c>, <c>*I.</c> for <c>*INFO</c>), and splits off the
/// argument text.
/// </summary>
/// <remarks>
/// This is the single place the abbreviation rule is expressed. Every registered command gets
/// correct abbreviation handling for free by declaring a minimum length, instead of each dispatch
/// arm re-inventing (and mis-inventing) its own prefix test.
///
/// <para><b>The rule, as observable behaviour</b></para>
/// The typed text and the command name are read side by side, as far as they are the same:
///  - The whole name is there: it is this command when the text ends, or goes on with a space or a dot.
///  - Only a part of the name is there: it is this command when the part is at least
///    <c>minimumAbbreviation</c> characters long and a dot comes right after it.
///  - The argument is what comes after that one space or dot, without leading spaces.
/// <para><b>Consequences</b></para>
/// Each is covered by a test:
///  - A bare prefix is not a match. <c>*CA</c> does not select CAT; only <c>*CA.</c> does, because
///    Acorn abbreviations require the dot.
///  - Command names may contain spaces, such as "I AM". A space in the name is a character like any other.
///  - <c>*I.</c> selects INFO (minimum 1), not the login command "I AM" (minimum 2): one character is the
///    same in both, and that is enough for INFO only.
/// <para><b>Not this method's job</b></para>
/// Registration order also decides matching, and belongs to
/// <see cref="OsCliCommandRegistry"/>. This method answers only whether one given command matches.
/// </remarks>
public static class OsCliCommandMatcher
{
    /// <summary>
    /// Tests a typed OSCLI command against one command name.
    /// </summary>
    /// <param name="typed">
    /// The command text as typed, without the leading '*' and without the terminating CR.
    /// </param>
    /// <param name="commandName">
    /// The full command name, such as "INFO" or "I AM". May contain spaces.
    /// </param>
    /// <param name="minimumAbbreviation">
    /// Shortest accepted abbreviation, in characters. 1 means <c>*I.</c> selects this command.
    /// Values below 1 are treated as 1; a value equal to the length of
    /// <paramref name="commandName"/> means it can only be typed in full.
    /// </param>
    /// <param name="argument">
    /// The text after the command word, with leading spaces removed; empty when there is none.
    /// </param>
    /// <returns>
    /// True when <paramref name="typed"/> selects <paramref name="commandName"/>.
    /// </returns>
    public static bool TryMatch(string typed, string commandName, int minimumAbbreviation, out string argument)
    {
        argument = string.Empty;
        if (string.IsNullOrEmpty(typed) || string.IsNullOrEmpty(commandName))
            return false;

        int same = 0;
        while (same < typed.Length && same < commandName.Length
            && char.ToUpperInvariant(typed[same]) == char.ToUpperInvariant(commandName[same]))
        {
            same++;
        }

        bool atEnd = same == typed.Length;
        bool dotNext = !atEnd && typed[same] == '.';
        bool selected = same == commandName.Length
            ? atEnd || dotNext || typed[same] == ' '
            : dotNext && same >= Math.Max(minimumAbbreviation, 1);

        if (selected && !atEnd)
            argument = typed.Substring(same + 1).TrimStart(' ');

        return selected;
    }
}
