//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.Globalization;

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
        /// The kind of file: the four type bits of the mode (the mode shifted right 12), 0 to 15.
        /// </summary>
        public const string TypeKey = "unix.type";

        /// <summary>
        /// The number of links (names) the inode has.
        /// </summary>
        public const string LinksKey = "unix.links";

        /// <summary>
        /// For a character or block device only: the device number, major in the high byte, minor in the low byte.
        /// </summary>
        public const string DeviceKey = "unix.device";

        /// <summary>
        /// For a symbolic link only: the path it points to.
        /// </summary>
        public const string TargetKey = "unix.target";

        /// <summary>
        /// The type bits of a directory, 0040000 shifted right 12 (4.2BSD and 2.11BSD sys/h/inode.h IFDIR).
        /// </summary>
        public const int TypeDirectory = 0x4;

        /// <summary>
        /// The type bits of a character device, 0020000 shifted right 12 (IFCHR).
        /// </summary>
        public const int TypeCharacterDevice = 0x2;

        /// <summary>
        /// The type bits of a block device, 0060000 shifted right 12 (IFBLK).
        /// </summary>
        public const int TypeBlockDevice = 0x6;

        /// <summary>
        /// The type bits of a symbolic link, 0120000 shifted right 12 (IFLNK, 4.2BSD and 2.11BSD).
        /// </summary>
        public const int TypeSymbolicLink = 0xA;

        /// <summary>
        /// The keys, in the order a file's properties show them.
        /// </summary>
        public static readonly string[] Keys = { TypeKey, ModeKey, LinksKey, UidKey, GidKey, DeviceKey, TargetKey };

        /// <summary>
        /// The descriptions of the keys, as the Unix drivers read them; none can be changed
        /// (the drivers read these file systems only).
        /// </summary>
        public static readonly OptionDescription[] Descriptions =
        {
            new OptionDescription
            {
                Id = TypeKey,
                Label = "Type",
                Description = "The kind of file, from the type bits of the inode mode: - file, d folder, c character device, b block device, l symbolic link, s socket, p named pipe (FIFO); ? for a type these systems do not define.",
                Kind = OptionKind.Number,
                Minimum = 0,
                Maximum = 15,
                CanChange = false,
            },
            new OptionDescription
            {
                Id = ModeKey,
                Label = "Mode",
                Description = "The permission bits of the inode: owner, group and others, each read, write and execute, with set-user-id, set-group-id and sticky. Shown as ls -l shows it, the type letter first, for example -rwxr-xr-x for a file with 0755.",
                Kind = OptionKind.Number,
                Minimum = 0,
                Maximum = 4095,
                CanChange = false,
                Listing = ListingPlace.Column,
            },
            new OptionDescription
            {
                Id = LinksKey,
                Label = "Links",
                Description = "The number of names (hard links) the inode has, as stored in the inode.",
                Kind = OptionKind.Number,
                Minimum = 0,
                Maximum = 65535,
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
            new OptionDescription
            {
                Id = DeviceKey,
                Label = "Device",
                Description = "For a character or block device: the device number, shown as ls -l shows it, major and minor (for example 3, 2). The major number picks the driver, the minor number the unit.",
                Kind = OptionKind.Number,
                Minimum = 0,
                Maximum = 65535,
                CanChange = false,
                Listing = ListingPlace.InSizeColumn,
            },
            new OptionDescription
            {
                Id = TargetKey,
                Label = "Link to",
                Description = "For a symbolic link: the path it points to, as stored in the link.",
                Kind = OptionKind.Text,
                CanChange = false,
                Listing = ListingPlace.AfterName,
            },
        };

        /// <summary>
        /// Puts the properties of one inode on its metadata.
        /// </summary>
        /// <param name="metadata">
        /// The metadata to fill.
        /// </param>
        /// <param name="mode">
        /// The whole 16-bit inode mode, type bits included.
        /// </param>
        /// <param name="links">
        /// The link count.
        /// </param>
        /// <param name="uid">
        /// The owner's user id.
        /// </param>
        /// <param name="gid">
        /// The group id.
        /// </param>
        /// <param name="device">
        /// The device number, used only when the mode says character or block device.
        /// </param>
        /// <param name="target">
        /// The link's target, used only when the mode says symbolic link; null when it could not be read.
        /// </param>
        public static void Fill(FileMetadata metadata, int mode, int links, int uid, int gid, int device, string? target)
        {
            int type = (mode >> 12) & 0xF;
            metadata.SetProperty(TypeKey, type);
            metadata.SetProperty(ModeKey, mode & 0xFFF);
            metadata.SetProperty(LinksKey, links);
            metadata.SetProperty(UidKey, uid);
            metadata.SetProperty(GidKey, gid);
            if (type == TypeCharacterDevice || type == TypeBlockDevice)
            {
                metadata.SetProperty(DeviceKey, device & 0xFFFF);
            }

            if (type == TypeSymbolicLink && target != null)
            {
                metadata.SetProperty(TargetKey, target);
            }
        }

        /// <summary>
        /// Gives a property as ls -l shows it, for the drivers' <see cref="IPropertyTextForm.PropertyText"/>.
        /// </summary>
        /// <param name="key">
        /// The property key.
        /// </param>
        /// <param name="properties">
        /// The file's properties.
        /// </param>
        /// <returns>
        /// The text, or null for a key that has no form of its own (the number is then shown).
        /// </returns>
        public static string? PropertyText(string key, IDictionary<string, object> properties)
        {
            if (key == ModeKey && ExtendedAttributeValues.TryGetLong(properties, ModeKey, out long mode))
            {
                // ls -l puts the type letter in front of the nine permission letters.
                if (ExtendedAttributeValues.TryGetLong(properties, TypeKey, out long type))
                {
                    return TypeLetter((int)type) + ModeText(mode);
                }

                return ModeText(mode);
            }

            if (key == TypeKey && ExtendedAttributeValues.TryGetLong(properties, TypeKey, out long kind))
            {
                return TypeLetter((int)kind) + " " + TypeName((int)kind);
            }

            if (key == DeviceKey && ExtendedAttributeValues.TryGetLong(properties, DeviceKey, out long device))
            {
                return DeviceText((int)device);
            }

            return null;
        }

        /// <summary>
        /// Gives the letter ls -l shows for a file type.
        /// </summary>
        /// <param name="type">
        /// The four type bits (the mode shifted right 12).
        /// </param>
        /// <returns>
        /// The letter, or ? for a type 4.2BSD and 2.11BSD do not define.
        /// </returns>
        /// <remarks>
        /// The types are those of 4.2BSD and 2.11BSD sys/h/inode.h (IFCHR 0020000, IFDIR 0040000,
        /// IFBLK 0060000, IFREG 0100000, IFLNK 0120000, IFSOCK 0140000) and 2.11BSD sys/h/stat.h S_IFIFO
        /// 0010000 ("named pipe (fifo) - Not used by 2.11BSD"). The letters are those of ls.c in 4.2BSD
        /// and 2.11BSD (gstat: d, b, c, s, l, otherwise -) and p for a FIFO. Research V7 used 0030000 and
        /// 0070000 for multiplexed character and block files (V7 h/inode.h IFMPC, IFMPB); the inodes read
        /// here are in the 2.11BSD layout, where those values mean nothing, so they show ?. mknod's u
        /// ("unbuffered" character) makes the same inode type as c, so it has no letter of its own.
        /// </remarks>
        public static char TypeLetter(int type)
        {
            switch (type)
            {
                case 0x1: return 'p';
                case TypeCharacterDevice: return 'c';
                case TypeDirectory: return 'd';
                case TypeBlockDevice: return 'b';
                case 0x8: return '-';
                case TypeSymbolicLink: return 'l';
                case 0xC: return 's';
                default: return '?';
            }
        }

        private static string TypeName(int type)
        {
            switch (type)
            {
                case 0x1: return "named pipe (FIFO)";
                case TypeCharacterDevice: return "character device";
                case TypeDirectory: return "folder";
                case TypeBlockDevice: return "block device";
                case 0x8: return "file";
                case TypeSymbolicLink: return "symbolic link";
                case 0xC: return "socket";
                default: return "unknown type " + type.ToString(CultureInfo.InvariantCulture);
            }
        }

        /// <summary>
        /// Gives a device number as ls -l prints it: major, a comma, minor.
        /// </summary>
        /// <param name="device">
        /// The 16-bit device number.
        /// </param>
        /// <returns>
        /// For example "3, 2".
        /// </returns>
        /// <remarks>
        /// 4.2BSD and 2.11BSD sys/h/types.h: major(x) is x shifted right 8, AND 0377; minor(x) is x AND 0377.
        /// </remarks>
        public static string DeviceText(int device)
        {
            return ((device >> 8) & 0xFF).ToString(CultureInfo.InvariantCulture) + ", "
                + (device & 0xFF).ToString(CultureInfo.InvariantCulture);
        }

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

        /// <summary>
        /// Gives what the read-only Unix drivers can do with a file's properties.
        /// </summary>
        /// <returns>
        /// The capabilities: every key is read and none is written, and a backslash is a letter,
        /// since a Unix name may hold every character but <c>/</c> and the zero byte.
        /// </returns>
        public static FileSystemCapabilities Capabilities()
        {
            FileSystemCapabilities capabilities = ExtendedAttributeValues.ReadOnly(Keys, Descriptions);
            capabilities.BackslashInNames = true;
            return capabilities;
        }
    }
}
