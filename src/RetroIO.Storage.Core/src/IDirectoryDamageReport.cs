//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.IO;

namespace RetroIO.Storage.Core
{
    /// <summary>
    /// A disk driver that lists what can be read of a damaged directory, and says what is missing from the list.
    /// </summary>
    /// <remarks>
    /// On a damaged disk one bad block can be in the middle of a directory. <see cref="IFileSystemDriver.ListDirectory"/> then gives
    /// the other files and directories and throws nothing. A program that must know whether it has seen everything, such as a backup
    /// or a virus scanner, asks here.
    /// </remarks>
    public interface IDirectoryDamageReport
    {
        /// <summary>
        /// Reads a directory and says what is wrong with it.
        /// </summary>
        /// <param name="path">
        /// The directory.
        /// </param>
        /// <returns>
        /// One sentence for each damaged place, empty when the list of the directory is complete. Files that are listed can still
        /// have damaged contents; reading them says so.
        /// </returns>
        /// <exception cref="DirectoryNotFoundException">
        /// Thrown when there is no such directory.
        /// </exception>
        /// <exception cref="InvalidDataException">
        /// Thrown when the block of the directory itself is damaged, so that nothing of it can be listed.
        /// </exception>
        string[] GetDirectoryDamage(string path);
    }
}
