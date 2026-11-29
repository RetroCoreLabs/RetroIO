//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Collections.Generic;

namespace RetroIO.Storage.Core.FileSources
{
    /// <summary>
    /// A kind with one central setting shared by all its connections, such as the link a COSMOS
    /// kind reaches its machines over.
    /// </summary>
    /// <remarks>
    /// A program builds a settings screen from <see cref="SharedSettingsOptions"/>, keeps the values
    /// itself (per kind <see cref="IFileSourceKind.Id"/>), and hands them over with
    /// <see cref="ApplySharedSettings"/> before calling <see cref="IFileSourceKind.OpenAsync"/>. The
    /// per-connection settings stay in <see cref="IFileSourceKind.ConnectionOptions"/>.
    /// </remarks>
    public interface ISharedSettingsKind : IFileSourceKind
    {
        /// <summary>
        /// Gets the name of the settings screen.
        /// </summary>
        string SharedSettingsName { get; }

        /// <summary>
        /// Gets what the setting is for, in a sentence or two.
        /// </summary>
        string SharedSettingsDescription { get; }

        /// <summary>
        /// Gets the settings, with the fields a choice opens (<see cref="OptionDescription.ShownWhenId"/>).
        /// </summary>
        IReadOnlyList<OptionDescription> SharedSettingsOptions { get; }

        /// <summary>
        /// Checks values without applying them.
        /// </summary>
        /// <param name="values">
        /// The values by option id, in text form.
        /// </param>
        /// <returns>
        /// Null when they are good, else the reason a person reads.
        /// </returns>
        string? CheckSharedSettings(IReadOnlyDictionary<string, string> values);

        /// <summary>
        /// Gives the values the next connection opens with.
        /// </summary>
        /// <param name="values">
        /// The values by option id, in text form.
        /// </param>
        /// <exception cref="FileSourceException">
        /// Thrown with <see cref="FileSourceError.InvalidValue"/> when a value is refused, the same
        /// reason <see cref="CheckSharedSettings"/> gives.
        /// </exception>
        void ApplySharedSettings(IReadOnlyDictionary<string, string> values);
    }
}
