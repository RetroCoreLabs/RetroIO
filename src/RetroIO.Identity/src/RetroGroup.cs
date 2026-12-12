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
    /// RetroIDP Group - GUID-based group identity
    /// </summary>
    public sealed class RetroGroup
    {
        /// <summary>
        /// Primary identity (never changes)
        /// </summary>
        public Guid GroupId { get; set; }

        /// <summary>
        /// Group name (unique)
        /// </summary>
        public string GroupName { get; set; } = string.Empty;

        /// <summary>
        /// Description
        /// </summary>
        public string Description { get; set; } = string.Empty;

        /// <summary>
        /// Members (list of user GUIDs)
        /// </summary>
        public List<Guid> Members { get; set; } = new();

        /// <summary>
        /// Gets or sets whether members may use the XMSG file server. A group only grants, never refuses
        /// (Ronny, 2026-12-08); a member's own setting can still refuse it (RetroRights.Has).
        /// </summary>
        public bool GrantsXmsgFileServer { get; set; }

        /// <summary>
        /// Gets or sets whether members may log in to the XMSG console.
        /// </summary>
        public bool GrantsXmsgConsole { get; set; }

        /// <summary>
        /// Gets or sets whether members may use XMSG file sync.
        /// </summary>
        public bool GrantsXmsgSync { get; set; }

        /// <summary>
        /// Gets or sets whether members may make X.25 calls.
        /// </summary>
        public bool GrantsX25Call { get; set; }

        /// <summary>
        /// Gets or sets whether members may join the Ethernet hub.
        /// </summary>
        public bool GrantsEthernetHub { get; set; }

        /// <summary>
        /// Created timestamp
        /// </summary>
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Additional metadata
        /// </summary>
        public Dictionary<string, string> Metadata { get; set; } = new();
    }
}
