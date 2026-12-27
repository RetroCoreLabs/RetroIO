//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

namespace RetroIO.Storage.Core
{
    /// <summary>
    /// A driver that wants to know where its image file is, not only what is in it: because other files beside it belong to it, or
    /// because its name says something.
    /// </summary>
    /// <remarks>
    /// Whoever mounts a driver from a file calls <see cref="SetImagePath"/> before <see cref="IFileSystemDriver.Mount"/>. When
    /// there is no file, such as for a stream in memory, it is not called.
    /// </remarks>
    public interface IImagePathReceiver
    {
        /// <summary>
        /// Tells where the image file is.
        /// </summary>
        /// <param name="imagePath">
        /// The path of the file on this computer.
        /// </param>
        void SetImagePath(string imagePath);
    }
}
