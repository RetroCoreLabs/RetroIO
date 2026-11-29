//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Collections.Generic;

namespace RetroIO.Storage.Core
{
    /// <summary>
    /// Optional on a driver with <see cref="IExtendedAttributeSupport"/>: the form a person reads a
    /// property in, when it is not the stored value itself.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The property bag keeps the value as the disk stores it (a packed ND date word, an access
    /// word), so a copy through a <c>.xat</c> file keeps it exactly. A program shows and edits the
    /// text this gives instead: a date in <see cref="OptionDescription.DateFormat"/>, SINTRAN access
    /// letters. The driver's <see cref="IExtendedAttributeSupport.SetFileProperties"/> takes that
    /// same text back.
    /// </para>
    /// <para>
    /// Rule: a value that people read in another form (a date, a set of flags, a coded word) is not
    /// shown as a bare number.
    /// </para>
    /// </remarks>
    public interface IPropertyTextForm
    {
        /// <summary>
        /// Gives the text a person reads for one property of a file.
        /// </summary>
        /// <param name="key">
        /// The property key.
        /// </param>
        /// <param name="properties">
        /// All the file's properties as stored, since one shown value can come from another key.
        /// </param>
        /// <returns>
        /// The text, or null when the key has no form of its own (then
        /// <see cref="OptionDescription.ToText"/> of the stored value is shown).
        /// </returns>
        string? PropertyText(string key, IDictionary<string, object> properties);
    }
}
