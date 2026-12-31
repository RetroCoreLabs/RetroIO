//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Buffers;

namespace RetroIO.Protocols.Tnfs.Server;

/// <summary>
/// Matches the name of an entry against one line of a <c>.ignore</c> file, by the rules of the TNFS server tnfsd.
/// </summary>
/// <remarks>
/// The rules look like those of the gitignore manual page (git-scm.com/docs/gitignore) and glob(7), but they are not
/// the same. Letters match in either case, <c>**</c> is only allowed at the end of a pattern or before a <c>/</c>,
/// <c>**/</c> does not have to stop at a folder, and in a set <c>\</c> and a first <c>]</c> are not special.
/// <para>
/// Lines that are blank or begin with <c>#</c> are not patterns. The caller skips them and trims the line.
/// </para>
/// </remarks>
public static class TnfsIgnoreGlob
{
    /// <summary>
    /// The longest pattern whose two position sets are kept on the stack. Longer ones use the array pool.
    /// </summary>
    private const int MaxStackPattern = 255;

    /// <summary>
    /// Tells whether an entry name or path matches a pattern.
    /// </summary>
    /// <param name="text">The entry name, or its path with <c>/</c> between the folders.</param>
    /// <param name="glob">The pattern: one line of the file, trimmed.</param>
    /// <returns><c>true</c> when the pattern matches; otherwise <c>false</c>.</returns>
    /// <remarks>
    /// What a pattern may hold:
    /// <list type="bullet">
    /// <item><description><c>*</c> matches any run of characters, also none, but no <c>/</c>.</description></item>
    /// <item><description><c>?</c> matches one character, but not <c>/</c>.</description></item>
    /// <item><description><c>**</c> at the end matches everything that is left.</description></item>
    /// <item><description><c>**/</c> matches any run of characters, also none and also with <c>/</c> in it. It need not
    /// end at a folder: <c>**/foo</c> matches <c>a/foo</c>, <c>foo</c> and <c>xfoo</c>. It can match none only
    /// while there is text left: <c>**/</c> matches <c>a</c>, but <c>a**/</c> does not.</description></item>
    /// <item><description><c>**</c> before anything else matches nothing.</description></item>
    /// <item><description><c>[abc]</c> and <c>[a-z]</c> match one character of the set, <c>[!a]</c> and <c>[^a]</c>
    /// one that is not in it, and never <c>/</c>. See <see cref="MatchSet"/>.</description></item>
    /// <item><description><c>\</c> outside a set makes the next character an ordinary one. At the very end of the pattern it
    /// matches nothing.</description></item>
    /// <item><description>Any other character matches itself. The letters A to Z match in either case.</description></item>
    /// </list>
    /// What the pattern is compared with:
    /// <list type="bullet">
    /// <item><description>A pattern that begins with <c>/</c>: the whole path, without <c>./</c> pairs and one
    /// <c>/</c> at its start.</description></item>
    /// <item><description>A pattern without any <c>/</c>: the part of the text after its last <c>/</c>.</description></item>
    /// <item><description>Any other pattern: the text as it is.</description></item>
    /// </list>
    /// A dot at the start of a name is an ordinary character. When the text is used up, only stars may be left in
    /// the pattern. An empty text matches only a pattern of nothing or stars,
    /// with or without a <c>/</c> before them.
    /// <para>
    /// The method reads the text once and keeps the set of all pattern positions that can be reached so far. The time
    /// is at most the text length times the pattern length, however many stars there are.
    /// </para>
    /// </remarks>
    public static bool IsMatch(string text, string glob)
    {
        ReadOnlySpan<char> name = text;
        ReadOnlySpan<char> pattern = glob;

        if (name.IsEmpty)
        {
            return OnlyStars(pattern.StartsWith('/') ? pattern[1..] : pattern);
        }

        if (pattern.StartsWith('/'))
        {
            pattern = pattern[1..];
            while (name.StartsWith("./"))
            {
                name = name[2..];
            }

            if (name.StartsWith('/'))
            {
                name = name[1..];
            }
        }
        else if (!pattern.Contains('/'))
        {
            name = name[(name.LastIndexOf('/') + 1)..];
        }

        // One mark per pattern position and one for its end, twice: before and after a character of the text.
        int size = pattern.Length + 1;
        if (pattern.Length <= MaxStackPattern)
        {
            Span<bool> sets = stackalloc bool[2 * (MaxStackPattern + 1)];
            return Run(name, pattern, sets[..size], sets.Slice(size, size));
        }

        bool[] rented = ArrayPool<bool>.Shared.Rent(2 * size);
        try
        {
            return Run(name, pattern, rented.AsSpan(0, size), rented.AsSpan(size, size));
        }
        finally
        {
            ArrayPool<bool>.Shared.Return(rented);
        }
    }

    /// <summary>
    /// Reads the text once and follows every way the pattern can match it.
    /// </summary>
    /// <param name="text">The text to compare, already cut to the part the pattern is meant for.</param>
    /// <param name="pattern">The pattern without its leading <c>/</c>.</param>
    /// <param name="now">Work space, one mark per pattern position and one for the end of the pattern. A mark means that
    /// the text read so far matches the pattern up to there.</param>
    /// <param name="next">Work space of the same size.</param>
    /// <returns><c>true</c> when the whole text matches the whole pattern.</returns>
    private static bool Run(ReadOnlySpan<char> text, ReadOnlySpan<char> pattern, Span<bool> now, Span<bool> next)
    {
        now.Clear();
        next.Clear();
        now[0] = true;

        for (int t = 0; t < text.Length; t++)
        {
            char c = ToLowerAscii(text[t]);
            bool any = false;

            // Upwards, because "*" and "**/" may match nothing and then reach a later position of the same set.
            // The end of the pattern is left out: with a character still to match it leads nowhere.
            for (int p = 0; p < pattern.Length; p++)
            {
                if (!now[p])
                {
                    continue;
                }

                int to = -1;
                switch (pattern[p])
                {
                    case '*' when p + 1 == pattern.Length || pattern[p + 1] != '*':
                        now[p + 1] = true;
                        if (c != '/')
                        {
                            to = p;
                        }

                        break;

                    case '*' when p + 2 == pattern.Length:
                        return true;

                    case '*':
                        if (pattern[p + 2] == '/')
                        {
                            // It passes over nothing, which is allowed here because c is left, or over c and maybe more.
                            now[p + 3] = true;
                            next[p + 3] = true;
                            to = p;
                        }

                        break;

                    case '?':
                        if (c != '/')
                        {
                            to = p + 1;
                        }

                        break;

                    case '[':
                        if (MatchSet(pattern, p + 1, c, out int afterSet))
                        {
                            to = afterSet;
                        }

                        break;

                    case '\\':
                        if (p + 1 < pattern.Length && ToLowerAscii(pattern[p + 1]) == c)
                        {
                            to = p + 2;
                        }

                        break;

                    default:
                        if (ToLowerAscii(pattern[p]) == c)
                        {
                            to = p + 1;
                        }

                        break;
                }

                if (to >= 0)
                {
                    next[to] = true;
                    any = true;
                }
            }

            if (!any)
            {
                return false;
            }

            Span<bool> used = now;
            now = next;
            next = used;
            next.Clear();
        }

        // The text is used up: only stars may be left in the pattern. Go back from its end for as long as there are any.
        for (int p = pattern.Length - 1; p >= 0 && pattern[p] == '*'; p--)
        {
            if (now[p])
            {
                return true;
            }
        }

        return now[pattern.Length];
    }

    /// <summary>
    /// Compares one character with a set such as <c>[abc]</c>, <c>[a-z]</c> or <c>[!a]</c>.
    /// </summary>
    /// <param name="pattern">The pattern.</param>
    /// <param name="at">The position after the <c>[</c>.</param>
    /// <param name="c">The character of the text, in lower case.</param>
    /// <param name="after">The position after the closing <c>]</c>, or the end of the pattern when there is none.</param>
    /// <returns><c>true</c> when the set lets the character through.</returns>
    /// <remarks>
    /// The first <c>]</c> closes the set, also when nothing stands before it: <c>[]</c> matches nothing and <c>[!]</c>
    /// any character but <c>/</c>. A set without a <c>]</c> ends at the end of the pattern. A <c>\</c> is an ordinary
    /// member. A <c>/</c> never matches, not even when it is in the set.
    /// <para>
    /// A <c>-</c> makes a range when a character of the set stands before it and one after it; otherwise it is a member.
    /// Both ends are taken in lower case. The lower end is also a member by itself, so <c>[b-a]</c> matches
    /// <c>b</c>, but not <c>a</c>. The upper end of a range can be the lower end of the next one: <c>[a-c-e]</c> is a to
    /// c and c to e.
    /// </para>
    /// </remarks>
    private static bool MatchSet(ReadOnlySpan<char> pattern, int at, char c, out int after)
    {
        int p = at;
        bool inverted = p < pattern.Length && pattern[p] is '!' or '^';
        if (inverted)
        {
            p++;
        }

        bool found = false;
        int first = p;
        char low = '\0';
        while (p < pattern.Length && pattern[p] != ']')
        {
            char member = ToLowerAscii(pattern[p++]);
            if (member == '-' && p - 1 > first && p < pattern.Length && pattern[p] != ']')
            {
                char high = ToLowerAscii(pattern[p++]);
                found |= c >= low && c <= high;
                low = high;
            }
            else
            {
                found |= c == member;
                low = member;
            }
        }

        after = Math.Min(p + 1, pattern.Length);
        return c != '/' && found != inverted;
    }

    /// <summary>
    /// Tells whether a pattern holds nothing but <c>*</c>.
    /// </summary>
    /// <param name="pattern">The pattern.</param>
    /// <returns><c>true</c> for an empty pattern or one of stars only.</returns>
    private static bool OnlyStars(ReadOnlySpan<char> pattern)
    {
        return pattern.IndexOfAnyExcept('*') < 0;
    }

    /// <summary>
    /// Makes the letters A to Z small and leaves every other character as it is.
    /// </summary>
    /// <param name="c">The character.</param>
    /// <returns>The character in lower case.</returns>
    private static char ToLowerAscii(char c)
    {
        return char.IsAsciiLetterUpper(c) ? (char)(c | 0x20) : c;
    }
}
