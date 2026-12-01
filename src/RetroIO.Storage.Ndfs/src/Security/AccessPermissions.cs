//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

namespace RetroIO.Storage.Ndfs.Security
{
    /// <summary>
    /// Represents parsed access permissions from NDFS AccessBits (object entry bytes 26-27).
    /// AccessBits structure (15 bits used, three tiers of 5 bits):
    /// - Bits 14-10: Public access permissions (5 bits)
    /// - Bits 9-5: Friend access permissions (5 bits)
    /// - Bits 4-0: Own access permissions (5 bits)
    /// - Bit 15: not used
    ///
    /// Permission bits (per tier), the letters of @SET-FILE-ACCESS (ND-60.128.5):
    /// - Bit 4: D, directory (create, delete, change access, new version)
    /// - Bit 3: C, common (open by more than one user at once)
    /// - Bit 2: A, append
    /// - Bit 1: W, write
    /// - Bit 0: R, read
    /// </summary>
    /// <remarks>
    /// <para>
    /// The 5/5/5 split is settled in NDInsight (SINTRAN/Filesystem/on-disk-format/object-entry.md,
    /// section 4.2) from ND's own worked example in ND-30.003.007 (System Supervisor): the access word
    /// <c>002377</c> octal (0x04FF) of a :SYMB file decodes as own RWACD, friend RWA, public R, which are
    /// ND's stated system defaults. <see cref="SintranAccessForm"/> and <c>RetroIO.Storage.Core.FileRights</c>
    /// use the same layout. The letter-to-bit order within a tier is inferred from the NDFS reader,
    /// which round-trips real access words; the manual gives the letters but not the bit positions.
    /// </para>
    /// <para>
    /// Until December 2026 this class read the word as public bits 14-9, friend bits 8-3 (six bits each)
    /// and own bits 4-0, with the letters delete/list/execute/append/write/read. That layout overlapped
    /// the own and friend tiers and gave wrong answers for any word with friend or public bits set.
    /// </para>
    /// </remarks>
    public class AccessPermissions
    {
        /// <summary>
        /// Raw 15-bit access bits value.
        /// </summary>
        public ushort AccessBits { get; set; }

        /// <summary>
        /// Owner permissions (bits 4-0).
        /// </summary>
        public byte OwnPermissions { get; private set; }

        /// <summary>
        /// Friend permissions (bits 9-5).
        /// </summary>
        public byte FriendPermissions { get; private set; }

        /// <summary>
        /// Public permissions (bits 14-10).
        /// </summary>
        public byte PublicPermissions { get; private set; }

        /// <summary>
        /// Creates empty permissions (no access).
        /// </summary>
        public AccessPermissions()
        {
            AccessBits = 0;
            ParseBits();
        }

        /// <summary>
        /// Creates permissions from raw AccessBits value.
        /// </summary>
        /// <param name="accessBits">
        /// 15-bit access bits
        /// </param>
        public AccessPermissions(ushort accessBits)
        {
            AccessBits = accessBits;
            ParseBits();
        }

        /// <summary>
        /// Creates permissions with explicit values for each tier.
        /// </summary>
        /// <param name="ownPerms">
        /// Owner permissions (5 bits)
        /// </param>
        /// <param name="friendPerms">
        /// Friend permissions (5 bits)
        /// </param>
        /// <param name="publicPerms">
        /// Public permissions (5 bits)
        /// </param>
        public AccessPermissions(byte ownPerms, byte friendPerms, byte publicPerms)
        {
            OwnPermissions = (byte)(ownPerms & 0x1F);
            FriendPermissions = (byte)(friendPerms & 0x1F);
            PublicPermissions = (byte)(publicPerms & 0x1F);
            BuildBits();
        }

        /// <summary>
        /// Parses AccessBits into separate permission levels.
        /// Format: -PPPPPFFFFFOOOOO (bit 15 unused, P=Public, F=Friend, O=Own)
        /// </summary>
        private void ParseBits()
        {
            // Bits 14-10: Public (5 bits)
            PublicPermissions = (byte)((AccessBits >> SintranAccessForm.PublicShift) & 0x1F);

            // Bits 9-5: Friend (5 bits)
            FriendPermissions = (byte)((AccessBits >> SintranAccessForm.FriendShift) & 0x1F);

            // Bits 4-0: Own (5 bits)
            OwnPermissions = (byte)((AccessBits >> SintranAccessForm.OwnShift) & 0x1F);
        }

        /// <summary>
        /// Builds AccessBits from separate permission levels.
        /// </summary>
        private void BuildBits()
        {
            AccessBits = 0;
            AccessBits |= (ushort)((PublicPermissions & 0x1F) << SintranAccessForm.PublicShift);
            AccessBits |= (ushort)((FriendPermissions & 0x1F) << SintranAccessForm.FriendShift);
            AccessBits |= (ushort)((OwnPermissions & 0x1F) << SintranAccessForm.OwnShift);
        }

        /// <summary>
        /// Checks if specified permission bit is set for given access level.
        /// </summary>
        /// <param name="accessType">
        /// Access level (Own/Friend/Public)
        /// </param>
        /// <param name="permissionBit">
        /// Permission bit to check (0-4: R, W, A, C, D)
        /// </param>
        /// <returns>
        /// True if permission is granted
        /// </returns>
        public bool HasPermission(FileAccessType accessType, int permissionBit)
        {
            byte perms = accessType switch
            {
                FileAccessType.Own => OwnPermissions,
                FileAccessType.Friend => FriendPermissions,
                FileAccessType.Public => PublicPermissions,
                _ => 0
            };

            return (perms & (1 << permissionBit)) != 0;
        }

        /// <summary>
        /// Checks Read permission (R, bit 0).
        /// </summary>
        public bool CanRead(FileAccessType accessType) => HasPermission(accessType, 0);

        /// <summary>
        /// Checks Write permission (W, bit 1).
        /// </summary>
        public bool CanWrite(FileAccessType accessType) => HasPermission(accessType, 1);

        /// <summary>
        /// Checks Append permission (A, bit 2).
        /// </summary>
        public bool CanAppend(FileAccessType accessType) => HasPermission(accessType, 2);

        /// <summary>
        /// Checks Common permission (C, bit 3). SINTRAN has no execute right; this name is kept from
        /// the older layout, where the same letter was called execute/common.
        /// </summary>
        public bool CanExecute(FileAccessType accessType) => HasPermission(accessType, 3);

        /// <summary>
        /// Checks Delete permission: the directory right (D, bit 4), which covers create, delete,
        /// change access and new version (@SET-FILE-ACCESS rule 2, ND-60.128.5).
        /// </summary>
        public bool CanDelete(FileAccessType accessType) => HasPermission(accessType, 4);

        /// <summary>
        /// Checks the directory right (D, bit 4). SINTRAN's access word has no list right; the older
        /// layout read a list bit at bit 0, which is the read right. Mapping list to D is an inference
        /// from the letter's name ("directory"), not measured on SINTRAN.
        /// </summary>
        public bool CanList(FileAccessType accessType) => HasPermission(accessType, 4);

        /// <summary>
        /// Sets permission bit for specific access level.
        /// </summary>
        public void SetPermission(FileAccessType accessType, int permissionBit, bool value)
        {
            byte mask = (byte)(1 << permissionBit);

            switch (accessType)
            {
                case FileAccessType.Own:
                    if (value)
                        OwnPermissions |= mask;
                    else
                        OwnPermissions &= (byte)~mask;
                    break;

                case FileAccessType.Friend:
                    if (value)
                        FriendPermissions |= mask;
                    else
                        FriendPermissions &= (byte)~mask;
                    break;

                case FileAccessType.Public:
                    if (value)
                        PublicPermissions |= mask;
                    else
                        PublicPermissions &= (byte)~mask;
                    break;
            }

            BuildBits();
        }

        /// <summary>
        /// Gets permission string for specific access type.
        /// Format: "RWACD" (Read, Write, Append, Common, Directory), a hyphen for each right not given.
        /// </summary>
        public string GetPermissionString(FileAccessType accessType)
        {
            return $"{(HasPermission(accessType, 0) ? 'R' : '-')}" +
                   $"{(HasPermission(accessType, 1) ? 'W' : '-')}" +
                   $"{(HasPermission(accessType, 2) ? 'A' : '-')}" +
                   $"{(HasPermission(accessType, 3) ? 'C' : '-')}" +
                   $"{(HasPermission(accessType, 4) ? 'D' : '-')}";
        }

        /// <summary>
        /// Gets full permission string showing all three tiers.
        /// Format: "Own:RWACD Friend:RWACD Public:RWACD". The .xat key <c>ndfs.access_string</c> uses
        /// SINTRAN's own form instead (<see cref="SintranAccessForm.FormatAccessTriple"/>).
        /// </summary>
        public override string ToString()
        {
            return $"Own:{GetPermissionString(FileAccessType.Own)} " +
                   $"Friend:{GetPermissionString(FileAccessType.Friend)} " +
                   $"Public:{GetPermissionString(FileAccessType.Public)}";
        }

        /// <summary>
        /// Creates default permissions (0x4FF = 002377 octal - own RWACD, friend RWA, public R, the
        /// SINTRAN system default and ND's worked example in ND-30.003.007).
        /// </summary>
        public static AccessPermissions Default()
        {
            return new AccessPermissions(0x4FF);
        }
    }
}
