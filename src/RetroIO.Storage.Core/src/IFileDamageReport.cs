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
    /// A disk driver that can tell that the contents it gives of a file are not all of that file.
    /// </summary>
    /// <remarks>
    /// On some disks the blocks say which file they belong to. When blocks of a file were written over by another one,
    /// <see cref="IFileSystemDriver.ReadFile"/> still gives what the directory points to, because a program that recovers data or looks
    /// for viruses wants it. A program that must know whether the contents are right asks here.
    /// </remarks>
    public interface IFileDamageReport
    {
        /// <summary>
        /// Reads a file and says what is wrong with its contents.
        /// </summary>
        /// <param name="path">
        /// The file.
        /// </param>
        /// <returns>
        /// One sentence, and an empty text when nothing wrong was found. Many disks do not note which file a block belongs to; then
        /// nothing can be found.
        /// </returns>
        /// <exception cref="FileNotFoundException">
        /// Thrown when there is no such file.
        /// </exception>
        /// <exception cref="IOException">
        /// Thrown when the path is not a file.
        /// </exception>
        /// <exception cref="InvalidDataException">
        /// Thrown when the file cannot be read at all, as by <see cref="IFileSystemDriver.ReadFile"/>.
        /// </exception>
        string GetFileDamage(string path);
    }
}
