//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.ComponentModel;

namespace RetroIO.Management.Contracts;

/// <summary>
/// Asks for the one-time move of today's files into the storage's shared layout.
/// </summary>
[Description("Moves today's files (the TNFS folder, the Econet discs, the COSMOS folder stores) into the shared layout under the storage's one root: users/NAME/econet, users/NAME/cosmos, users/NAME/tnfs, users/NAME/shared and public. Never runs by itself. Without Apply it is a dry run: it lists every move and changes nothing. Disk images are never touched.")]
public class StorageLayoutMoveRequest
{
    /// <summary>
    /// Gets or sets whether to make the moves. False is a dry run.
    /// </summary>
    [Description("True makes the moves. False (the default) is a dry run: every move is listed and nothing is changed. Run the dry run first and read the list.")]
    public bool Apply { get; set; }

    /// <summary>
    /// Gets or sets the root to move into; empty uses the saved root.
    /// </summary>
    [Description("The root to move the files into, in the storage's own form. Empty: the root saved as FileSystem:Root (the Root of the shared storage's folder settings). One of the two must be set.")]
    public string Root { get; set; } = string.Empty;
}

/// <summary>
/// One file or folder of the move: where it is, where it goes, or why it stays.
/// </summary>
public class StorageLayoutMoveItemDto
{
    /// <summary>
    /// Gets or sets the server whose folder it is in.
    /// </summary>
    [Description("The server whose folder it is in: tnfs, econet or cosmos.")]
    public string Server { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets where it is now.
    /// </summary>
    [Description("Where it is now, in the storage's own form.")]
    public string From { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets where it goes.
    /// </summary>
    [Description("Where it goes, in the storage's own form. Empty when it is not moved.")]
    public string To { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets why it is not moved.
    /// </summary>
    [Description("Why it is not moved (for example: the target is there already, it belongs to every user at once, or it is on another storage). Empty when it is moved, or will be.")]
    public string NotMovedBecause { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets whether the move was made.
    /// </summary>
    [Description("True when the move was made. Always false in a dry run.")]
    public bool Done { get; set; }
}

/// <summary>
/// The result of the move: every item, and the counts.
/// </summary>
public class StorageLayoutMoveResultDto
{
    /// <summary>
    /// Gets or sets whether the moves were made.
    /// </summary>
    [Description("True when the moves were made; false for a dry run, which changed nothing.")]
    public bool Applied { get; set; }

    /// <summary>
    /// Gets or sets the root the files go into.
    /// </summary>
    [Description("The root the files go into.")]
    public string Root { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets every file or folder looked at.
    /// </summary>
    [Description("Every file or folder looked at: moved (or to be moved), or not moved with the reason.")]
    public List<StorageLayoutMoveItemDto> Items { get; set; } = new();

    /// <summary>
    /// Gets or sets how many items are moved, or would be in a dry run.
    /// </summary>
    [Description("How many files and folders are moved, or would be in a dry run.")]
    public int MoveCount { get; set; }

    /// <summary>
    /// Gets or sets how many items are not moved.
    /// </summary>
    [Description("How many files and folders are not moved; each says why.")]
    public int NotMovedCount { get; set; }
}
