//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;

namespace RetroIO.Storage.Ndfs.Security
{
    /// <summary>
    /// Thrown by <see cref="FileSystems.INdfsFileSystem.GetFileRights"/> when the user is in another directory than
    /// the file and no name was given to find him by in the file's directory (GFIAC, S3FS 060035B-060047B).
    /// </summary>
    public class NdfsOtherDirectoryException : InvalidOperationException
    {
        /// <summary>
        /// Creates the exception.
        /// </summary>
        /// <param name="message">
        /// What happened.
        /// </param>
        public NdfsOtherDirectoryException(string message)
            : base(message)
        {
        }
    }
}
