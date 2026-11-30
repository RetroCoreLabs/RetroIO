//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

namespace RetroIO.Server.Hosting.Configuration;

/// <summary>
/// One pack (a SINTRAN directory) the COSMOS file server offers: a folder on this machine, or a SINTRAN
/// disk image.
/// </summary>
/// <remarks>
/// Set exactly one of <see cref="Folder"/>, <see cref="Image"/> and <see cref="ArchiveMd5"/>.
/// </remarks>
public sealed class XmsgPackSetting
{
    /// <summary>
    /// Gets or sets a folder on this machine that holds one folder per SINTRAN user. Null when the pack
    /// is an image.
    /// </summary>
    public string? Folder { get; set; }

    /// <summary>
    /// Gets or sets a SINTRAN disk image file (<c>.img</c>). Null when the pack is a folder.
    /// </summary>
    public string? Image { get; set; }

    /// <summary>
    /// Gets or sets the MD5 of an image in the Norsk Data software archive, as its catalogue lists it.
    /// The image is downloaded once into the image cache and always served read-only. The pack takes
    /// the catalogue's pack name, or the name override when that name is already taken. Null when the
    /// pack is a folder or an image file.
    /// </summary>
    public string? ArchiveMd5 { get; set; }

    /// <summary>
    /// Gets or sets whether every change to the pack is refused. Null means the usual: a folder may be
    /// changed, an image may not.
    /// </summary>
    public bool? ReadOnly { get; set; }

    /// <summary>
    /// Gets or sets the pack name clients use, in place of the image's own name. Needed when two packs
    /// would otherwise have the same name, and for a folder, which has no name of its own.
    /// </summary>
    public string? NameOverride { get; set; }

    /// <summary>
    /// Gets or sets whether the pack lets in only users the server's user list knows, with their
    /// password. Off lets everyone in, as a pack always has. Default off.
    /// </summary>
    public bool Security { get; set; }
}
