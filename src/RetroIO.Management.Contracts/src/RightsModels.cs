//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System.Collections.Generic;
using System.ComponentModel;

namespace RetroIO.Management.Contracts;

/// <summary>
/// The entries of one folder on a storage, each with its owner and a short summary of its rights.
/// </summary>
/// <remarks>
/// Each property carries a <see cref="DescriptionAttribute"/> with the text the admin page shows next to it.
/// </remarks>
[Description("The files and folders in one folder of a storage, with the owner and the rights of each. The rights are three levels (owner, friend, other) of five letters each: R read, W write (change and overwrite), A append (add to the end only), C common (several users may have the file open at once; stored and shown, not yet enforced), D directory (create, delete, rename and change the rights). A locked entry cannot be deleted, renamed or saved over.")]
public class RightsFolderDto
{
    /// <summary>
    /// Gets or sets the storage id.
    /// </summary>
    [Description("The id of the storage, as GET api/v1/storage-folders lists it: shared, mount: and a volume id, or econet-disc: and a disc number.")]
    public string StorageId { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the folder that was listed.
    /// </summary>
    [Description("The folder that was listed, relative to the top of the storage, with / between the names. Empty: the top of the storage.")]
    public string Path { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets whether the servers check rights on this storage.
    /// </summary>
    [Description("Whether the servers check these rights on this storage now. Off: the rights are stored and shown, but every user may do everything, as before rights existed. Turned on with CheckRights in the storage's folder settings.")]
    public bool CheckingRights { get; set; }

    /// <summary>
    /// Gets or sets the rights model of the storage, one of the <see cref="RightsModelNames"/> values.
    /// </summary>
    [Description("How rights work on this storage. norsk-data: a SINTRAN disk image or a COSMOS pack; each caller is the owner, a friend of the owner, or other, and gets that one level only; there are no grants. owner-other-grants: every other storage (Econet, TNFS, shared folders and the rest); a caller gets the owner letters when it owns the entry, plus the letters of every grant that names it or a group it is in, plus the other letters, all added together.")]
    public string Model { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the entries.
    /// </summary>
    [Description("The files and folders in the folder.")]
    public List<RightsEntryDto> Entries { get; set; } = new List<RightsEntryDto>();
}

/// <summary>
/// One file or folder in a listing, with its owner and a rights summary.
/// </summary>
public class RightsEntryDto
{
    /// <summary>
    /// Gets or sets the name.
    /// </summary>
    [Description("The name of the file or folder.")]
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the path to pass when reading or changing this entry's rights.
    /// </summary>
    [Description("The path of the entry, relative to the top of the storage; pass it to read or change the entry's rights.")]
    public string Path { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets whether the entry is a folder.
    /// </summary>
    [Description("True for a folder, false for a file.")]
    public bool IsDirectory { get; set; }

    /// <summary>
    /// Gets or sets the owner.
    /// </summary>
    [Description("The user name of the owner: the user who created it, or for an entry from before rights existed the user whose home folder it is in. Empty: no owner, so every user is at the other level.")]
    public string Owner { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the rights in short form.
    /// </summary>
    [Description("The rights in short form: owner, friend and other letters separated by /, then L when locked, for example RWACD/RWA/R. A dash stands for a level with no rights. Letters: R read, W write, A append, C common, D directory.")]
    public string Summary { get; set; } = string.Empty;
}

/// <summary>
/// The owner and the rights of one file or folder, to read and to change.
/// </summary>
[Description("The owner and the rights of one file or folder. Each level is written as letters in any order: R read, W write (change and overwrite), A append (add to the end only), C common (several users may have the file open at once; stored and shown, not yet enforced), D directory (create, delete, rename and change the rights). Empty: no rights at that level.")]
public class FileRightsDto
{
    /// <summary>
    /// Gets or sets the owner.
    /// </summary>
    [Description("The user name of the owner. Empty: no stored owner; then the user whose home folder holds the entry is the owner, and when it is in no home folder there is no owner and every user is at the other level.")]
    public string Owner { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets what the owner may do.
    /// </summary>
    [Description("What the owner may do, as letters R W A C D. Empty: nothing.")]
    public string OwnerRights { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the most a friend of the owner may do.
    /// </summary>
    [Description("The most a friend of the owner may do, as letters R W A C D. Each friend's own letters on the owner's friend list are cut down to these. Empty: friends are treated like everybody else.")]
    public string FriendRights { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets what everybody else may do.
    /// </summary>
    [Description("What every other user may do, as letters R W A C D. Empty: nothing.")]
    public string OtherRights { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets whether the entry is locked.
    /// </summary>
    [Description("Locked: nobody but an administrator may delete it, rename it or save over it, whatever the letters say. Taken from the Acorn L flag.")]
    public bool Locked { get; set; }

    /// <summary>
    /// Gets or sets where the rights shown come from. Ignored when saving.
    /// </summary>
    [Description("Where the rights shown come from (read only): stored (set on this entry), acorn (the Econet access byte), sintran (the access word in a SINTRAN disk image) or default (nothing stored; the SINTRAN defaults for a new file, RWACD/RWA/R).")]
    public string Source { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the rights model of the entry. Ignored when saving.
    /// </summary>
    [Description("How rights work on this entry (read only). norsk-data: a file on a SINTRAN disk image or a COSMOS pack; the caller is the owner, a friend or other, and gets that one level only; grants cannot be stored. owner-other-grants: any other storage; the caller gets the owner letters when it owns the entry, plus every grant naming it or a group it is in, plus the other letters, added together. The friend letters still apply there to the users on the owner's friend list.")]
    public string Model { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the extra grants. Null when saving keeps the stored grants.
    /// </summary>
    [Description("Extra rights for named users and groups, any number of them, each adding its letters to what that user (or every member of that group) gets. Only on the owner-other-grants model; always empty on norsk-data. When saving: leave it out (null) to keep the grants as they are, send an empty list to remove them all, or send the full new list.")]
    public List<RightsGrantDto>? Grants { get; set; }
}

/// <summary>
/// The names of the two rights models.
/// </summary>
public static class RightsModelNames
{
    /// <summary>
    /// The Norsk Data model: owner, friend or other, one level only, no grants.
    /// </summary>
    public const string NorskData = "norsk-data";

    /// <summary>
    /// The model of every other storage: owner and other plus grants, added together.
    /// </summary>
    public const string OwnerOtherGrants = "owner-other-grants";
}

/// <summary>
/// One extra grant: a user or a group gets some letters.
/// </summary>
[Description("One extra grant on a file or folder: one user, or one group, gets these letters on top of what it has already.")]
public class RightsGrantDto
{
    /// <summary>
    /// Gets or sets whether the grant names a user or a group.
    /// </summary>
    [Description("Who the grant is for: user (one user, by user name) or group (every member of the group, by group name).")]
    public string Kind { get; set; } = "user";

    /// <summary>
    /// Gets or sets the user or group name.
    /// </summary>
    [Description("The user name or the group name, as in the user store. It may not hold ; = or :.")]
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the letters.
    /// </summary>
    [Description("The letters this user or group gets: R read, W write (change and overwrite), A append (add to the end only), C common (stored and shown, not yet enforced), D directory (create, delete, rename and change the rights). Empty: nothing.")]
    public string Rights { get; set; } = string.Empty;
}

/// <summary>
/// One friend on a user's friend list.
/// </summary>
[Description("One friend on a user's friend list: a user, or a group whose members are all friends. A friend of the owner of a file gets the file's friend level, cut down to the friend's own letters here. A user has at most eight friends, and a group takes one of the eight places. A SINTRAN disk image's own friend lists hold users only.")]
public class FriendDto
{
    /// <summary>
    /// Gets or sets whether the friend is a user or a group.
    /// </summary>
    [Description("What the friend is: user (one user) or group (every member of the group is a friend).")]
    public string Kind { get; set; } = "user";

    /// <summary>
    /// Gets or sets the friend's user id.
    /// </summary>
    [Description("The user id of the friend. Empty when the friend is a group.")]
    public string UserId { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the friend's user name.
    /// </summary>
    [Description("The user name of the friend. Empty when the friend is a group, or when that user no longer exists.")]
    public string Username { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the friend group's id.
    /// </summary>
    [Description("The group id of the friend. Empty when the friend is a user.")]
    public string GroupId { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the friend group's name.
    /// </summary>
    [Description("The group name of the friend. Empty when the friend is a user, or when that group no longer exists.")]
    public string GroupName { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the friend's letters.
    /// </summary>
    [Description("The most this friend may do in the owner's files, as letters R read, W write, A append, C common, D directory. The file's friend level cuts it down further.")]
    public string Rights { get; set; } = string.Empty;
}

/// <summary>
/// Adds a friend, or changes the letters of one already on the list.
/// </summary>
[Description("The letters a friend gets.")]
public class SetFriendRequest
{
    /// <summary>
    /// Gets or sets the friend's letters.
    /// </summary>
    [Description("The most the friend may do in the owner's files, as letters R read, W write, A append, C common, D directory. Empty: RWA, which is what SINTRAN's @CREATE-FRIEND gives.")]
    public string Rights { get; set; } = string.Empty;
}
