//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.IO;

namespace RetroIO.Storage.Core
{
    /// <summary>
    /// The rule for names in the folders every protocol sees, <c>users/USER/shared</c> and <c>public</c> of
    /// the storage layout, so a name made by Econet, COSMOS or TNFS can be read and written by the other two.
    /// Accepted by Ronny on 2026-12-01; written in docfx storage/name-rules.md.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A name is stored as <c>NAME</c> or <c>NAME.TYPE</c>: NAME is 1 to <see cref="MaxNameLength"/>
    /// characters, TYPE 1 to <see cref="MaxTypeLength"/>, each made of the letters A to Z and a to z, the
    /// digits 0 to 9, the hyphen and the underscore. There is at most one dot, the one before the type.
    /// </para>
    /// <para>
    /// The files the servers keep beside a file for their own work (a <c>.xat</c> side file, a
    /// <c>.tmp</c> file while one is written, an Econet <c>.econet-save</c> work file) are judged by the
    /// name they belong to.
    /// </para>
    /// </remarks>
    public static class SharedNameRule
    {
        /// <summary>
        /// The most characters the name part may have: 10, what every Acorn Level 3 client can show.
        /// </summary>
        public const int MaxNameLength = 10;

        /// <summary>
        /// The most characters the type may have: 4, what a SINTRAN file type holds.
        /// </summary>
        public const int MaxTypeLength = 4;

        // The endings of the servers' own work files, longest first so ".xat.tmp" is taken before ".tmp".
        private static readonly string[] WorkEndings = { ".xat.bad", ".xat.tmp", ".econet-save", ".xat", ".tmp" };

        /// <summary>
        /// Checks a name against the rule.
        /// </summary>
        /// <param name="name">
        /// The name as stored, with no folder.
        /// </param>
        /// <param name="tooLong">
        /// Receives true when the name breaks the rule only by its length.
        /// </param>
        /// <param name="reason">
        /// Receives why the name breaks the rule, in plain words, or an empty text when it does not.
        /// </param>
        /// <returns>
        /// True when the name keeps the rule.
        /// </returns>
        public static bool IsAllowed(string name, out bool tooLong, out string reason)
        {
            tooLong = false;
            reason = string.Empty;
            string own = OwnName(name);
            if (own.Length == 0)
            {
                reason = "The name is empty.";
                return false;
            }

            int dot = own.IndexOf('.');
            if (dot >= 0 && own.IndexOf('.', dot + 1) >= 0)
            {
                reason = "A name may have one dot only, before the type.";
                return false;
            }

            string namePart = dot < 0 ? own : own.Substring(0, dot);
            string typePart = dot < 0 ? string.Empty : own.Substring(dot + 1);
            if (namePart.Length == 0 || (dot >= 0 && typePart.Length == 0))
            {
                reason = "The name and the type may not be empty.";
                return false;
            }

            if (!AllAllowed(namePart) || !AllAllowed(typePart))
            {
                reason = "Only letters, digits, - and _ may be used.";
                return false;
            }

            if (namePart.Length > MaxNameLength || typePart.Length > MaxTypeLength)
            {
                tooLong = true;
                reason = "The name may have at most " + MaxNameLength + " characters and the type at most " + MaxTypeLength + ".";
                return false;
            }

            return true;
        }

        /// <summary>
        /// The name a stored name belongs to: a work file of a server (side file, temporary file, Econet
        /// save in progress) belongs to the name before its ending; any other name is its own.
        /// </summary>
        /// <param name="name">
        /// The name as stored.
        /// </param>
        /// <returns>
        /// The name the rule and the case check judge.
        /// </returns>
        public static string OwnName(string name)
        {
            string own = name;
            bool cut = true;
            while (cut)
            {
                cut = false;
                for (int i = 0; i < WorkEndings.Length; i++)
                {
                    if (own.EndsWith(WorkEndings[i], StringComparison.OrdinalIgnoreCase) && own.Length > WorkEndings[i].Length)
                    {
                        own = own.Substring(0, own.Length - WorkEndings[i].Length);
                        cut = true;
                        break;
                    }
                }
            }

            return own;
        }

        private static bool AllAllowed(string part)
        {
            for (int i = 0; i < part.Length; i++)
            {
                char c = part[i];
                bool ok = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-' || c == '_';
                if (!ok)
                {
                    return false;
                }
            }

            return true;
        }
    }

    /// <summary>
    /// Thrown by the storage when a name made in a folder every protocol sees (<c>users/USER/shared</c> or
    /// <c>public</c>) breaks <see cref="SharedNameRule"/>, or differs only in case from a name already
    /// there. Each server answers it with its own "bad name" error.
    /// </summary>
    public sealed class StorageNameRuleException : IOException
    {
        /// <summary>
        /// Creates the exception.
        /// </summary>
        /// <param name="message">
        /// Why the name was refused, in plain words.
        /// </param>
        /// <param name="tooLong">
        /// True when the name was refused only for its length.
        /// </param>
        public StorageNameRuleException(string message, bool tooLong)
            : base(message)
        {
            TooLong = tooLong;
        }

        /// <summary>
        /// Gets a value telling whether the name was refused only for its length.
        /// </summary>
        public bool TooLong { get; }
    }
}
