//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using RetroIO.Storage.Core;

namespace RetroIO.Management.Api.Controllers;

/// <summary>
/// Turns the five rights of one level into the letters the admin page shows, R W A C D, and back.
/// </summary>
internal static class RightsLetters
{
    /// <summary>
    /// The letters of one level, always in the order R W A C D.
    /// </summary>
    /// <param name="bits">
    /// The rights.
    /// </param>
    /// <returns>
    /// The letters; empty for no rights.
    /// </returns>
    public static string Format(FileRightBits bits)
    {
        System.Span<char> letters = stackalloc char[5];
        int count = 0;
        if ((bits & FileRightBits.Read) != 0)
        {
            letters[count++] = 'R';
        }

        if ((bits & FileRightBits.Write) != 0)
        {
            letters[count++] = 'W';
        }

        if ((bits & FileRightBits.Append) != 0)
        {
            letters[count++] = 'A';
        }

        if ((bits & FileRightBits.Common) != 0)
        {
            letters[count++] = 'C';
        }

        if ((bits & FileRightBits.Directory) != 0)
        {
            letters[count++] = 'D';
        }

        return new string(letters.Slice(0, count));
    }

    /// <summary>
    /// Reads letters into rights. Case, spaces, dashes and repeats do not matter.
    /// </summary>
    /// <param name="text">
    /// The letters as sent.
    /// </param>
    /// <param name="bits">
    /// The rights read.
    /// </param>
    /// <returns>
    /// Null when the letters are good, else what is wrong.
    /// </returns>
    public static string? Parse(string? text, out FileRightBits bits)
    {
        bits = FileRightBits.None;
        if (text == null)
        {
            return null;
        }

        for (int i = 0; i < text.Length; i++)
        {
            char c = char.ToUpperInvariant(text[i]);
            switch (c)
            {
                case 'R':
                    bits |= FileRightBits.Read;
                    break;
                case 'W':
                    bits |= FileRightBits.Write;
                    break;
                case 'A':
                    bits |= FileRightBits.Append;
                    break;
                case 'C':
                    bits |= FileRightBits.Common;
                    break;
                case 'D':
                    bits |= FileRightBits.Directory;
                    break;
                case ' ':
                case '-':
                    break;
                default:
                    return "'" + text + "' has the letter '" + text[i] + "'; only R (read), W (write), A (append), C (common) and D (directory) are rights.";
            }
        }

        return null;
    }

    /// <summary>
    /// The short form of a rights word: owner, friend and other letters with / between, a dash for an
    /// empty level, and L at the end when locked.
    /// </summary>
    /// <param name="rights">
    /// The rights word.
    /// </param>
    /// <returns>
    /// For example RWACD/RWA/R.
    /// </returns>
    public static string Summary(FileRights rights)
    {
        string summary = OrDash(Format(rights.Owner)) + "/" + OrDash(Format(rights.Friend)) + "/" + OrDash(Format(rights.Other));
        return rights.IsLocked ? summary + " L" : summary;
    }

    private static string OrDash(string letters)
    {
        return letters.Length == 0 ? "-" : letters;
    }
}
