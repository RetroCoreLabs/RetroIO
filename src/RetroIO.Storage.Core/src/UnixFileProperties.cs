//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;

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
                Description = "The permission bits of the inode: owner, group and others, each read, write and execute, with set-user-id, set-group-id and sticky. Shown as ls -l shows it, for example rwxr-xr-x for 0755.",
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

        /// <summary>
        /// Gives the permission bits as ls -l shows them, nine letters.
        /// </summary>
        /// <param name="mode">
        /// The low twelve bits of the inode mode.
        /// </param>
        /// <returns>
        /// The letters, for example rwxr-xr-x for 0755.
        /// </returns>
        /// <remarks>
        /// The POSIX ls page, long format: r, w and x for owner, group and others in that order; the
        /// set-user-id bit (04000) shows as s in the owner's execute place, or S when that x is not
        /// set; set-group-id (02000) the same in the group's place; the sticky bit (01000) as t in
        /// the others' place, or T without x.
        /// </remarks>
        public static string ModeText(long mode)
        {
            Span<char> c = stackalloc char[9];
            c[0] = (mode & 0x100) != 0 ? 'r' : '-';
            c[1] = (mode & 0x080) != 0 ? 'w' : '-';
            c[2] = Execute((mode & 0x040) != 0, (mode & 0x800) != 0, 's');
            c[3] = (mode & 0x020) != 0 ? 'r' : '-';
            c[4] = (mode & 0x010) != 0 ? 'w' : '-';
            c[5] = Execute((mode & 0x008) != 0, (mode & 0x400) != 0, 's');
            c[6] = (mode & 0x004) != 0 ? 'r' : '-';
            c[7] = (mode & 0x002) != 0 ? 'w' : '-';
            c[8] = Execute((mode & 0x001) != 0, (mode & 0x200) != 0, 't');
            return new string(c);
        }

        private static char Execute(bool x, bool special, char letter)
        {
            if (special)
            {
                return x ? letter : char.ToUpperInvariant(letter);
            }

            return x ? 'x' : '-';
        }
    }
}
