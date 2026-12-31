//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.IO;

namespace RetroIO.Storage.Formats.Drivers
{
    /// <summary>
    /// Holds the file a driver is mounted on and closes it, as <see cref="Core.IFileSystemDriver.Mount"/> asks of every driver.
    /// </summary>
    /// <remarks>
    /// Also a driver that reads the whole file at once needs this: a file that stays open is locked on Windows.
    /// </remarks>
    internal sealed class MountedImage : IDisposable
    {
        private Stream? _stream;

        /// <summary>
        /// Takes over a file and closes the one before it. To be called before the file is read, so that it is closed with the
        /// driver also when it is refused.
        /// </summary>
        /// <param name="stream">
        /// The file.
        /// </param>
        public void Take(Stream stream)
        {
            if (_stream != stream)
            {
                _stream?.Dispose();
                _stream = stream;
            }
        }

        /// <summary>
        /// Closes the file.
        /// </summary>
        public void Dispose()
        {
            _stream?.Dispose();
            _stream = null;
        }
    }
}
