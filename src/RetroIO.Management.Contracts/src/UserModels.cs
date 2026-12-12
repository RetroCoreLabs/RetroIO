//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

namespace RetroIO.Management.Contracts;

/// <summary>
/// A list of users.
/// </summary>
public class UserListResponse
{
    /// <summary>
    /// Gets or sets the users.
    /// </summary>
    public List<UserDto> Users { get; set; } = new();
    /// <summary>
    /// Gets or sets the number of users.
    /// </summary>
    public int Total { get; set; }
}

/// <summary>
/// One user account.
/// </summary>
public class UserDto
{
    /// <summary>
    /// Gets or sets the user identifier.
    /// </summary>
    public string UserId { get; set; } = string.Empty;
    /// <summary>
    /// Gets or sets the user name.
    /// </summary>
    public string Username { get; set; } = string.Empty;
    /// <summary>
    /// Gets or sets the display name.
    /// </summary>
    public string DisplayName { get; set; } = string.Empty;
    /// <summary>
    /// Gets or sets the e-mail address, or null when there is none.
    /// </summary>
    public string? Email { get; set; }
    /// <summary>
    /// Gets or sets whether the account is active.
    /// </summary>
    public bool IsActive { get; set; }
    /// <summary>
    /// Gets or sets whether the account is an administrator.
    /// </summary>
    public bool IsAdmin { get; set; }
    /// <summary>
    /// Gets or sets whether the user may use TNFS.
    /// </summary>
    public bool AllowTnfs { get; set; }
    /// <summary>
    /// Gets or sets whether the user has a TNFS password. The password itself is never sent back.
    /// </summary>
    [System.ComponentModel.Description("Whether this user has a TNFS password. TNFS sends the password as plain text, so a TNFS login is checked only against this separate password, never the main one. A user without one cannot log in over TNFS by name.")]
    public bool TnfsPasswordSet { get; set; }
    /// <summary>
    /// Gets or sets the address ranges the user may log in to TNFS from, in CIDR form. Empty means every address.
    /// </summary>
    [System.ComponentModel.Description("The addresses this user may log in to TNFS from, written like firewall rules: 192.168.1.0/24, 10.0.0.5/32, fd00::/8. Empty means every address. The TNFS server's own list is checked too: a login must be inside both.")]
    public List<string> TnfsAllowedAddresses { get; set; } = new();
    /// <summary>
    /// Gets or sets whether the user may use Econet.
    /// </summary>
    public bool AllowEconet { get; set; }
    /// <summary>
    /// Gets or sets whether the user may dial in to the emulated ISP.
    /// </summary>
    public bool AllowDialUp { get; set; }

    /// <summary>
    /// Gets or sets the user's own setting for whether they may use the XMSG file server: allow, refuse, or groups (the user's groups decide; with none granting it, no).
    /// </summary>
    public string XmsgFileServer { get; set; } = "groups";

    /// <summary>
    /// Gets or sets the user's own setting for whether they may log in to the XMSG console: allow, refuse, or groups (the user's groups decide; with none granting it, no).
    /// </summary>
    public string XmsgConsole { get; set; } = "groups";

    /// <summary>
    /// Gets or sets the user's own setting for whether they may use XMSG file sync: allow, refuse, or groups (the user's groups decide; with none granting it, no).
    /// </summary>
    public string XmsgSync { get; set; } = "groups";

    /// <summary>
    /// Gets or sets the user's own setting for whether they may make X.25 calls: allow, refuse, or groups (the user's groups decide; with none granting it, no).
    /// </summary>
    public string X25Call { get; set; } = "groups";

    /// <summary>
    /// Gets or sets the user's own setting for whether they may join the Ethernet hub: allow, refuse, or groups (the user's groups decide; with none granting it, no).
    /// </summary>
    public string EthernetHub { get; set; } = "groups";

    /// <summary>
    /// Gets or sets the fixed address a dial-up call gets, or null for one from the pool.
    /// </summary>
    public string? DialUpAddress { get; set; }
    /// <summary>
    /// Gets or sets the names of the groups the user belongs to.
    /// </summary>
    public List<string> Groups { get; set; } = new();
    /// <summary>
    /// Gets or sets the ids of the groups the user belongs to, in the same order as <see cref="Groups"/>.
    /// </summary>
    public List<string> GroupIds { get; set; } = new();
    /// <summary>
    /// Gets or sets when the account was created.
    /// </summary>
    public DateTime CreatedAt { get; set; }
    /// <summary>
    /// Gets or sets the time of the last login, or null when there is none.
    /// </summary>
    public DateTime? LastLoginAt { get; set; }
    /// <summary>
    /// Gets or sets the time of the last TNFS login, or null when there is none.
    /// </summary>
    public DateTime? LastLoginTnfsAt { get; set; }
    /// <summary>
    /// Gets or sets the time of the last Econet login, or null when there is none.
    /// </summary>
    public DateTime? LastLoginEconetAt { get; set; }
    /// <summary>
    /// Gets or sets the time of the last dial-up login, or null when there is none.
    /// </summary>
    public DateTime? LastLoginDialUpAt { get; set; }
    /// <summary>
    /// Gets or sets the time of the last failed login, or null when there is none.
    /// </summary>
    public DateTime? LastFailedLoginAt { get; set; }
    /// <summary>
    /// Gets or sets whether the user can log in to a COSMOS pack with security on. A COSMOS client
    /// never sends the password, only a 16-bit SINTRAN word folded from it, so that word is stored
    /// each time the password is set or changed. False means the password was set before the word was
    /// kept: the user must set the password again before using a secured COSMOS pack.
    /// </summary>
    [System.ComponentModel.Description("Whether this user can log in to a COSMOS pack with security on. A COSMOS client never sends the password, only a 16-bit SINTRAN word made from it, and that word is stored only when the password is set or changed. False means the user must set the password again before using a secured COSMOS pack.")]
    public bool CanUseSecuredCosmosPacks { get; set; }
    /// <summary>
    /// Gets or sets the user's free space on the Econet file server, in bytes.
    /// </summary>
    /// <remarks>
    /// Acorn's Level 3 file server keeps this per user and refuses a save that does not fit. A save
    /// takes the file's length from it, a delete gives it back. 263,172 bytes when never set.
    /// </remarks>
    [System.ComponentModel.Description("How many bytes this user may still save on the Econet file server. A save takes the file's size from it and is refused with \"Insufficient space\" when it does not fit; deleting a file gives the size back. A user that never had it set has 263,172 bytes, as on an Acorn Level 3 file server.")]
    public uint EconetFreeSpace { get; set; }
    /// <summary>
    /// Gets or sets whether the user has Econet low privilege (<c>*PRIV name L</c>).
    /// </summary>
    [System.ComponentModel.Description("Econet low privilege. The user can log in to the Econet file server but may not change the password or the boot option. Set from an Econet station with *PRIV name L; *PRIV name with no letter clears it.")]
    public bool EconetLowPrivilege { get; set; }
    /// <summary>
    /// Gets or sets whether the user is locked out of the Econet file server.
    /// </summary>
    /// <remarks>
    /// Kept in the user's metadata as <c>econet.locked</c>, which the file server reads at login.
    /// </remarks>
    [System.ComponentModel.Description("Econet account locked. The password is checked, then the Econet file server refuses the login with \"Account locked\". Acorn's Level 3 file server has no such lock; it is a RetroSrv extension, set only here (on the BBC, *PRIV name L gives low privilege, as in Level 3).")]
    public bool EconetLocked { get; set; }
    /// <summary>
    /// Gets or sets the user's Econet home folder (econet.home).
    /// </summary>
    /// <remarks>
    /// Kept in the user's metadata under the key the Econet file server reads at login.
    /// </remarks>
    [System.ComponentModel.Description("Econet home folder: the folder a user starts in after logging in to the Econet file server from a BBC Micro, and where $ and & lead, written as an Acorn path such as $.ALICE. A BBC user changes the same value with *SETHOME.")]
    public string EconetHome { get; set; } = string.Empty;
    /// <summary>
    /// Gets or sets the user's Econet library folder (econet.lib).
    /// </summary>
    /// <remarks>
    /// Kept in the user's metadata under the key the Econet file server reads at login.
    /// </remarks>
    [System.ComponentModel.Description("Econet library folder: the folder the Econet file server searches for a program the user runs by name (like a PATH on a PC), written as an Acorn path such as $.Library. A BBC user changes the same value with *SETLIB.")]
    public string EconetLibrary { get; set; } = string.Empty;
    /// <summary>
    /// Gets or sets the number of the user's Econet home disc (econet.homeDisc).
    /// </summary>
    /// <remarks>
    /// Kept in the user's metadata under the key the Econet file server reads at login.
    /// </remarks>
    [System.ComponentModel.Description("Econet home disc: the number of the disc the home folder is on (0 is the first disc). An Acorn file server serves several discs, each a separate drive with its own name and its own $ root.")]
    public byte EconetHomeDisc { get; set; }
    /// <summary>
    /// Gets or sets the Econet discs the user may see, one bit per disc (econet.discMask).
    /// </summary>
    /// <remarks>
    /// Kept in the user's metadata under the key the Econet file server reads at login.
    /// </remarks>
    [System.ComponentModel.Description("Econet discs this user may see, one bit per disc number: bit 0 is disc 0, bit 1 disc 1, and so on (1 = only disc 0, 65535 = all discs). A disc that is not allowed does not show to the user. A BBC system user changes the same value with *DISCMASK.")]
    public ushort EconetDiscs { get; set; }
}
/// <summary>
/// A request to create a user account.
/// </summary>
public class CreateUserRequest
{
    /// <summary>
    /// Gets or sets the user name.
    /// </summary>
    public string Username { get; set; } = string.Empty;
    /// <summary>
    /// Gets or sets the password.
    /// </summary>
    public string Password { get; set; } = string.Empty;
    /// <summary>
    /// Gets or sets the display name, or null when there is none.
    /// </summary>
    public string? DisplayName { get; set; }
    /// <summary>
    /// Gets or sets the e-mail address, or null when there is none.
    /// </summary>
    public string? Email { get; set; }
    /// <summary>
    /// Gets or sets the ids of the groups to put the user in (Ronny 2026-11-10: ids, not names, so a group can be
    /// renamed without touching its members). An unknown id refuses the whole request. Until 2026-11-10 this list
    /// was called Groups, held names, and the server threw it away.
    /// </summary>
    public List<string> GroupIds { get; set; } = new();

    /// <summary>
    /// Gets or sets whether the user may use TNFS. Null means the server's default (yes).
    /// </summary>
    public bool? AllowTnfs { get; set; }

    /// <summary>
    /// Gets or sets the user's TNFS password, or null for none. It is stored as a hash and never sent back.
    /// </summary>
    [System.ComponentModel.Description("A separate password for TNFS logins only. TNFS sends it as plain text, so it should not be the same as the main password. Empty means none: the user then cannot log in over TNFS by name.")]
    public string? TnfsPassword { get; set; }

    /// <summary>
    /// Gets or sets the address ranges the user may log in to TNFS from, in CIDR form, or null for every address.
    /// </summary>
    [System.ComponentModel.Description("The addresses this user may log in to TNFS from, written like firewall rules: 192.168.1.0/24, 10.0.0.5/32, fd00::/8. Empty means every address.")]
    public List<string>? TnfsAllowedAddresses { get; set; }

    /// <summary>
    /// Gets or sets whether the user may use Econet. Null means the server's default (no).
    /// </summary>
    public bool? AllowEconet { get; set; }
    /// <summary>
    /// Gets or sets whether the user may dial in. Null means the server's default (no).
    /// </summary>
    public bool? AllowDialUp { get; set; }

    /// <summary>
    /// Gets or sets whether the user may use the XMSG file server: allow, refuse, or groups. Null means groups (off until a group grants it).
    /// </summary>
    public string? XmsgFileServer { get; set; }

    /// <summary>
    /// Gets or sets whether the user may log in to the XMSG console: allow, refuse, or groups. Null means groups (off until a group grants it).
    /// </summary>
    public string? XmsgConsole { get; set; }

    /// <summary>
    /// Gets or sets whether the user may use XMSG file sync: allow, refuse, or groups. Null means groups (off until a group grants it).
    /// </summary>
    public string? XmsgSync { get; set; }

    /// <summary>
    /// Gets or sets whether the user may make X.25 calls: allow, refuse, or groups. Null means groups (off until a group grants it).
    /// </summary>
    public string? X25Call { get; set; }

    /// <summary>
    /// Gets or sets whether the user may join the Ethernet hub: allow, refuse, or groups. Null means groups (off until a group grants it).
    /// </summary>
    public string? EthernetHub { get; set; }

    /// <summary>
    /// Gets or sets the fixed dial-up address in dotted form, or null for one from the pool.
    /// </summary>
    public string? DialUpAddress { get; set; }
    /// <summary>
    /// Gets or sets the user's free space on the Econet file server in bytes. Null means 263,172,
    /// what Acorn's Level 3 file server gives a new user.
    /// </summary>
    [System.ComponentModel.Description("How many bytes this user may save on the Econet file server. Empty gives 263,172 bytes, as an Acorn Level 3 file server gives a new user.")]
    public uint? EconetFreeSpace { get; set; }
    /// <summary>
    /// Gets or sets whether the user has Econet low privilege. Null means no.
    /// </summary>
    [System.ComponentModel.Description("Econet low privilege: the user can log in to the Econet file server but may not change the password or the boot option.")]
    public bool? EconetLowPrivilege { get; set; }
    /// <summary>
    /// Gets or sets whether the user is locked out of the Econet file server. Null means no.
    /// </summary>
    [System.ComponentModel.Description("Econet account locked: the Econet file server refuses this user's login with \"Account locked\". Empty means not locked.")]
    public bool? EconetLocked { get; set; }
    /// <summary>
    /// Gets or sets the user's Econet home folder (econet.home), or null for the default.
    /// </summary>
    /// <remarks>
    /// Kept in the user's metadata under the key the Econet file server reads at login.
    /// </remarks>
    [System.ComponentModel.Description("Econet home folder: the folder a user starts in after logging in to the Econet file server from a BBC Micro, and where $ and & lead, written as an Acorn path such as $.ALICE. A BBC user changes the same value with *SETHOME. Empty gives the default. The default is $.")]
    public string? EconetHome { get; set; }
    /// <summary>
    /// Gets or sets the user's Econet library folder (econet.lib), or null for the default.
    /// </summary>
    /// <remarks>
    /// Kept in the user's metadata under the key the Econet file server reads at login.
    /// </remarks>
    [System.ComponentModel.Description("Econet library folder: the folder the Econet file server searches for a program the user runs by name (like a PATH on a PC), written as an Acorn path such as $.Library. A BBC user changes the same value with *SETLIB. Empty gives the default. The default is LIB:$.Library.")]
    public string? EconetLibrary { get; set; }
    /// <summary>
    /// Gets or sets the number of the user's Econet home disc (econet.homeDisc), or null for the default.
    /// </summary>
    /// <remarks>
    /// Kept in the user's metadata under the key the Econet file server reads at login.
    /// </remarks>
    [System.ComponentModel.Description("Econet home disc: the number of the disc the home folder is on (0 is the first disc). An Acorn file server serves several discs, each a separate drive with its own name and its own $ root. Empty gives the default. The default is 0.")]
    public byte? EconetHomeDisc { get; set; }
    /// <summary>
    /// Gets or sets the Econet discs the user may see, one bit per disc (econet.discMask), or null for the default.
    /// </summary>
    /// <remarks>
    /// Kept in the user's metadata under the key the Econet file server reads at login.
    /// </remarks>
    [System.ComponentModel.Description("Econet discs this user may see, one bit per disc number: bit 0 is disc 0, bit 1 disc 1, and so on (1 = only disc 0, 65535 = all discs). A disc that is not allowed does not show to the user. A BBC system user changes the same value with *DISCMASK. Empty gives the default. The default is 1, only disc 0.")]
    public ushort? EconetDiscs { get; set; }
}
/// <summary>
/// A request to change a user account. A property left null is not changed.
/// </summary>
public class UpdateUserRequest
{
    /// <summary>
    /// Gets or sets the new display name, or null to keep the current one.
    /// </summary>
    public string? DisplayName { get; set; }
    /// <summary>
    /// Gets or sets the new e-mail address, or null to keep the current one.
    /// </summary>
    public string? Email { get; set; }
    /// <summary>
    /// Gets or sets whether the account is active, or null to keep the current value.
    /// </summary>
    public bool? IsActive { get; set; }
    /// <summary>
    /// Gets or sets whether the user may use TNFS, or null to keep the current value.
    /// </summary>
    public bool? AllowTnfs { get; set; }
    /// <summary>
    /// Gets or sets a new TNFS password, or null to keep the current one. Never sent back.
    /// </summary>
    [System.ComponentModel.Description("A new separate password for TNFS logins only. TNFS sends it as plain text, so it should not be the same as the main password. Leave it out to keep the current one.")]
    public string? NewTnfsPassword { get; set; }
    /// <summary>
    /// Gets or sets whether to remove the user's TNFS password. True removes it; null or false keeps it.
    /// </summary>
    [System.ComponentModel.Description("True removes the user's TNFS password, so the user can no longer log in over TNFS by name. Cannot be sent together with a new TNFS password.")]
    public bool? ClearTnfsPassword { get; set; }
    /// <summary>
    /// Gets or sets the new address ranges the user may log in to TNFS from, or null to keep them. An
    /// empty list allows every address.
    /// </summary>
    [System.ComponentModel.Description("The addresses this user may log in to TNFS from, written like firewall rules: 192.168.1.0/24, 10.0.0.5/32, fd00::/8. An empty list means every address; leave it out to keep the current list.")]
    public List<string>? TnfsAllowedAddresses { get; set; }
    /// <summary>
    /// Gets or sets whether the user may use Econet, or null to keep the current value.
    /// </summary>
    public bool? AllowEconet { get; set; }
    /// <summary>
    /// Gets or sets whether the user may dial in, or null to keep the current value.
    /// </summary>
    public bool? AllowDialUp { get; set; }

    /// <summary>
    /// Gets or sets whether the user may use the XMSG file server: allow, refuse, or groups; null keeps the current value.
    /// </summary>
    public string? XmsgFileServer { get; set; }

    /// <summary>
    /// Gets or sets whether the user may log in to the XMSG console: allow, refuse, or groups; null keeps the current value.
    /// </summary>
    public string? XmsgConsole { get; set; }

    /// <summary>
    /// Gets or sets whether the user may use XMSG file sync: allow, refuse, or groups; null keeps the current value.
    /// </summary>
    public string? XmsgSync { get; set; }

    /// <summary>
    /// Gets or sets whether the user may make X.25 calls: allow, refuse, or groups; null keeps the current value.
    /// </summary>
    public string? X25Call { get; set; }

    /// <summary>
    /// Gets or sets whether the user may join the Ethernet hub: allow, refuse, or groups; null keeps the current value.
    /// </summary>
    public string? EthernetHub { get; set; }

    /// <summary>
    /// Gets or sets the fixed dial-up address in dotted form; null keeps the current value, an
    /// empty string clears it (the pool is used again).
    /// </summary>
    public string? DialUpAddress { get; set; }
    /// <summary>
    /// Gets or sets the ids of every group the user should be in, or null to keep the membership as it is. The user is
    /// taken out of any group not listed. An unknown id refuses the whole request.
    /// </summary>
    public List<string>? GroupIds { get; set; }
    /// <summary>
    /// Gets or sets the user's free space on the Econet file server in bytes, or null to keep it.
    /// </summary>
    [System.ComponentModel.Description("How many bytes this user may still save on the Econet file server. Empty keeps the current value.")]
    public uint? EconetFreeSpace { get; set; }
    /// <summary>
    /// Gets or sets whether the user has Econet low privilege, or null to keep it.
    /// </summary>
    [System.ComponentModel.Description("Econet low privilege: the user can log in to the Econet file server but may not change the password or the boot option. Empty keeps the current value.")]
    public bool? EconetLowPrivilege { get; set; }
    /// <summary>
    /// Gets or sets whether the user is locked out of the Econet file server, or null to keep it.
    /// </summary>
    [System.ComponentModel.Description("Econet account locked: the Econet file server refuses this user's login with \"Account locked\". Empty keeps the current value.")]
    public bool? EconetLocked { get; set; }
    /// <summary>
    /// Gets or sets the user's Econet home folder (econet.home), or null to keep it.
    /// </summary>
    /// <remarks>
    /// Kept in the user's metadata under the key the Econet file server reads at login.
    /// </remarks>
    [System.ComponentModel.Description("Econet home folder: the folder a user starts in after logging in to the Econet file server from a BBC Micro, and where $ and & lead, written as an Acorn path such as $.ALICE. A BBC user changes the same value with *SETHOME. Empty keeps the current value.")]
    public string? EconetHome { get; set; }
    /// <summary>
    /// Gets or sets the user's Econet library folder (econet.lib), or null to keep it.
    /// </summary>
    /// <remarks>
    /// Kept in the user's metadata under the key the Econet file server reads at login.
    /// </remarks>
    [System.ComponentModel.Description("Econet library folder: the folder the Econet file server searches for a program the user runs by name (like a PATH on a PC), written as an Acorn path such as $.Library. A BBC user changes the same value with *SETLIB. Empty keeps the current value.")]
    public string? EconetLibrary { get; set; }
    /// <summary>
    /// Gets or sets the number of the user's Econet home disc (econet.homeDisc), or null to keep it.
    /// </summary>
    /// <remarks>
    /// Kept in the user's metadata under the key the Econet file server reads at login.
    /// </remarks>
    [System.ComponentModel.Description("Econet home disc: the number of the disc the home folder is on (0 is the first disc). An Acorn file server serves several discs, each a separate drive with its own name and its own $ root. Empty keeps the current value.")]
    public byte? EconetHomeDisc { get; set; }
    /// <summary>
    /// Gets or sets the Econet discs the user may see, one bit per disc (econet.discMask), or null to keep it.
    /// </summary>
    /// <remarks>
    /// Kept in the user's metadata under the key the Econet file server reads at login.
    /// </remarks>
    [System.ComponentModel.Description("Econet discs this user may see, one bit per disc number: bit 0 is disc 0, bit 1 disc 1, and so on (1 = only disc 0, 65535 = all discs). A disc that is not allowed does not show to the user. A BBC system user changes the same value with *DISCMASK. Empty keeps the current value.")]
    public ushort? EconetDiscs { get; set; }
}
/// <summary>
/// A request to change a password.
/// </summary>
public class ChangePasswordRequest
{
    /// <summary>
    /// Gets or sets the new password.
    /// </summary>
    public string NewPassword { get; set; } = string.Empty;
}

/// <summary>
/// A list of groups.
/// </summary>
public class GroupListResponse
{
    /// <summary>
    /// Gets or sets the groups.
    /// </summary>
    public List<GroupDto> Groups { get; set; } = new();
    /// <summary>
    /// Gets or sets the number of groups.
    /// </summary>
    public int Total { get; set; }
}

/// <summary>
/// One user group.
/// </summary>
public class GroupDto
{
    /// <summary>
    /// Gets or sets the group identifier.
    /// </summary>
    public string GroupId { get; set; } = string.Empty;
    /// <summary>
    /// Gets or sets the group name.
    /// </summary>
    public string GroupName { get; set; } = string.Empty;
    /// <summary>
    /// Gets or sets the number of members.
    /// </summary>
    public int MemberCount { get; set; }

    /// <summary>
    /// Gets or sets whether the group lets its members use the XMSG file server. A group only grants, never refuses.
    /// </summary>
    public bool GrantsXmsgFileServer { get; set; }

    /// <summary>
    /// Gets or sets whether the group lets its members log in to the XMSG console. A group only grants, never refuses.
    /// </summary>
    public bool GrantsXmsgConsole { get; set; }

    /// <summary>
    /// Gets or sets whether the group lets its members use XMSG file sync. A group only grants, never refuses.
    /// </summary>
    public bool GrantsXmsgSync { get; set; }

    /// <summary>
    /// Gets or sets whether the group lets its members make X.25 calls. A group only grants, never refuses.
    /// </summary>
    public bool GrantsX25Call { get; set; }

    /// <summary>
    /// Gets or sets whether the group lets its members join the Ethernet hub. A group only grants, never refuses.
    /// </summary>
    public bool GrantsEthernetHub { get; set; }

    /// <summary>
    /// Gets or sets when the group was created.
    /// </summary>
    public DateTime CreatedAt { get; set; }
}

/// <summary>
/// A request to create a group.
/// </summary>
public class CreateGroupRequest
{
    /// <summary>
    /// Gets or sets the group name.
    /// </summary>
    public string GroupName { get; set; } = string.Empty;
}

/// <summary>
/// A request to give a user a new name (POST api/v1/users/{userId}/rename).
/// </summary>
public class RenameUserRequest
{
    /// <summary>
    /// Gets or sets the new user name. It must not be the name of any user already, in any case.
    /// </summary>
    [System.ComponentModel.Description("The new user name. Refused when any user already has that name, in any case, the user's own name included.")]
    public string NewName { get; set; } = string.Empty;
}

/// <summary>
/// What a user rename changed, and everything it could not change.
/// </summary>
public class RenameUserResultDto
{
    /// <summary>
    /// Gets or sets the name the user had.
    /// </summary>
    public string OldName { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the name the user has now.
    /// </summary>
    public string NewName { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets how many files and folders now have the new name as their owner.
    /// </summary>
    public int OwnersChanged { get; set; }

    /// <summary>
    /// Gets or sets each user folder moved, as "storage: users/OLD -> users/NEW".
    /// </summary>
    public List<string> FoldersMoved { get; set; } = new List<string>();

    /// <summary>
    /// Gets or sets every file, folder or storage the rename could not change, with the reason. Empty when
    /// everything was changed.
    /// </summary>
    public List<RenameUserProblemDto> NotChanged { get; set; } = new List<RenameUserProblemDto>();
}

/// <summary>
/// One thing a user rename could not change.
/// </summary>
public class RenameUserProblemDto
{
    /// <summary>
    /// Gets or sets the storage id, as GET api/v1/storage-folders lists it.
    /// </summary>
    public string Storage { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the path on that storage, or empty when the whole storage could not be opened.
    /// </summary>
    public string Path { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets why it was not changed, in plain words.
    /// </summary>
    public string Reason { get; set; } = string.Empty;
}

/// <summary>
/// The rights a group grants its members (PUT api/v1/groups/{groupId}/rights).
/// </summary>
public class GroupRightsRequest
{
    /// <summary>
    /// Gets or sets whether the group lets its members use the XMSG file server. A group only grants, never refuses.
    /// </summary>
    public bool GrantsXmsgFileServer { get; set; }

    /// <summary>
    /// Gets or sets whether the group lets its members log in to the XMSG console. A group only grants, never refuses.
    /// </summary>
    public bool GrantsXmsgConsole { get; set; }

    /// <summary>
    /// Gets or sets whether the group lets its members use XMSG file sync. A group only grants, never refuses.
    /// </summary>
    public bool GrantsXmsgSync { get; set; }

    /// <summary>
    /// Gets or sets whether the group lets its members make X.25 calls. A group only grants, never refuses.
    /// </summary>
    public bool GrantsX25Call { get; set; }

    /// <summary>
    /// Gets or sets whether the group lets its members join the Ethernet hub. A group only grants, never refuses.
    /// </summary>
    public bool GrantsEthernetHub { get; set; }
}
