//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;

namespace RetroIO.Identity
{
    /// <summary>
    /// One entry on a user's friend list, as on SINTRAN III: another user, and the most that user may
    /// do in the owner's files at the friend level. A friend is always a user, never a group.
    /// </summary>
    public sealed class RetroFriend
    {
        /// <summary>
        /// The most friends one user may have. SINTRAN III keeps eight friend words in each user
        /// entry (bytes 48-63), so eight is the limit there and here.
        /// </summary>
        public const int MaxFriendsPerUser = 8;

        /// <summary>
        /// The friend's user ID.
        /// </summary>
        public Guid UserId { get; set; }

        /// <summary>
        /// The friend's own mask: read 1, write 2, append 4, common 8, directory 16, the same bits as
        /// the rights word. What the friend may do in a file is this mask ANDed with the file's friend
        /// level. SINTRAN's @CREATE-FRIEND gives read, write and append (7).
        /// </summary>
        public byte Mask { get; set; } = 7;
    }
}
