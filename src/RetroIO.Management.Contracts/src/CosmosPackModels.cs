//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.ComponentModel;

namespace RetroIO.Management.Contracts;

/// <summary>
/// One pack the COSMOS file server offers. A pack is a SINTRAN directory: a client picks it by writing
/// its name before the user, as in (PACK-TWO:BOB)FILE:SYMB.
/// </summary>
/// <remarks>
/// Each property carries a <see cref="DescriptionAttribute"/> with the text the admin page shows next to it.
/// </remarks>
public class CosmosPackDto
{
    /// <summary>
    /// Gets or sets the pack name.
    /// </summary>
    [Description("The pack name a client writes before the user, as in (PACK-TWO:BOB)FILE:SYMB. Always in capitals.")]
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets where the pack comes from.
    /// </summary>
    [Description("Where the pack comes from: single (the file server's own storage setting, always named PACK-ONE unless renamed), folder (a folder on this computer), image (a SINTRAN disk image on this computer) or archive (an image from the Norsk Data archive).")]
    public string Kind { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the folder, image path or archive MD5.
    /// </summary>
    [Description("For a folder its path, for an image its path, for an archive image its MD5 checksum, for single where the storage setting reads from.")]
    public string Source { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets whether every change to the pack is refused.
    /// </summary>
    [Description("When on, clients can read the pack but every write, create, delete or rename is refused.")]
    public bool ReadOnly { get; set; }

    /// <summary>
    /// Gets or sets whether the pack can never be made writable.
    /// </summary>
    [Description("When on, the pack can only ever be read: it is a packed image (.img.gz) or an archive image, and the server serves a cached copy, so a change would be lost.")]
    public bool AlwaysReadOnly { get; set; }

    /// <summary>
    /// Gets or sets whether only known users are let in.
    /// </summary>
    [Description("When on, only users in the shared user list get in. When off, any user name the pack has a folder for gets in. Passwords are not checked yet.")]
    public bool Security { get; set; }

    /// <summary>
    /// Gets or sets whether this is the pack used when a client names none.
    /// </summary>
    [Description("When on, this is the pack a client gets when it names no pack, as in (BOB)FILE:SYMB. The first pack in the list is the default.")]
    public bool IsDefault { get; set; }

    /// <summary>
    /// Gets or sets whether changes to the pack are kept after a restart.
    /// </summary>
    [Description("When on, the pack and its changes are saved in xmsgnode-config.json and come back after a restart. When off (the single pack), changes last until the server stops; change the file server's storage setting to keep them.")]
    public bool Saved { get; set; }
}

/// <summary>
/// A new pack to add. Exactly one of <see cref="Folder"/>, <see cref="Image"/> and <see cref="ArchiveMd5"/> is set.
/// </summary>
/// <remarks>
/// Each property carries a <see cref="DescriptionAttribute"/> with the text the admin page shows next to it.
/// </remarks>
public class CosmosPackAddRequest
{
    /// <summary>
    /// Gets or sets a folder on the server computer.
    /// </summary>
    [Description("A folder on the server computer holding one folder per SINTRAN user. A folder has no pack name of its own, so it needs a name. Empty when the pack is an image or an archive image.")]
    public string? Folder { get; set; }

    /// <summary>
    /// Gets or sets a SINTRAN disk image on the server computer.
    /// </summary>
    [Description("A SINTRAN disk image on the server computer (.img, or .img.gz which is unpacked once and always read-only). The pack takes the name written in the image unless a name is given. Empty when the pack is a folder or an archive image.")]
    public string? Image { get; set; }

    /// <summary>
    /// Gets or sets the MD5 of a Norsk Data archive image.
    /// </summary>
    [Description("The MD5 checksum of an image in the Norsk Data archive, as the archive search shows it. It is downloaded once and always read-only. Empty when the pack is a folder or an image.")]
    public string? ArchiveMd5 { get; set; }

    /// <summary>
    /// Gets or sets whether the pack is read-only.
    /// </summary>
    [Description("When on, every change is refused. Empty means the usual: an image is read-only, a folder is writable. Packed and archive images are always read-only.")]
    public bool? ReadOnly { get; set; }

    /// <summary>
    /// Gets or sets the pack name.
    /// </summary>
    [Description("The pack name. Needed for a folder, and for an image whose own name another pack already has. Empty means the name written in the image or the archive.")]
    public string? NameOverride { get; set; }

    /// <summary>
    /// Gets or sets whether only known users are let in.
    /// </summary>
    [Description("When on, only users in the shared user list get in. When off, any user name the pack has a folder for gets in.")]
    public bool Security { get; set; }
}

/// <summary>
/// A new name for a pack.
/// </summary>
public class CosmosPackRenameRequest
{
    /// <summary>
    /// Gets or sets the new name.
    /// </summary>
    [Description("The new pack name. It is kept as the pack's name override and must not be the name of another pack.")]
    public string NewName { get; set; } = string.Empty;
}

/// <summary>
/// Turns a pack's read-only setting on or off.
/// </summary>
public class CosmosPackReadOnlyRequest
{
    /// <summary>
    /// Gets or sets whether the pack is read-only.
    /// </summary>
    [Description("When on, every change is refused. Turning it off is refused for a packed or archive image. The pack is opened again; clients working in it at that moment get errors on their open files.")]
    public bool ReadOnly { get; set; }
}

/// <summary>
/// Turns a pack's security on or off.
/// </summary>
public class CosmosPackSecurityRequest
{
    /// <summary>
    /// Gets or sets whether only known users are let in.
    /// </summary>
    [Description("When on, only users in the shared user list get in. Applies to the next login; users already in stay in.")]
    public bool Security { get; set; }
}

/// <summary>
/// One image in the Norsk Data archive, as a search finds it.
/// </summary>
/// <remarks>
/// Each property carries a <see cref="DescriptionAttribute"/> with the text the admin page shows next to it.
/// </remarks>
public class ArchiveImageDto
{
    /// <summary>
    /// Gets or sets the MD5 checksum, the key used to mount the image.
    /// </summary>
    [Description("The MD5 checksum of the unpacked image. It is the key: mount the image by it.")]
    public string Md5 { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the archive's own id.
    /// </summary>
    [Description("The archive's own id for the image.")]
    public string Id { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the pack name written in the image.
    /// </summary>
    [Description("The pack name written in the image; the pack gets this name when mounted, unless another pack has it. Empty when the archive does not list one.")]
    public string PackName { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the image name.
    /// </summary>
    [Description("The image's file name in the archive.")]
    public string ImageName { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the Norsk Data product number.
    /// </summary>
    [Description("The Norsk Data product number of the software on the image. Empty when the archive does not list one.")]
    public string Product { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the image size in bytes.
    /// </summary>
    [Description("The size of the unpacked image in bytes.")]
    public long SizeBytes { get; set; }

    /// <summary>
    /// Gets or sets the kind of medium.
    /// </summary>
    [Description("The kind of medium the image was taken from, for example floppy.")]
    public string Kind { get; set; } = string.Empty;
}

/// <summary>
/// How to mount a Norsk Data archive image as a pack.
/// </summary>
public class ArchiveMountRequest
{
    /// <summary>
    /// Gets or sets the pack name.
    /// </summary>
    [Description("The pack name. Empty means the name written in the image; give one when another pack has that name.")]
    public string? NameOverride { get; set; }

    /// <summary>
    /// Gets or sets whether only known users are let in.
    /// </summary>
    [Description("When on, only users in the shared user list get in. When off, any user name the image has a folder for gets in.")]
    public bool Security { get; set; }
}
