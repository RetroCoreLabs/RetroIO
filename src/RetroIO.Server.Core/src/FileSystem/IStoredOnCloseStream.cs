//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;

namespace RetroIO.Server.Core.FileSystem;

/// <summary>
/// A stream whose file is stored only when the stream closes, such as one that writes a disk image.
/// </summary>
/// <remarks>
/// Work that needs the file to be there (storing its owner) is handed to <see cref="AfterStored"/>.
/// </remarks>
public interface IStoredOnCloseStream
{
    /// <summary>
    /// Gets or sets what is done once the file has been stored, or null for nothing. It is not called
    /// when storing the file failed. An error from it is thrown by the close.
    /// </summary>
    Action? AfterStored { get; set; }
}
