//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.Text;

namespace RetroIO.Storage.Core
{
    /// <summary>
    /// One extra grant on a file or folder: one user, or one group, gets some of the letters R W A C D.
    /// Grants exist only on storages that are not Norsk Data storages (Econet, TNFS, shared folders and
    /// the rest); a SINTRAN disk image or a COSMOS pack has owner, friend and other, and no grants.
    /// </summary>
    public readonly struct FileRightsGrant : IEquatable<FileRightsGrant>
    {
        /// <summary>
        /// Makes a grant.
        /// </summary>
        /// <param name="isGroup">
        /// True when the name is a group; false when it is a user.
        /// </param>
        /// <param name="name">
        /// The user name or the group name.
        /// </param>
        /// <param name="rights">
        /// The letters the user or group gets.
        /// </param>
        public FileRightsGrant(bool isGroup, string name, FileRightBits rights)
        {
            IsGroup = isGroup;
            Name = name ?? string.Empty;
            Rights = rights & FileRightBits.All;
        }

        /// <summary>
        /// True when the grant names a group; false when it names a user.
        /// </summary>
        public bool IsGroup { get; }

        /// <summary>
        /// The user name or the group name. Compared without regard to case.
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// The letters the user or group gets.
        /// </summary>
        public FileRightBits Rights { get; }

        /// <inheritdoc/>
        public bool Equals(FileRightsGrant other)
        {
            return IsGroup == other.IsGroup
                && Rights == other.Rights
                && string.Equals(Name, other.Name, StringComparison.OrdinalIgnoreCase);
        }

        /// <inheritdoc/>
        public override bool Equals(object? obj)
        {
            return obj is FileRightsGrant other && Equals(other);
        }

        /// <inheritdoc/>
        public override int GetHashCode()
        {
            return StringComparer.OrdinalIgnoreCase.GetHashCode(Name) ^ ((int)Rights << 1) ^ (IsGroup ? 1 : 0);
        }
    }

    /// <summary>
    /// Reads and writes the grants of a file or folder as one line of text, stored beside the rights
    /// word under <see cref="PropertyKey"/>. A file stored before grants existed has no such key and so
    /// no grants, which keeps old rights stores working unchanged.
    /// </summary>
    /// <remarks>
    /// The text is the grants one after another, separated by a semicolon, each one
    /// <c>user:NAME=LETTERS</c> or <c>group:NAME=LETTERS</c>, for example
    /// <c>user:eve=RW;group:staff=R</c>. Letters are R read, W write, A append, C common, D directory;
    /// a grant with no letters is written with a dash. A name may not hold a semicolon, an equals sign
    /// or a colon, so the line can always be read back.
    /// </remarks>
    public static class FileRightsGrants
    {
        /// <summary>
        /// The property key the grants line is stored under, beside <see cref="FileRights.PropertyKey"/>.
        /// </summary>
        public const string PropertyKey = "rights.grants";

        /// <summary>
        /// The word in front of a user's name in the grants line.
        /// </summary>
        public const string UserKind = "user";

        /// <summary>
        /// The word in front of a group's name in the grants line.
        /// </summary>
        public const string GroupKind = "group";

        /// <summary>
        /// Says whether a name can be stored in a grant.
        /// </summary>
        /// <param name="name">
        /// The user or group name.
        /// </param>
        /// <returns>
        /// Null when it can; otherwise the reason in plain words.
        /// </returns>
        public static string? CheckName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return "A grant must name a user or a group.";
            }

            if (name!.IndexOf(';') >= 0 || name.IndexOf('=') >= 0 || name.IndexOf(':') >= 0)
            {
                return "The name '" + name + "' holds a ; = or : and cannot be stored in a grant.";
            }

            return null;
        }

        /// <summary>
        /// Writes grants as the stored line.
        /// </summary>
        /// <param name="grants">
        /// The grants.
        /// </param>
        /// <returns>
        /// The line; empty when there are no grants.
        /// </returns>
        /// <exception cref="ArgumentException">
        /// Thrown when a name cannot be stored (see <see cref="CheckName"/>).
        /// </exception>
        public static string Format(IReadOnlyList<FileRightsGrant> grants)
        {
            if (grants == null || grants.Count == 0)
            {
                return string.Empty;
            }

            StringBuilder text = new StringBuilder(grants.Count * 16);
            for (int i = 0; i < grants.Count; i++)
            {
                FileRightsGrant grant = grants[i];
                string? problem = CheckName(grant.Name);
                if (problem != null)
                {
                    throw new ArgumentException(problem, nameof(grants));
                }

                if (i > 0)
                {
                    text.Append(';');
                }

                text.Append(grant.IsGroup ? GroupKind : UserKind);
                text.Append(':');
                text.Append(grant.Name.Trim());
                text.Append('=');
                AppendLetters(text, grant.Rights);
            }

            return text.ToString();
        }

        /// <summary>
        /// Reads the stored line back as grants.
        /// </summary>
        /// <param name="value">
        /// The stored value; null or empty means no grants.
        /// </param>
        /// <param name="grants">
        /// Receives the grants; an empty array when there are none or the line cannot be read.
        /// </param>
        /// <returns>
        /// True when the value is empty or a line that reads cleanly; false when it is not.
        /// </returns>
        public static bool TryParse(object? value, out FileRightsGrant[] grants)
        {
            grants = Array.Empty<FileRightsGrant>();
            string? text = value as string;
            if (value == null || (text != null && text.Trim().Length == 0))
            {
                return true;
            }

            if (text == null)
            {
                return false;
            }

            string[] parts = text.Split(';', StringSplitOptions.RemoveEmptyEntries);
            List<FileRightsGrant> read = new List<FileRightsGrant>(parts.Length);
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i].Trim();
                int colon = part.IndexOf(':');
                int equals = part.IndexOf('=');
                if (colon <= 0 || equals <= colon + 1)
                {
                    return false;
                }

                string kind = part.Substring(0, colon);
                bool isGroup;
                if (string.Equals(kind, GroupKind, StringComparison.OrdinalIgnoreCase))
                {
                    isGroup = true;
                }
                else if (string.Equals(kind, UserKind, StringComparison.OrdinalIgnoreCase))
                {
                    isGroup = false;
                }
                else
                {
                    return false;
                }

                if (!TryParseLetters(part.Substring(equals + 1), out FileRightBits bits))
                {
                    return false;
                }

                read.Add(new FileRightsGrant(isGroup, part.Substring(colon + 1, equals - colon - 1).Trim(), bits));
            }

            grants = read.ToArray();
            return true;
        }

        /// <summary>
        /// Adds up what the grants give a caller: every grant that names the caller's user name, or a
        /// group in the caller's groups, adds its letters. Allocates nothing.
        /// </summary>
        /// <param name="grants">
        /// The grants of the file or folder.
        /// </param>
        /// <param name="userName">
        /// The caller's user name; null when the caller has none.
        /// </param>
        /// <param name="groups">
        /// The names of the groups the caller is in.
        /// </param>
        /// <returns>
        /// The letters the grants give together.
        /// </returns>
        public static FileRightBits For(FileRightsGrant[] grants, string? userName, string[] groups)
        {
            FileRightBits have = FileRightBits.None;
            for (int i = 0; i < grants.Length; i++)
            {
                FileRightsGrant grant = grants[i];
                if (grant.IsGroup)
                {
                    for (int g = 0; g < groups.Length; g++)
                    {
                        if (string.Equals(groups[g], grant.Name, StringComparison.OrdinalIgnoreCase))
                        {
                            have |= grant.Rights;
                            break;
                        }
                    }
                }
                else if (userName != null && string.Equals(userName, grant.Name, StringComparison.OrdinalIgnoreCase))
                {
                    have |= grant.Rights;
                }
            }

            return have;
        }

        /// <summary>
        /// Writes letters R W A C D for the bits, or a dash for none.
        /// </summary>
        private static void AppendLetters(StringBuilder text, FileRightBits bits)
        {
            if (bits == FileRightBits.None)
            {
                text.Append('-');
                return;
            }

            if ((bits & FileRightBits.Read) != 0)
            {
                text.Append('R');
            }

            if ((bits & FileRightBits.Write) != 0)
            {
                text.Append('W');
            }

            if ((bits & FileRightBits.Append) != 0)
            {
                text.Append('A');
            }

            if ((bits & FileRightBits.Common) != 0)
            {
                text.Append('C');
            }

            if ((bits & FileRightBits.Directory) != 0)
            {
                text.Append('D');
            }
        }

        /// <summary>
        /// Reads letters R W A C D in any order and case; a dash or nothing means none.
        /// </summary>
        private static bool TryParseLetters(string letters, out FileRightBits bits)
        {
            bits = FileRightBits.None;
            string trimmed = letters.Trim();
            for (int i = 0; i < trimmed.Length; i++)
            {
                switch (char.ToUpperInvariant(trimmed[i]))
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
                    case '-':
                        break;
                    default:
                        return false;
                }
            }

            return true;
        }
    }
}
