//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.ComponentModel;

namespace RetroIO.Management.Contracts;

/// <summary>
/// One top folder the admin tool's folder picker may look in.
/// </summary>
/// <remarks>
/// Each property carries a <see cref="DescriptionAttribute"/> with the text the admin page shows next to it.
/// </remarks>
public class HostFolderRootDto
{
    /// <summary>
    /// Gets or sets the path.
    /// </summary>
    [Description("The full path of a folder on the server computer. The folder picker shows only what is inside the folders in this list.")]
    public string Path { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets whether the folder is there.
    /// </summary>
    [Description("Whether the folder is on the disk now. A folder in the list that is not there shows nothing.")]
    public bool Exists { get; set; }
}

/// <summary>
/// A request to add or remove a top folder of the folder picker.
/// </summary>
public class HostFolderRootRequest
{
    /// <summary>
    /// Gets or sets the path.
    /// </summary>
    [Description("The full path of a folder on the server computer. To add, it must be there.")]
    public string Path { get; set; } = string.Empty;
}

/// <summary>
/// One folder or file the folder picker shows.
/// </summary>
public class HostFolderEntryDto
{
    /// <summary>
    /// Gets or sets the name.
    /// </summary>
    [Description("The folder or file name, without the folder it is in.")]
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the full path.
    /// </summary>
    [Description("The full path on the server computer. Send it back to look inside a folder, or use it as a pack's folder or image.")]
    public string FullPath { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets whether this is a folder.
    /// </summary>
    [Description("True for a folder, false for a file.")]
    public bool IsFolder { get; set; }

    /// <summary>
    /// Gets or sets the size.
    /// </summary>
    [Description("The file size in bytes; 0 for a folder.")]
    public long Size { get; set; }

    /// <summary>
    /// Gets or sets the date.
    /// </summary>
    [Description("When the folder or file was last changed, in UTC.")]
    public DateTime ModifiedUtc { get; set; }
}
