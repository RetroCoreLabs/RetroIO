//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using RetroIO.Storage.Ndfs.Elements;

namespace RetroIO.Storage.Ndfs.Security
{
    /// <summary>
    /// Provides access control enforcement for NDFS files.
    /// Implements 3-tier permission system (OWN/FRIEND/PUBLIC) with friend resolution.
    /// </summary>
    public class AccessControl
    {
        /// <summary>
        /// Determines the access level a user has for a file.
        /// </summary>
        /// <param name="file">
        /// Object entry (file) to check
        /// </param>
        /// <param name="user">
        /// User requesting access
        /// </param>
        /// <param name="owner">
        /// Owner of the file
        /// </param>
        /// <returns>
        /// Access level (Own, Friend, or Public)
        /// </returns>
        public static FileAccessType GetAccessLevel(ObjectEntry file, UserEntry user, UserEntry owner)
        {
            if (file == null || user == null || owner == null)
                return FileAccessType.Public;

            // If user owns the file
            if (user.UserIndex == owner.UserIndex)
                return FileAccessType.Own;

            // Check if user is in owner's friend list
            if (owner.IsFriend(user.UserIndex))
                return FileAccessType.Friend;

            // Otherwise, public access
            return FileAccessType.Public;
        }

        /// <summary>
        /// The 5 rights bits one user has to a file, as SINTRAN's GFIAC (S3FS 057771B) works them out.
        /// </summary>
        /// <remarks>
        /// Owner: the owner group only. Friend (an in-use slot of the owner's 8 naming the user): the file's friend
        /// group AND the slot's rights (bits 12-8). Anyone else, SYSTEM included: public. Nothing falls back to public
        /// (lane 2 S3OW1, S3AC2, S3AC3, S3SY2; nd-lang docs/measurements/s3fs-vs-ndfs-c-2026-12-19.md row 76).
        /// </remarks>
        /// <param name="file">
        /// The file's object entry.
        /// </param>
        /// <param name="userIndex">
        /// The user's index in the file's directory.
        /// </param>
        /// <param name="owner">
        /// The owner's user entry, or null when it is not found.
        /// </param>
        /// <param name="isOwner">
        /// Whether the user is the owner; null means "userIndex equals the file's owner index" (same directory).
        /// </param>
        /// <param name="mayBeFriend">
        /// False when the user is not found in the file's directory: public only.
        /// </param>
        /// <returns>
        /// The rights: read 1, write 2, append 4, common 8, directory/delete 16.
        /// </returns>
        public static byte FileRights(ObjectEntry file, int userIndex, UserEntry? owner, bool? isOwner = null, bool mayBeFriend = true)
        {
            bool own = isOwner ?? userIndex == file.UserIndex;
            if (own)
                return (byte)(file.AccessBits & 0x1F);
            if (mayBeFriend && owner != null)
            {
                UserFriend? slot = owner.GetFriend(userIndex);
                if (slot != null)
                    return (byte)(((file.AccessBits >> 5) & 0x1F) & (uint)((slot.Bits >> 8) & 0x1F));
            }

            return (byte)((file.AccessBits >> 10) & 0x1F);
        }

        /// <summary>
        /// Checks if user can perform specific operation on file.
        /// </summary>
        /// <param name="file">
        /// Object entry to check
        /// </param>
        /// <param name="user">
        /// User requesting access
        /// </param>
        /// <param name="owner">
        /// Owner of the file
        /// </param>
        /// <param name="operation">
        /// Operation to perform
        /// </param>
        /// <returns>
        /// True if user has permission
        /// </returns>
        public static bool CanPerformOperation(ObjectEntry file, UserEntry user, UserEntry owner, FileOperationType operation)
        {
            if (file == null || user == null || owner == null)
                return false;

            var accessLevel = GetAccessLevel(file, user, owner);
            var permissions = new AccessPermissions((ushort)file.AccessBits);

            return operation switch
            {
                FileOperationType.Read => permissions.CanRead(accessLevel),
                FileOperationType.Write => permissions.CanWrite(accessLevel),
                FileOperationType.Append => permissions.CanAppend(accessLevel),
                FileOperationType.Delete => permissions.CanDelete(accessLevel),
                FileOperationType.Execute => permissions.CanExecute(accessLevel),
                FileOperationType.List => permissions.CanList(accessLevel),
                _ => false
            };
        }

        /// <summary>
        /// Checks if user is in owner's friend list and gets their permissions.
        /// </summary>
        /// <param name="user">
        /// User to check
        /// </param>
        /// <param name="owner">
        /// Owner whose friend list to check
        /// </param>
        /// <returns>
        /// UserFriend entry if found, null otherwise
        /// </returns>
        public static UserFriend? GetFriendPermissions(UserEntry user, UserEntry owner)
        {
            if (user == null || owner == null)
                return null;

            return owner.GetFriend(user.UserIndex);
        }

        /// <summary>
        /// Validates friend-specific permissions for an operation.
        /// Used when friend has custom permissions that differ from file's Friend tier.
        /// </summary>
        /// <param name="friend">
        /// Friend entry with custom permissions
        /// </param>
        /// <param name="operation">
        /// Operation to check
        /// </param>
        /// <returns>
        /// True if friend has specific permission
        /// </returns>
        public static bool HasFriendPermission(UserFriend friend, FileOperationType operation)
        {
            if (friend == null || !friend.EntryUsed)
                return false;

            return operation switch
            {
                FileOperationType.Read => friend.ReadAccess,
                FileOperationType.Write => friend.WriteAccess,
                FileOperationType.Append => friend.AppendAccess,
                FileOperationType.Delete => friend.WriteAccess, // Delete requires write
                FileOperationType.Execute => friend.CommonAccess,
                FileOperationType.List => friend.DirectoryAccess,
                _ => false
            };
        }

        /// <summary>
        /// Checks one operation against the rights SINTRAN's GFIAC gives (<see cref="FileRights"/>): the owner group
        /// for the owner, the file's friend group AND the friend slot for a friend, public for anyone else.
        /// </summary>
        /// <param name="file">
        /// File to access
        /// </param>
        /// <param name="user">
        /// User requesting access
        /// </param>
        /// <param name="owner">
        /// File owner
        /// </param>
        /// <param name="operation">
        /// Operation to perform
        /// </param>
        /// <returns>
        /// True if access is granted
        /// </returns>
        public static bool CheckAccess(ObjectEntry file, UserEntry user, UserEntry owner, FileOperationType operation)
        {
            if (file == null || user == null || owner == null)
                return false;

            // The rights GFIAC gives (FileRights). Until 2026-12-20 the owner always got full access here and a friend
            // slot replaced the file's friend group; lane 2 S3OW1 (owner group only) and S3AC2 (friend group AND the
            // slot) measured otherwise.
            int bit = operation switch
            {
                FileOperationType.Read => 0,
                FileOperationType.Write => 1,
                FileOperationType.Append => 2,
                FileOperationType.Execute => 3,
                FileOperationType.Delete => 4,
                FileOperationType.List => 0,
                _ => -1
            };
            if (bit < 0)
                return false;
            return ((FileRights(file, user.UserIndex, owner) >> bit) & 1) == 1;
        }

        /// <summary>
        /// Creates default file permissions.
        /// Default: 0x4FF (own RWACD, friend RWA, public R)
        /// </summary>
        public static AccessPermissions CreateDefaultPermissions()
        {
            return AccessPermissions.Default();
        }

        /// <summary>
        /// Creates permissions allowing full access to owner only.
        /// </summary>
        public static AccessPermissions CreateOwnerOnlyPermissions()
        {
            // Owner: Full (0x1F = RWACD), Friend: None (0x00), Public: None (0x00)
            return new AccessPermissions(0x1F, 0x00, 0x00);
        }

        /// <summary>
        /// Creates permissions allowing read-only access to everyone.
        /// </summary>
        public static AccessPermissions CreateReadOnlyPermissions()
        {
            // Owner: Full (0x1F = RWACD), Friend: Read (0x01 = R), Public: Read (0x01 = R).
            // Under the older six-bit layout read was bit 1, so this used 0x02, which is W under 5/5/5.
            return new AccessPermissions(0x1F, 0x01, 0x01);
        }

        /// <summary>
        /// Gets human-readable access summary for a user on a file.
        /// </summary>
        public static string GetAccessSummary(ObjectEntry file, UserEntry user, UserEntry owner)
        {
            if (file == null || user == null || owner == null)
                return "No access";

            var accessLevel = GetAccessLevel(file, user, owner);
            var permissions = new AccessPermissions((ushort)file.AccessBits);

            var levelName = accessLevel switch
            {
                FileAccessType.Own => "Owner",
                FileAccessType.Friend => "Friend",
                FileAccessType.Public => "Public",
                _ => "Unknown"
            };

            return $"{levelName}: {permissions.GetPermissionString(accessLevel)}";
        }
    }
}
