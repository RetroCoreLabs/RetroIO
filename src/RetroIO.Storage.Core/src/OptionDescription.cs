//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.Globalization;

namespace RetroIO.Storage.Core
{
    /// <summary>
    /// Describes one value a program shows or asks for: a blank-disk option, a connection setting, a
    /// typed-in disk layout or a file property.
    /// </summary>
    /// <remarks>
    /// <para>
    /// One description for all four, so a program builds every such window with one routine: a
    /// label, the kind of value, its limits and choices, and <see cref="Check"/>, which says whether
    /// a value is allowed and, when not, the message to show. Values travel as text: a flag is
    /// <c>true</c> or <c>false</c>, a number is written with invariant digits, a date as
    /// <c>yyyy-MM-ddTHH:mm:ss</c> (see <see cref="ToText"/>).
    /// </para>
    /// <para>
    /// Named BlankImageOption before 2026-11-29, when it was used only for blank disks.
    /// </para>
    /// </remarks>
    public sealed class OptionDescription
    {
        /// <summary>
        /// A check of a value beyond its kind and limits, for a value written in a form of its own
        /// (such as SINTRAN access letters).
        /// </summary>
        /// <param name="value">
        /// The value as text.
        /// </param>
        /// <returns>
        /// Null when it is allowed, otherwise what is wrong, without the label.
        /// </returns>
        public delegate string? ValueCheck(string value);

        /// <summary>
        /// The text form of a date value: local date and time, to the second.
        /// </summary>
        public const string DateFormat = "yyyy-MM-ddTHH:mm:ss";

        /// <summary>
        /// Gets the stable id of the option: the key in the values passed with it, such as the
        /// options of
        /// <see cref="IBlankImageProvider.CreateBlank(string, System.Collections.Generic.IReadOnlyDictionary{string, string})"/>
        /// or a file property key.
        /// </summary>
        public required string Id { get; init; }

        /// <summary>
        /// Gets what the value means, in a sentence or two for a tooltip or help text; empty when the
        /// label says it all.
        /// </summary>
        public string Description { get; init; } = string.Empty;

        /// <summary>
        /// Gets a value indicating whether the value is secret, such as a password: a window hides
        /// what is typed and never saves it.
        /// </summary>
        public bool Secret { get; init; }

        /// <summary>
        /// Gets a value indicating whether the value can be changed. For a file property: whether
        /// <see cref="IExtendedAttributeSupport.SetFileProperties"/> changes it in place. A value that
        /// cannot be changed is shown, not edited.
        /// </summary>
        public bool CanChange { get; init; } = true;

        /// <summary>
        /// Gets the text shown for each of <see cref="Choices"/>, in the same order; empty to show the
        /// choices themselves.
        /// </summary>
        public IReadOnlyList<string> ChoiceLabels { get; init; } = Array.Empty<string>();

        /// <summary>
        /// Gets an example of an allowed value, shown greyed in an empty box so the user sees the
        /// form to type (for example <c>R,RWA,RWACD</c>); empty when the kind says enough.
        /// </summary>
        public string Hint { get; init; } = string.Empty;

        /// <summary>
        /// Gets the key this one is the readable form of, or empty when it stands for itself.
        /// </summary>
        /// <remarks>
        /// Two keys for one stored value (for NDFS the access letters, which are the access word
        /// written as SINTRAN shows it). A copy that has put the stored key back does not set the
        /// readable one as well, because the later of two forms of one value would win.
        /// </remarks>
        public string ReadableFormOf { get; init; } = string.Empty;

        /// <summary>
        /// Gets the id of a <see cref="OptionKind.Choice"/> option this one belongs under, or empty
        /// when it is always shown.
        /// </summary>
        /// <remarks>
        /// With <see cref="ShownWhenValues"/> this is how a choice opens fields of its own: a window
        /// shows this option only while that choice holds one of those values, and a value given for
        /// a hidden option is not checked or used (see <see cref="IsShown"/>). Options that depend on
        /// a choice come after it in the list.
        /// </remarks>
        public string ShownWhenId { get; init; } = string.Empty;

        /// <summary>
        /// Gets where a file list shows this file property, if anywhere.
        /// </summary>
        /// <remarks>
        /// A file manager reads this, not a list of its own, to decide which properties go in its file list
        /// (a UNIX disk's mode, for example). The text shown is the file system's own
        /// (<see cref="IPropertyTextForm.PropertyText"/>). Connection options leave it at
        /// <see cref="ListingPlace.None"/>.
        /// </remarks>
        public ListingPlace Listing { get; init; } = ListingPlace.None;

        /// <summary>
        /// Gets the values of the <see cref="ShownWhenId"/> choice that show this option.
        /// </summary>
        public IReadOnlyList<string> ShownWhenValues { get; init; } = Array.Empty<string>();

        /// <summary>
        /// Says whether this option is shown for a set of values, following
        /// <see cref="ShownWhenId"/> up through the choices it depends on.
        /// </summary>
        /// <param name="all">
        /// Every option of the set, to find the choice by id.
        /// </param>
        /// <param name="values">
        /// The values by id; a value not given takes its default.
        /// </param>
        /// <returns>
        /// True when the option is shown and its value counts.
        /// </returns>
        public bool IsShown(IReadOnlyList<OptionDescription> all, IReadOnlyDictionary<string, string> values)
        {
            ArgumentNullException.ThrowIfNull(all);
            ArgumentNullException.ThrowIfNull(values);
            OptionDescription current = this;

            // A chain longer than the list would mean a loop in the descriptions.
            for (int guard = 0; guard <= all.Count; guard++)
            {
                if (current.ShownWhenId.Length == 0)
                {
                    return true;
                }

                OptionDescription? parent = null;
                for (int i = 0; i < all.Count; i++)
                {
                    if (all[i].Id == current.ShownWhenId)
                    {
                        parent = all[i];
                        break;
                    }
                }

                if (parent == null)
                {
                    throw new InvalidOperationException("Option '" + current.Id + "' depends on '" + current.ShownWhenId + "', which is not in the set.");
                }

                string value = parent.ValueIn(values);
                bool match = false;
                for (int i = 0; i < current.ShownWhenValues.Count; i++)
                {
                    if (string.Equals(current.ShownWhenValues[i], value, StringComparison.Ordinal))
                    {
                        match = true;
                        break;
                    }
                }

                if (!match)
                {
                    return false;
                }

                current = parent;
            }

            throw new InvalidOperationException("Option '" + Id + "' depends on itself through its choices.");
        }

        /// <summary>
        /// Gets a check of the value's own form, run after the kind and limit checks; null when
        /// those are enough.
        /// </summary>
        public ValueCheck? FormCheck { get; init; }

        /// <summary>
        /// Gets the label shown to the user.
        /// </summary>
        public required string Label { get; init; }

        /// <summary>
        /// Gets what kind of value the option takes.
        /// </summary>
        public required OptionKind Kind { get; init; }

        /// <summary>
        /// Gets the default value, as text (<c>true</c> or <c>false</c> for a flag).
        /// </summary>
        public string Default { get; init; } = string.Empty;

        /// <summary>
        /// Gets the longest text allowed, or 0 for no limit.
        /// </summary>
        public int MaxLength { get; init; }

        /// <summary>
        /// Gets the allowed values of a <see cref="OptionKind.Choice"/> option.
        /// </summary>
        public IReadOnlyList<string> Choices { get; init; } = Array.Empty<string>();

        /// <summary>
        /// Gets the shortest text allowed, or 0 for none.
        /// </summary>
        public int MinLength { get; init; }

        /// <summary>
        /// Gets whether text may only hold printable ASCII characters (20h to 7Eh).
        /// </summary>
        public bool PrintableAsciiOnly { get; init; }

        /// <summary>
        /// Gets characters text must not hold, for example the end mark of a name on disk.
        /// </summary>
        public string ForbiddenCharacters { get; init; } = string.Empty;

        /// <summary>
        /// Gets the smallest value of a <see cref="OptionKind.Number"/> option.
        /// </summary>
        public long Minimum { get; init; } = long.MinValue;

        /// <summary>
        /// Gets the largest value of a <see cref="OptionKind.Number"/> option.
        /// </summary>
        public long Maximum { get; init; } = long.MaxValue;

        /// <summary>
        /// Checks a value the user typed or picked.
        /// </summary>
        /// <param name="value">
        /// The value.
        /// </param>
        /// <returns>
        /// <c>null</c> when the value is allowed, otherwise the message to show.
        /// </returns>
        public string? Check(string value)
        {
            string? problem = KindCheck(value);
            if (problem == null && FormCheck != null)
            {
                string? formProblem = FormCheck(value);
                if (formProblem != null)
                {
                    return Label + ": " + formProblem;
                }
            }

            return problem;
        }

        // The check every option has: the kind, the choices and the limits.
        private string? KindCheck(string value)
        {
            if (value == null)
            {
                return Label + ": no value";
            }

            switch (Kind)
            {
                case OptionKind.Number:
                    if (!long.TryParse(value, out long number))
                    {
                        return Label + ": must be a whole number";
                    }

                    if (number < Minimum || number > Maximum)
                    {
                        return Label + ": must be from " + Minimum + " to " + Maximum;
                    }

                    return null;
                case OptionKind.Flag:
                    return value == "true" || value == "false" ? null : Label + ": must be true or false";
                case OptionKind.Date:
                    // Empty is "not set": a disk date that was never written.
                    return value.Length == 0 || DateTime.TryParseExact(value, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
                        ? null
                        : Label + ": must be a date and time written " + DateFormat;
                case OptionKind.Choice:
                    for (int i = 0; i < Choices.Count; i++)
                    {
                        if (Choices[i] == value)
                        {
                            return null;
                        }
                    }

                    return Label + ": not one of the choices";
            }

            if (MinLength > 0 && MinLength == MaxLength && value.Length != MinLength)
            {
                return Label + ": must be exactly " + MinLength + " characters";
            }

            if (value.Length < MinLength)
            {
                return Label + ": at least " + MinLength + " characters";
            }

            if (MaxLength > 0 && value.Length > MaxLength)
            {
                return Label + ": at most " + MaxLength + " characters";
            }

            for (int i = 0; i < value.Length; i++)
            {
                if (PrintableAsciiOnly && (value[i] < ' ' || value[i] > '~'))
                {
                    return Label + ": printable ASCII only";
                }

                if (ForbiddenCharacters.IndexOf(value[i]) >= 0)
                {
                    return Label + ": must not contain " + value[i];
                }
            }

            return null;
        }

        /// <summary>
        /// Gives the text form of a value read from a disk or a server.
        /// </summary>
        /// <param name="value">
        /// The value: a flag, a whole number, a date and time, or anything else (shown as text).
        /// </param>
        /// <returns>
        /// <c>true</c> or <c>false</c>, invariant digits, <see cref="DateFormat"/>, or the value's
        /// invariant text; empty for null.
        /// </returns>
        public static string ToText(object? value)
        {
            switch (value)
            {
                case null:
                    return string.Empty;
                case bool b:
                    return b ? "true" : "false";
                case DateTime d:
                    return d.ToString(DateFormat, CultureInfo.InvariantCulture);
                case DateTimeOffset o:
                    return o.LocalDateTime.ToString(DateFormat, CultureInfo.InvariantCulture);
                case int[] numbers:
                    // A list of numbers, such as the page numbers of a sparse file's holes.
                    string[] parts = new string[numbers.Length];
                    for (int i = 0; i < numbers.Length; i++)
                    {
                        parts[i] = numbers[i].ToString(CultureInfo.InvariantCulture);
                    }

                    return string.Join(',', parts);
                default:
                    return Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
            }
        }

        /// <summary>
        /// Gives the label shown for a choice.
        /// </summary>
        /// <param name="value">
        /// One of <see cref="Choices"/>.
        /// </param>
        /// <returns>
        /// Its label from <see cref="ChoiceLabels"/>, or the value itself when there is none.
        /// </returns>
        public string ChoiceLabel(string value)
        {
            for (int i = 0; i < Choices.Count && i < ChoiceLabels.Count; i++)
            {
                if (Choices[i] == value)
                {
                    return ChoiceLabels[i];
                }
            }

            return value;
        }

        /// <summary>
        /// Gives this option's value from the values the user set, or its default.
        /// </summary>
        /// <param name="options">
        /// Option values by id, or <c>null</c> for all defaults.
        /// </param>
        /// <returns>
        /// The value, checked with <see cref="Check"/>.
        /// </returns>
        /// <exception cref="ArgumentException">
        /// Thrown when the value set in <paramref name="options"/> is not allowed.
        /// </exception>
        public string ValueIn(IReadOnlyDictionary<string, string>? options)
        {
            string value = options != null && options.TryGetValue(Id, out string? set) && set != null ? set : Default;
            string? problem = Check(value);
            if (problem != null)
            {
                throw new ArgumentException(problem, nameof(options));
            }

            return value;
        }
    }

    /// <summary>
    /// Where a file list shows a file property (<see cref="OptionDescription.Listing"/>).
    /// </summary>
    public enum ListingPlace
    {
        /// <summary>
        /// Not in the file list; only in the file's properties.
        /// </summary>
        None,

        /// <summary>
        /// A column of its own, before the size.
        /// </summary>
        Column,

        /// <summary>
        /// In the size column, in place of the size, for the files that have it (a UNIX device's major and
        /// minor number, as ls -l prints them).
        /// </summary>
        InSizeColumn,

        /// <summary>
        /// After the name, as "name -> text" (a symbolic link's target, as ls -l prints it).
        /// </summary>
        AfterName,
    }

    /// <summary>
    /// The kind of value an <see cref="OptionDescription"/> takes.
    /// </summary>
    public enum OptionKind
    {
        /// <summary>
        /// Free text, up to <see cref="OptionDescription.MaxLength"/> characters.
        /// </summary>
        Text,

        /// <summary>
        /// A whole number.
        /// </summary>
        Number,

        /// <summary>
        /// One of <see cref="OptionDescription.Choices"/>.
        /// </summary>
        Choice,

        /// <summary>
        /// On or off.
        /// </summary>
        Flag,

        /// <summary>
        /// A date and time, as text in <see cref="OptionDescription.DateFormat"/>; empty when not set.
        /// </summary>
        Date,
    }
}
