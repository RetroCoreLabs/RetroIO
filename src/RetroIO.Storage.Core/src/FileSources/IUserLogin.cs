//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Threading;
using System.Threading.Tasks;

namespace RetroIO.Storage.Core.FileSources
{
    /// <summary>
    /// A source that can log in as another user for one part of its tree, such as one machine of
    /// a COSMOS source.
    /// </summary>
    /// <remarks>
    /// A program offers "log in as" on the folder <see cref="LoginFolder"/> names, and after a
    /// <see cref="FileSourceError.LoginRefused"/> under it asks for a user and a password and calls
    /// <see cref="LogInAsync"/>.
    /// </remarks>
    public interface IUserLogin
    {
        /// <summary>
        /// Gets the folder a login at a path applies to.
        /// </summary>
        /// <param name="path">
        /// A path in the source.
        /// </param>
        /// <returns>
        /// The folder whose login covers the path (for COSMOS the machine, /D100), or null when
        /// no login applies there (the top that lists the machines).
        /// </returns>
        string? LoginFolder(string path);

        /// <summary>
        /// Gets the user logged in for a path's login folder.
        /// </summary>
        /// <param name="path">
        /// A path in the source.
        /// </param>
        /// <returns>
        /// The user, or null when no login applies there.
        /// </returns>
        string? LoginUser(string path);

        /// <summary>
        /// Logs in as another user for the login folder of a path; later operations under it use
        /// that user.
        /// </summary>
        /// <param name="path">
        /// A path in the source; its <see cref="LoginFolder"/> is what changes.
        /// </param>
        /// <param name="user">
        /// The user.
        /// </param>
        /// <param name="password">
        /// The password, or null or empty for none.
        /// </param>
        /// <param name="cancellationToken">
        /// Stops the operation.
        /// </param>
        /// <returns>
        /// A task that completes when the login is set.
        /// </returns>
        /// <exception cref="FileSourceException">
        /// Thrown with <see cref="FileSourceError.InvalidValue"/> when the path has no login folder
        /// or the user is empty. A refused password shows as <see cref="FileSourceError.LoginRefused"/>
        /// on the next operation under the folder.
        /// </exception>
        Task LogInAsync(string path, string user, string? password, CancellationToken cancellationToken = default);
    }
}
