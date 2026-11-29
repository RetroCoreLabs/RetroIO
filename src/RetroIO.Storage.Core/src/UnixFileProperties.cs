//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

namespace RetroIO.Storage.Core
{
    /// <summary>
    /// The property keys of a Unix inode, shared by the Unix file systems (V7, BSD FFS).
    /// </summary>
    public static class UnixFileProperties
    {
        /// <summary>
        /// The permission bits of the mode, with set-user-id, set-group-id and sticky (0 to 7777 octal).
        /// </summary>
        public const string ModeKey = "unix.mode";

        /// <summary>
        /// The owner's user id.
        /// </summary>
        public const string UidKey = "unix.uid";

        /// <summary>
        /// The group id.
        /// </summary>
        public const string GidKey = "unix.gid";

        /// <summary>
        /// The three keys.
        /// </summary>
        public static readonly string[] Keys = { ModeKey, UidKey, GidKey };

        /// <summary>
        /// The descriptions of the three keys, as the Unix drivers read them; none can be changed
        /// (the drivers read these file systems only).
        /// </summary>
        public static readonly OptionDescription[] Descriptions =
        {
            new OptionDescription
            {
                Id = ModeKey,
                Label = "Mode",
                Description = "The permission bits of the inode: owner, group and others, each read, write and execute, with set-user-id, set-group-id and sticky. Shown as a number; in octal it is the familiar 0755 form.",
                Kind = OptionKind.Number,
                Minimum = 0,
                Maximum = 4095,
                CanChange = false,
            },
            new OptionDescription
            {
                Id = UidKey,
                Label = "Owner",
                Description = "The user id of the file's owner, as stored in the inode.",
                Kind = OptionKind.Number,
                Minimum = 0,
                Maximum = 65535,
                CanChange = false,
            },
            new OptionDescription
            {
                Id = GidKey,
                Label = "Group",
                Description = "The group id of the file, as stored in the inode.",
                Kind = OptionKind.Number,
                Minimum = 0,
                Maximum = 65535,
                CanChange = false,
            },
        };
    }
}
