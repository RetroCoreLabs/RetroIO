//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Text.Json.Serialization;

namespace RetroIO.Identity
{
    /// <summary>
    /// One entry on a user's friend list: another user, or a group, and the most that user (or every
    /// member of that group) may do in the owner's files at the friend level. SINTRAN III friend lists
    /// hold users only; the user store also allows a group (Ronny, 2026-11-30), and a group takes one of
    /// the eight places like a user does.
    /// </summary>
    public sealed class RetroFriend
    {
        /// <summary>
        /// The most friends one user may have. SINTRAN III keeps eight friend words in each user
        /// entry (bytes 48-63), so eight is the limit there and here.
        /// </summary>
        public const int MaxFriendsPerUser = 8;

        /// <summary>
        /// The friend's user ID; empty when the friend is a group.
        /// </summary>
        public Guid UserId { get; set; }

        /// <summary>
        /// The friend's group ID; empty when the friend is a user. A friend list saved before groups
        /// could be friends has no such field, so every entry in it reads back as a user.
        /// </summary>
        public Guid GroupId { get; set; }

        /// <summary>
        /// True when the friend is a group.
        /// </summary>
        [JsonIgnore]
        public bool IsGroup => GroupId != Guid.Empty;

        /// <summary>
        /// The friend's own mask: read 1, write 2, append 4, common 8, directory 16, the same bits as
        /// the rights word. What the friend may do in a file is this mask ANDed with the file's friend
        /// level. SINTRAN's @CREATE-FRIEND gives read, write and append (7).
        /// </summary>
        public byte Mask { get; set; } = 7;
    }
}
