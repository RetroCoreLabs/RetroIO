//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.ComponentModel;

namespace RetroIO.Management.Contracts;

/// <summary>
/// One storage that has folder settings, as the list of storages shows it.
/// </summary>
/// <remarks>
/// Each property carries a <see cref="DescriptionAttribute"/> with the text the admin page shows next to it.
/// </remarks>
public class StorageFolderStorageDto
{
    /// <summary>
    /// Gets or sets the id used in the address of the storage's folder settings.
    /// </summary>
    [Description("The id of the storage, used to read and save its folder settings: shared for the shared storage, mount: and the volume id for a mounted volume, econet-disc: and the disc number for an Econet disc.")]
    public string Id { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the name shown for the storage.
    /// </summary>
    [Description("The name of the storage.")]
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets where the storage keeps its files: for the shared storage Local or Azure; for a volume
    /// or an Econet disc the kind of storage (native, tnfs, ndfs), and for a disc made from a volume the
    /// volume's id too.
    /// </summary>
    [Description("Where the storage keeps its files. The shared storage: Local (a folder on this computer) or Azure (a blob container). A volume or an Econet disc: native (a folder on this computer), tnfs (a TNFS server) or ndfs (a SINTRAN disk image); a disc made from a volume names the volume too.")]
    public string Backend { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets which servers use the storage.
    /// </summary>
    [Description("The servers that show these folders to their users.")]
    public string UsedBy { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets whether any folder is set (a home folder pattern, a public folder or a mapped folder).
    /// </summary>
    [Description("Whether any folder is set. When none is, every server shows the storage as it did before these settings existed.")]
    public bool HasFolders { get; set; }
}

/// <summary>
/// The folders a storage shows its users, and the user a client without a user name gets.
/// </summary>
/// <remarks>
/// Every path is relative to the folder a server serves from the storage (for TNFS its served folder, for
/// Econet the root of the disc). An empty value means the setting is not used, and with every value empty
/// the servers behave as before. Each property carries a <see cref="DescriptionAttribute"/> with the text
/// the admin page shows next to it.
/// </remarks>
[Description("The folders this storage shows its users, and the user a client without a user name gets. Paths are relative to the folder each server serves from the storage. A save is used by every new TNFS mount and every new Econet login straight away, with no restart; a client already connected keeps the folders it got until it connects again.")]
public class StorageFolderSettingsDto
{
    /// <summary>
    /// Gets or sets the one root folder every file server uses on the shared storage. Only the shared
    /// storage has one; saved as FileSystem:Root in appsettings.json and used after a restart.
    /// </summary>
    [Description("Only for the shared storage: the one folder every file server uses (TNFS, Econet, the COSMOS file server and this tool's file browser), in the storage's own form, for example a folder on this computer, or /retro in Azure. Under it each user has users/NAME/econet (Acorn files), users/NAME/cosmos (ND files), users/NAME/tnfs (Atari and Spectrum files) and users/NAME/shared (seen by every protocol), and public is seen by everyone. Disk images keep their own layout. Empty: each server keeps its own folder, as before. A server whose own folder is given on the command line or in appsettings.json (Tnfs:RootDirectory, Econet:RootDirectory), an Econet server with its own discs, and a COSMOS file server with its own single folder keep theirs. Files already in the old folders are not moved by this: use the move action (storage-layout/move) first. Used after a restart.")]
    public string Root { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets where each user's home folder is, with {user} for the user name.
    /// </summary>
    [Description("Where each user's home folder is, with {user} standing for the user name, for example home/{user}. Empty: users have no home folder here; TNFS shows no home, and Econet keeps its own rule (the USER folder of the disc, or the disc root).")]
    public string HomeFolderPattern { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the folder every user sees.
    /// </summary>
    [Description("A folder every user sees, for example public. TNFS shows it as public. Empty: there is no public folder.")]
    public string PublicFolder { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets other folders to show, each with the name users see and the path it maps to.
    /// </summary>
    [Description("Other folders to show, each with the name users see and the folder it is. Empty: there are none.")]
    public List<StorageMappedFolderDto> MappedFolders { get; set; } = new();

    /// <summary>
    /// Gets or sets the user a client that gives no user name is treated as.
    /// </summary>
    [Description("The user a client that gives no user name is treated as, for example guest. Empty: such a client has no user, as before (no home folder).")]
    public string DefaultUser { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the groups of the default user.
    /// </summary>
    [Description("The groups of the default user. Empty: none. Not used when there is no default user.")]
    public List<string> DefaultUserGroups { get; set; } = new();

    /// <summary>
    /// Gets or sets whether the servers check file rights on this storage.
    /// </summary>
    [Description("Whether the servers check file rights on this storage: who may read, write, add to, create, delete and rename each file, and change its rights. On by default since 2026-12-01, also for a storage set up before. Off: the rights are stored and shown, but every user may do everything, as before rights existed. On: a file with no rights of its own gets the SINTRAN defaults (others read; friends read, write and add to; the owner everything), the owner of a file is the user who made it, and administrators always pass. A change is used by the running servers at once, with no restart, with one exception: an Econet disc made from a volume, whose own settings were all empty when the server started, uses the volume's settings; setting anything in the disc's own settings later (this switch too) takes effect only after a restart.")]
    public bool CheckRights { get; set; } = true;
}

/// <summary>
/// One extra folder a storage shows: the name users see and the folder it is.
/// </summary>
public class StorageMappedFolderDto
{
    /// <summary>
    /// Gets or sets the name users see.
    /// </summary>
    [Description("The name users see, for example games. One folder level, no slashes, and different from every other shown folder (home and public included).")]
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the folder it maps to, relative to the served folder.
    /// </summary>
    [Description("The folder it shows, relative to the folder the server serves, for example shared/games. It must stay inside that folder. Must not be empty.")]
    public string Path { get; set; } = string.Empty;
}
