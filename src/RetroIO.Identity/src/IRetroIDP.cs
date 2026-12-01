//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Threading;
using System.Threading.Tasks;

namespace RetroIO.Identity
{
    /// <summary>
    /// RetroIDP - GUID-based Identity Provider
    /// Manages users, groups, and external identity mappings
    /// </summary>
    public interface IRetroIDP
    {
        // ====================================================================
        // USER MANAGEMENT
        // ====================================================================

        /// <summary>
        /// Create new user with GUID identity
        /// </summary>
        ValueTask<Guid> CreateUserAsync(RetroUser user, CancellationToken ct = default);

        /// <summary>
        /// Get user by GUID
        /// </summary>
        ValueTask<RetroUser?> GetUserAsync(Guid userId, CancellationToken ct = default);

        /// <summary>
        /// Get user by username
        /// </summary>
        ValueTask<RetroUser?> GetUserByUsernameAsync(string username, CancellationToken ct = default);

        /// <summary>
        /// Get user by external identity (OAuth, LDAP, etc.)
        /// </summary>
        ValueTask<RetroUser?> GetUserByExternalIdentityAsync(
            string provider, string externalUserId, CancellationToken ct = default);

        /// <summary>
        /// Update user
        /// </summary>
        ValueTask<bool> UpdateUserAsync(RetroUser user, CancellationToken ct = default);

        /// <summary>
        /// Delete user
        /// </summary>
        ValueTask<bool> DeleteUserAsync(Guid userId, CancellationToken ct = default);

        /// <summary>
        /// List all users
        /// </summary>
        ValueTask<RetroUser[]> ListUsersAsync(CancellationToken ct = default);

        // ====================================================================
        // FRIENDS
        // ====================================================================

        /// <summary>
        /// Adds a friend to a user's friend list, or changes the mask of one already there.
        /// </summary>
        /// <param name="ownerId">
        /// The user whose friend list is changed.
        /// </param>
        /// <param name="friendId">
        /// The user to make a friend. Must be a user, not a group, and not the owner.
        /// </param>
        /// <param name="mask">
        /// The friend's own mask (read 1, write 2, append 4, common 8, directory 16).
        /// </param>
        /// <param name="ct">
        /// A token that cancels the wait.
        /// </param>
        /// <returns>
        /// True when stored. False when either user does not exist, the two are the same user, or the
        /// owner already has the most friends allowed (eight).
        /// </returns>
        ValueTask<bool> SetFriendAsync(Guid ownerId, Guid friendId, byte mask, CancellationToken ct = default);

        /// <summary>
        /// Adds a group to a user's friend list, or changes the mask of one already there. Every member
        /// of the group is then a friend of the owner. The group takes one of the eight places.
        /// </summary>
        /// <param name="ownerId">
        /// The user whose friend list is changed.
        /// </param>
        /// <param name="groupId">
        /// The group to make a friend.
        /// </param>
        /// <param name="mask">
        /// The group's mask (read 1, write 2, append 4, common 8, directory 16).
        /// </param>
        /// <param name="ct">
        /// A token that cancels the wait.
        /// </param>
        /// <returns>
        /// True when stored. False when the owner or the group does not exist, or the owner already
        /// has the most friends allowed (eight).
        /// </returns>
        ValueTask<bool> SetGroupFriendAsync(Guid ownerId, Guid groupId, byte mask, CancellationToken ct = default);

        /// <summary>
        /// Takes a friend off a user's friend list.
        /// </summary>
        /// <param name="ownerId">
        /// The user whose friend list is changed.
        /// </param>
        /// <param name="friendId">
        /// The friend to remove: a user id, or a group id for a group friend.
        /// </param>
        /// <param name="ct">
        /// A token that cancels the wait.
        /// </param>
        /// <returns>
        /// True when the friend was on the list and is now gone.
        /// </returns>
        ValueTask<bool> RemoveFriendAsync(Guid ownerId, Guid friendId, CancellationToken ct = default);

        /// <summary>
        /// Reads a user's friend list.
        /// </summary>
        /// <param name="ownerId">
        /// The user whose friends are wanted.
        /// </param>
        /// <param name="ct">
        /// A token that cancels the wait.
        /// </param>
        /// <returns>
        /// A copy of the list; empty when the user has none or does not exist.
        /// </returns>
        ValueTask<RetroFriend[]> GetFriendsAsync(Guid ownerId, CancellationToken ct = default);

        /// <summary>
        /// A number that goes up every time a user, a group, a group membership or a friend list is
        /// added, changed, removed or loaded. A reader that keeps its own copy of the friend lists compares it to know when the
        /// copy is old, so it does not have to ask the store on every rights check.
        /// </summary>
        long UsersVersion { get; }

        // ====================================================================
        // PASSWORD MANAGEMENT
        // ====================================================================

        /// <summary>
        /// Set user password (Argon2id hash)
        /// </summary>
        ValueTask<bool> SetPasswordAsync(Guid userId, string password, CancellationToken ct = default);

        /// <summary>
        /// Verify password
        /// </summary>
        ValueTask<bool> VerifyPasswordAsync(Guid userId, string password, CancellationToken ct = default);

        /// <summary>
        /// Verify password by username
        /// </summary>
        ValueTask<bool> VerifyPasswordAsync(string username, string password, CancellationToken ct = default);

        /// <summary>
        /// Sets or clears the user's TNFS password (<see cref="RetroUser.TnfsPasswordHash"/>), kept apart
        /// from the main password because TNFS sends it as plain text.
        /// </summary>
        /// <remarks>
        /// A store that does not keep TNFS passwords throws, so a missing store is seen at once and a
        /// TNFS login is never quietly checked some other way.
        /// </remarks>
        /// <param name="userId">
        /// The identifier of the user.
        /// </param>
        /// <param name="password">
        /// The new TNFS password, or null to clear it. A user with none cannot log in over TNFS by name.
        /// </param>
        /// <param name="ct">
        /// A token that cancels waiting for the store.
        /// </param>
        /// <returns>
        /// True when the user exists and the change was made. False when no user has that identifier.
        /// </returns>
        ValueTask<bool> SetTnfsPasswordAsync(Guid userId, string? password, CancellationToken ct = default) =>
            throw new NotSupportedException("This user store does not keep TNFS passwords.");

        /// <summary>
        /// Checks a password against the user's TNFS password only. The main password is never tried.
        /// </summary>
        /// <param name="userId">
        /// The identifier of the user.
        /// </param>
        /// <param name="password">
        /// The password the TNFS client sent.
        /// </param>
        /// <param name="ct">
        /// A token that cancels waiting for the store.
        /// </param>
        /// <returns>
        /// True when the user has a TNFS password and it matches. False otherwise.
        /// </returns>
        ValueTask<bool> VerifyTnfsPasswordAsync(Guid userId, string password, CancellationToken ct = default) =>
            throw new NotSupportedException("This user store does not keep TNFS passwords.");

        // ====================================================================
        // GROUP MANAGEMENT
        // ====================================================================

        /// <summary>
        /// Create new group
        /// </summary>
        ValueTask<Guid> CreateGroupAsync(RetroGroup group, CancellationToken ct = default);

        /// <summary>
        /// Get group by GUID
        /// </summary>
        ValueTask<RetroGroup?> GetGroupAsync(Guid groupId, CancellationToken ct = default);

        /// <summary>
        /// Get group by name
        /// </summary>
        ValueTask<RetroGroup?> GetGroupByNameAsync(string groupName, CancellationToken ct = default);

        /// <summary>
        /// Update group
        /// </summary>
        ValueTask<bool> UpdateGroupAsync(RetroGroup group, CancellationToken ct = default);

        /// <summary>
        /// Delete group
        /// </summary>
        ValueTask<bool> DeleteGroupAsync(Guid groupId, CancellationToken ct = default);

        /// <summary>
        /// List all groups
        /// </summary>
        ValueTask<RetroGroup[]> ListGroupsAsync(CancellationToken ct = default);

        // ====================================================================
        // GROUP MEMBERSHIP
        // ====================================================================

        /// <summary>
        /// Add user to group
        /// </summary>
        ValueTask<bool> AddUserToGroupAsync(Guid userId, Guid groupId, CancellationToken ct = default);

        /// <summary>
        /// Remove user from group
        /// </summary>
        ValueTask<bool> RemoveUserFromGroupAsync(Guid userId, Guid groupId, CancellationToken ct = default);

        /// <summary>
        /// Get all groups for user
        /// </summary>
        ValueTask<RetroGroup[]> GetUserGroupsAsync(Guid userId, CancellationToken ct = default);

        /// <summary>
        /// Get all members of group
        /// </summary>
        ValueTask<RetroUser[]> GetGroupMembersAsync(Guid groupId, CancellationToken ct = default);

        /// <summary>
        /// Check if user is member of group
        /// </summary>
        ValueTask<bool> IsUserInGroupAsync(Guid userId, Guid groupId, CancellationToken ct = default);

        // ====================================================================
        // EXTERNAL IDENTITY MAPPING
        // ====================================================================

        /// <summary>
        /// Link external identity to internal user
        /// </summary>
        ValueTask<bool> LinkExternalIdentityAsync(
            Guid userId, ExternalIdentity externalIdentity, CancellationToken ct = default);

        /// <summary>
        /// Unlink external identity from user
        /// </summary>
        ValueTask<bool> UnlinkExternalIdentityAsync(
            Guid userId, string provider, string externalUserId, CancellationToken ct = default);

        /// <summary>
        /// Get all external identities for user
        /// </summary>
        ValueTask<ExternalIdentity[]> GetExternalIdentitiesAsync(
            Guid userId, CancellationToken ct = default);

        // ====================================================================
        // AUTHENTICATION
        // ====================================================================

        /// <summary>
        /// Authenticate user with username/password
        /// </summary>
        ValueTask<RetroUser?> AuthenticateAsync(
            string username, string password, CancellationToken ct = default);

        /// <summary>
        /// Authenticate via external identity (auto-provision if needed)
        /// </summary>
        ValueTask<RetroUser?> AuthenticateViaExternalIdentityAsync(
            string provider, string externalUserId, string externalUsername,
            bool autoProvision = true, CancellationToken ct = default);

        // ====================================================================
        // PERSISTENCE
        // ====================================================================

        /// <summary>
        /// Save all state to disk
        /// </summary>
        ValueTask SaveAsync(CancellationToken ct = default);

        /// <summary>
        /// Load all state from disk
        /// </summary>
        ValueTask LoadAsync(CancellationToken ct = default);
    }
}
