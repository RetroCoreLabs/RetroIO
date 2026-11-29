//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

namespace RetroIO.Storage.Core
{
    /// <summary>
    /// A disk driver that can tell its free and total space, counted from the disk's own
    /// allocation table.
    /// </summary>
    /// <remarks>
    /// The space is the space for files: the blocks the allocation table hands out (the BAM, the
    /// FAT, the bit map), not the size of the image. A block is counted at its full size on the
    /// disk, so a format that keeps a few bytes of each block for a link (Commodore keeps 2 of 256)
    /// holds a little less file data than the free space says.
    /// </remarks>
    public interface ISpaceReport
    {
        /// <summary>
        /// Reads the free and total space.
        /// </summary>
        /// <param name="freeBytes">
        /// The free space in bytes.
        /// </param>
        /// <param name="totalBytes">
        /// The space for files in bytes, free and used.
        /// </param>
        /// <returns>
        /// True when the disk is mounted and its table could be read.
        /// </returns>
        bool TryGetSpace(out long freeBytes, out long totalBytes);
    }
}
