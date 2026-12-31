//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

namespace RetroIO.Storage.Formats.FileSystems
{
    /// <summary>
    /// An archive whose names have been read.
    /// </summary>
    internal interface IAmigaArchive
    {
        /// <summary>
        /// The root folder.
        /// </summary>
        TreeNode Root { get; }

        /// <summary>
        /// How many files and folders are in the archive.
        /// </summary>
        int Count { get; }

        /// <summary>
        /// Why the archive is not complete, or an empty string.
        /// </summary>
        string Damage { get; }
    }
}
