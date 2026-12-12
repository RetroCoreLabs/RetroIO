//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;

namespace RetroIO.Identity
{
    /// <summary>
    /// RetroIDP User - GUID-based internal identity
    /// Primary identity that never changes, globally unique
    /// </summary>
    public sealed class RetroUser
    {
        /// <summary>
        /// Primary identity (never changes, globally unique)
        /// </summary>
        public Guid UserId { get; set; }

        /// <summary>
        /// Username (unique, can be changed)
        /// </summary>
        public string Username { get; set; } = string.Empty;

        /// <summary>
        /// Display name (for UI)
        /// </summary>
        public string DisplayName { get; set; } = string.Empty;

        /// <summary>
        /// Email (optional, for notifications)
        /// </summary>
        public string? Email { get; set; }

        /// <summary>
        /// Password hash (Argon2id) - only for password auth
        /// </summary>
        public string? PasswordHash { get; set; }

        /// <summary>
        /// The SINTRAN password word (<see cref="SintranPasswordWord.Fold"/>), stored beside the hash
        /// each time the password is set or changed, because a COSMOS client sends this word and never
        /// the password. Null when the password has not been set since this was added: such a user
        /// cannot log in to a COSMOS pack with security on until the password is set again.
        /// </summary>
        public ushort? SintranPasswordWord { get; set; }

        /// <summary>
        /// The Argon2id hash of the user's TNFS password, or null when the user has none.
        /// </summary>
        /// <remarks>
        /// TNFS sends the user name and password as plain text, and no TNFS client can encrypt it, so a
        /// TNFS login is checked against this password only, never against <see cref="PasswordHash"/>.
        /// Anyone who can see the network traffic then learns only this password, not the main one.
        /// A user without one cannot log in over TNFS by name. Set it with
        /// <see cref="IRetroIDP.SetTnfsPasswordAsync"/> (decided by Ronny, 2026-12-01).
        /// </remarks>
        public string? TnfsPasswordHash { get; set; }

        /// <summary>
        /// The addresses this user may log in to TNFS from, as CIDR ranges such as
        /// <c>192.168.1.0/24</c> or <c>fd00::/8</c>. Empty means every address.
        /// </summary>
        /// <remarks>
        /// Checked by <see cref="AddressRanges.Contains"/>. A TNFS login from an address outside
        /// every range is refused even with the right password.
        /// </remarks>
        public List<string> TnfsAllowedAddresses { get; set; } = new();

        /// <summary>
        /// Member of these groups (list of group GUIDs)
        /// </summary>
        public List<Guid> Groups { get; set; } = new();

        /// <summary>
        /// External identity mappings (OAuth, LDAP, etc.)
        /// </summary>
        public List<ExternalIdentity> ExternalIdentities { get; set; } = new();

        /// <summary>
        /// Is account active?
        /// </summary>
        public bool IsActive { get; set; } = true;

        /// <summary>
        /// Is admin? (bypass all permission checks)
        /// </summary>
        public bool IsAdmin { get; set; } = false;

        /// <summary>
        /// When null, TNFS access is allowed (legacy default).
        /// </summary>
        public bool? AllowTnfs { get; set; }

        /// <summary>
        /// When null, Econet access is denied until explicitly enabled.
        /// </summary>
        public bool? AllowEconet { get; set; }

        /// <summary>
        /// When null, dial-up access (RetroServer's emulated ISP) is denied until an admin turns it on
        /// (Ronny, 2026-11-22: only ticked users may dial in).
        /// </summary>
        public bool? AllowDialUp { get; set; }

        /// <summary>
        /// The user's own setting for the XMSG file server; null lets the user's groups decide, and with none
        /// granting it the user does not have it (RetroRights.Has; Ronny, 2026-12-08: off until granted).
        /// </summary>
        public bool? AllowXmsgFileServer { get; set; }

        /// <summary>
        /// The user's own setting for logging in to the XMSG console; null lets the groups decide (RetroRights.Has).
        /// </summary>
        public bool? AllowXmsgConsole { get; set; }

        /// <summary>
        /// The user's own setting for XMSG file sync; null lets the groups decide (RetroRights.Has).
        /// </summary>
        public bool? AllowXmsgSync { get; set; }

        /// <summary>
        /// The user's own setting for making X.25 calls; null lets the groups decide (RetroRights.Has).
        /// </summary>
        public bool? AllowX25Call { get; set; }

        /// <summary>
        /// The user's own setting for joining the Ethernet hub; null lets the groups decide (RetroRights.Has).
        /// </summary>
        public bool? AllowEthernetHub { get; set; }

        /// <summary>
        /// The fixed IPv4 address a dial-up call by this user gets, in dotted form (for example
        /// <c>10.42.0.20</c>); null for a free address from the pool. A call whose fixed address is
        /// already in use is refused.
        /// </summary>
        public string? DialUpAddress { get; set; }

        /// <summary>
        /// Created timestamp
        /// </summary>
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Last successful login on any protocol
        /// </summary>
        public DateTime? LastLoginAt { get; set; }

        /// <summary>
        /// Last successful TNFS login
        /// </summary>
        public DateTime? LastLoginTnfsAt { get; set; }

        /// <summary>
        /// Last successful Econet login
        /// </summary>
        public DateTime? LastLoginEconetAt { get; set; }

        /// <summary>
        /// Last successful dial-up login
        /// </summary>
        public DateTime? LastLoginDialUpAt { get; set; }

        /// <summary>
        /// Last failed login attempt (wrong password or protocol denied)
        /// </summary>
        public DateTime? LastFailedLoginAt { get; set; }

        /// <summary>
        /// Additional metadata
        /// </summary>
        public Dictionary<string, string> Metadata { get; set; } = new();

        /// <summary>
        /// The user's friends: at most <see cref="RetroFriend.MaxFriendsPerUser"/> other users, each
        /// with its own mask. A friend gets that mask ANDed with the friend level of this user's files.
        /// Change it through <see cref="IRetroIDP.SetFriendAsync"/> so the limit is kept.
        /// </summary>
        public List<RetroFriend> Friends { get; set; } = new();

        /// <summary>
        /// Gets whether TNFS access is allowed, which is true when AllowTnfs is not set.
        /// </summary>
        public bool EffectiveAllowTnfs => AllowTnfs ?? true;

        /// <summary>
        /// Gets whether Econet access is allowed, which is false when AllowEconet is not set.
        /// </summary>
        public bool EffectiveAllowEconet => AllowEconet ?? false;

        /// <summary>
        /// Gets whether dial-up access is allowed, which is false when AllowDialUp is not set.
        /// </summary>
        public bool EffectiveAllowDialUp => AllowDialUp ?? false;
    }
}
