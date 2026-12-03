//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

namespace RetroIO.Protocols.Tnfs.Server;

/// <summary>
/// Matches a name against one line of a .ignore file, the way the reference daemon tnfsd does when it lists a
/// folder for OPENDIRX (src/directory.c _load_directory calls gitignore_glob_match in src/match.c).
/// </summary>
/// <remarks>
/// The rules, with tnfsd's settings (src/match.h: DOTGLOB 1, NOCASEGLOB 1):
/// * matches any run of characters except /; ** at the end matches everything; ** followed by / matches zero or
/// more folders; ** followed by anything else makes the match fail at once; ? matches one character except /;
/// [abc], [a-z] and [!a] or [^a] match one character from (or not from) the set; \ makes the next character
/// literal; any other character matches itself. Letters match in either case (C tolower, so ASCII letters only).
/// A leading dot is matched by *, ? and [] like any other character. A pattern starting with / is matched
/// against the whole path; a pattern with no / is matched against the last part of the path only.
/// tnfsd's function is the published wildcard and gitignore matcher by Robert A. van Engelen (2019); this is
/// the same backtracking method written out again in C#, keeping one way back to the last * and one to the
/// last **, so the results are the same.
/// Here the text is always one entry name, never a path, as tnfsd passes d_name.
/// </remarks>
public static class TnfsIgnoreGlob
{
    /// <summary>
    /// The path separator tnfsd uses on POSIX (src/fileinfo.h FILEINFO_PATHSEPARATOR).
    /// </summary>
    private const char Separator = '/';

    /// <summary>
    /// Tells whether a name matches a .ignore pattern.
    /// </summary>
    /// <param name="text">
    /// The entry name.
    /// </param>
    /// <param name="glob">
    /// One pattern line, already trimmed.
    /// </param>
    /// <returns>
    /// True when the pattern matches the name, so the entry is left out of the list.
    /// </returns>
    public static bool IsMatch(string text, string glob)
    {
        int t = 0;
        int g = 0;

        // Where to go back to after a failure: the text and pattern positions saved at the last * and at the last
        // **/ (-1 when there is none).
        int starText = -1;
        int starGlob = -1;
        int doubleStarText = -1;
        int doubleStarGlob = -1;

        if (At(glob, 0) == Separator)
        {
            // Matched against the whole path: leading "./" pairs and one leading separator are passed over.
            while (At(text, t) == '.' && At(text, t + 1) == Separator)
            {
                t += 2;
            }
            if (At(text, t) == Separator)
            {
                t++;
            }
            g++;
        }
        else if (glob.IndexOf(Separator) < 0)
        {
            // Matched against the last part of the path only.
            int last = text.LastIndexOf(Separator);
            if (last >= 0)
            {
                t = last + 1;
            }
        }

        while (t < text.Length)
        {
            char c = At(glob, g);
            bool failed = false;

            if (c == '*')
            {
                g++;
                if (At(glob, g) == '*')
                {
                    g++;
                    // A trailing ** matches everything that is left.
                    if (g >= glob.Length)
                    {
                        return true;
                    }
                    // ** must be followed by a separator; anything else matches nothing.
                    if (At(glob, g) != Separator)
                    {
                        return false;
                    }
                    // A new **/ loop: the way back to the last * is dropped.
                    starText = -1;
                    starGlob = -1;
                    g++;
                    doubleStarText = t;
                    doubleStarGlob = g;
                    continue;
                }
                starText = t;
                starGlob = g;
                continue;
            }
            else if (c == '?')
            {
                if (text[t] == Separator)
                {
                    failed = true;
                }
                else
                {
                    t++;
                    g++;
                    continue;
                }
            }
            else if (c == '[')
            {
                if (text[t] == Separator)
                {
                    failed = true;
                }
                else
                {
                    bool reverse = At(glob, g + 1) == '^' || At(glob, g + 1) == '!';
                    if (reverse)
                    {
                        g++;
                    }

                    // Walk the set up to ] or the end of the pattern. lastChar is the character just looked at
                    // (256 before the first), and a - between two characters makes a range from it.
                    bool matched = false;
                    int lastChar = 256;
                    char lowerText = Lower(text[t]);
                    g++;
                    while (g < glob.Length && glob[g] != ']')
                    {
                        if (lastChar < 256 && glob[g] == '-' && At(glob, g + 1) != ']' && g + 1 < glob.Length)
                        {
                            g++;
                            if (lowerText <= Lower(glob[g]) && lowerText >= lastChar)
                            {
                                matched = true;
                            }
                        }
                        else if (lowerText == Lower(glob[g]))
                        {
                            matched = true;
                        }
                        lastChar = Lower(glob[g]);
                        g++;
                    }

                    if (matched == reverse)
                    {
                        failed = true;
                    }
                    else
                    {
                        t++;
                        if (g < glob.Length)
                        {
                            g++;
                        }
                        continue;
                    }
                }
            }
            else
            {
                if (c == '\\')
                {
                    // The next character is taken literally.
                    g++;
                    c = At(glob, g);
                }

                // The end of the pattern (shown as 0) never matches a character of the name.
                if (g >= glob.Length || (Lower(c) != Lower(text[t]) && !(c == '/' && text[t] == Separator)))
                {
                    failed = true;
                }
                else
                {
                    t++;
                    g++;
                    continue;
                }
            }

            if (failed)
            {
                if (starGlob >= 0 && text[starText] != Separator)
                {
                    // Go back to the last *, which now takes one more character (but never a separator).
                    starText++;
                    t = starText;
                    g = starGlob;
                    continue;
                }
                if (doubleStarGlob >= 0)
                {
                    // Go back to the last **/, which now takes one more character.
                    doubleStarText++;
                    t = doubleStarText;
                    g = doubleStarGlob;
                    continue;
                }
                return false;
            }
        }

        // Stars left at the end of the pattern match nothing, which is allowed.
        while (At(glob, g) == '*')
        {
            g++;
        }
        return g >= glob.Length;
    }

    /// <summary>
    /// The character at an index, or 0 past the end, as reading a C string gives.
    /// </summary>
    /// <param name="s">
    /// The string.
    /// </param>
    /// <param name="index">
    /// The index.
    /// </param>
    /// <returns>
    /// The character, or 0.
    /// </returns>
    private static char At(string s, int index)
    {
        return index < s.Length ? s[index] : '\0';
    }

    /// <summary>
    /// Lowers an ASCII capital letter, as C tolower does in the C locale.
    /// </summary>
    /// <param name="c">
    /// The character.
    /// </param>
    /// <returns>
    /// The lowered character.
    /// </returns>
    private static char Lower(char c)
    {
        return c >= 'A' && c <= 'Z' ? (char)(c + 32) : c;
    }
}
