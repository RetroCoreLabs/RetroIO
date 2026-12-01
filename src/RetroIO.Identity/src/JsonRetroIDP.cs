//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace RetroIO.Identity
{
    /// <summary>
    /// JSON-based RetroIDP implementation
    /// Stores users and groups in JSON files on disk
    /// </summary>
    public sealed class JsonRetroIDP : IRetroIDP, IDisposable
    {
        private readonly string _usersFilePath;
        private readonly string _groupsFilePath;
        private readonly SemaphoreSlim _lock = new(1, 1);
        private long _usersVersion;

        /// <inheritdoc/>
        public long UsersVersion => Interlocked.Read(ref _usersVersion);

        private Dictionary<Guid, RetroUser> _users = new();
        private Dictionary<Guid, RetroGroup> _groups = new();
        private Dictionary<string, Guid> _usernameIndex = new();
        private Dictionary<string, Guid> _externalIdentityIndex = new(); // "provider:externalUserId" -> userId

        /// <summary>
        /// Creates a provider that keeps users and groups in two JSON files.
        /// </summary>
        /// <remarks>
        /// The files are not read until LoadAsync is called.
        /// </remarks>
        /// <param name="usersFilePath">
        /// Path of the users JSON file.
        /// </param>
        /// <param name="groupsFilePath">
        /// Path of the groups JSON file.
        /// </param>
        /// <exception cref="System.ArgumentNullException">
        /// Thrown when <paramref name="usersFilePath"/> or <paramref name="groupsFilePath"/> is null.
        /// </exception>
        public JsonRetroIDP(string usersFilePath, string groupsFilePath)
        {
            _usersFilePath = usersFilePath ?? throw new ArgumentNullException(nameof(usersFilePath));
            _groupsFilePath = groupsFilePath ?? throw new ArgumentNullException(nameof(groupsFilePath));
        }

        // ====================================================================
        // USER MANAGEMENT
        // ====================================================================

        /// <summary>
        /// Adds a user and returns its identifier.
        /// </summary>
        /// <remarks>
        /// A new GUID is assigned when the user has an empty identifier. The user is held in memory until SaveAsync is called.
        /// </remarks>
        /// <param name="user">
        /// The user to add.
        /// </param>
        /// <param name="ct">
        /// A token that cancels waiting for the internal lock.
        /// </param>
        /// <returns>
        /// The identifier of the added user.
        /// </returns>
        /// <exception cref="System.ArgumentNullException">
        /// Thrown when <paramref name="user"/> is null.
        /// </exception>
        /// <exception cref="System.InvalidOperationException">
        /// Thrown when the username already exists. The comparison ignores case.
        /// </exception>
        public async ValueTask<Guid> CreateUserAsync(RetroUser user, CancellationToken ct = default)
        {
            if (user == null) throw new ArgumentNullException(nameof(user));

            await _lock.WaitAsync(ct);
            try
            {
                // Generate GUID if not provided
                if (user.UserId == Guid.Empty)
                {
                    user.UserId = Guid.NewGuid();
                }

                // Check for duplicate username
                if (_usernameIndex.ContainsKey(user.Username.ToLowerInvariant()))
                {
                    throw new InvalidOperationException($"Username '{user.Username}' already exists");
                }

                // Add user
                _users[user.UserId] = user;
                _usernameIndex[user.Username.ToLowerInvariant()] = user.UserId;

                // Index external identities
                IndexExternalIdentities(user);

                return user.UserId;
            }
            finally
            {
                Interlocked.Increment(ref _usersVersion);
                _lock.Release();
            }
        }

        /// <summary>
        /// Looks up a user by identifier.
        /// </summary>
        /// <param name="userId">
        /// The identifier of the user.
        /// </param>
        /// <param name="ct">
        /// A token that cancels waiting for the internal lock.
        /// </param>
        /// <returns>
        /// The stored user object, or <c>null</c> when no user has that identifier.
        /// </returns>
        public async ValueTask<RetroUser?> GetUserAsync(Guid userId, CancellationToken ct = default)
        {
            await _lock.WaitAsync(ct);
            try
            {
                return _users.TryGetValue(userId, out RetroUser? user) ? user : null;
            }
            finally
            {
                _lock.Release();
            }
        }

        /// <summary>
        /// Looks up a user by username. The comparison ignores case.
        /// </summary>
        /// <param name="username">
        /// The username to look up.
        /// </param>
        /// <param name="ct">
        /// A token that cancels waiting for the internal lock.
        /// </param>
        /// <returns>
        /// The stored user object, or <c>null</c> when <paramref name="username"/> is null, empty or
        /// only white space, or no user has that username.
        /// </returns>
        public async ValueTask<RetroUser?> GetUserByUsernameAsync(string username, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(username)) return null;

            await _lock.WaitAsync(ct);
            try
            {
                if (_usernameIndex.TryGetValue(username.ToLowerInvariant(), out Guid userId))
                {
                    return _users.TryGetValue(userId, out RetroUser? user) ? user : null;
                }
                return null;
            }
            finally
            {
                _lock.Release();
            }
        }

        /// <summary>
        /// Looks up the user linked to an external identity.
        /// </summary>
        /// <remarks>
        /// The lookup key is the provider and the external user identifier joined with a colon. The
        /// match is exact, so case matters.
        /// </remarks>
        /// <param name="provider">
        /// The name of the external identity provider.
        /// </param>
        /// <param name="externalUserId">
        /// The identifier of the user at the provider.
        /// </param>
        /// <param name="ct">
        /// A token that cancels waiting for the internal lock.
        /// </param>
        /// <returns>
        /// The stored user object, or <c>null</c> when either argument is null, empty or only white
        /// space, or no user is linked to that identity.
        /// </returns>
        public async ValueTask<RetroUser?> GetUserByExternalIdentityAsync(
            string provider, string externalUserId, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(provider) || string.IsNullOrWhiteSpace(externalUserId))
                return null;

            await _lock.WaitAsync(ct);
            try
            {
                string key = $"{provider}:{externalUserId}";
                if (_externalIdentityIndex.TryGetValue(key, out Guid userId))
                {
                    return _users.TryGetValue(userId, out RetroUser? user) ? user : null;
                }
                return null;
            }
            finally
            {
                _lock.Release();
            }
        }

        /// <summary>
        /// Replaces the stored user that has the same identifier.
        /// </summary>
        /// <remarks>
        /// The username and external identity indexes are rebuilt for the user.
        /// </remarks>
        /// <param name="user">
        /// The new user data.
        /// </param>
        /// <param name="ct">
        /// A token that cancels waiting for the internal lock.
        /// </param>
        /// <returns>
        /// True when the user existed and was replaced. False when no user has that identifier.
        /// </returns>
        /// <exception cref="System.ArgumentNullException">
        /// Thrown when <paramref name="user"/> is null.
        /// </exception>
        /// <exception cref="System.InvalidOperationException">
        /// Thrown when another user already has the username. The comparison ignores case.
        /// </exception>
        public async ValueTask<bool> UpdateUserAsync(RetroUser user, CancellationToken ct = default)
        {
            if (user == null) throw new ArgumentNullException(nameof(user));

            await _lock.WaitAsync(ct);
            try
            {
                if (!_users.ContainsKey(user.UserId))
                    return false;

                // Update the username index if the username changed. GetUserAsync hands out the stored
                // object itself, so a caller that changed Username on it leaves the stored name already
                // changed: the old name is found in the index by the user's id, not by the stored name.
                RetroUser existingUser = _users[user.UserId];
                string newKey = user.Username.ToLowerInvariant();
                if (_usernameIndex.TryGetValue(newKey, out Guid holder) && holder != user.UserId)
                {
                    throw new InvalidOperationException($"Username '{user.Username}' already exists");
                }

                List<string> oldKeys = new List<string>();
                using (Dictionary<string, Guid>.Enumerator e = _usernameIndex.GetEnumerator())
                {
                    while (e.MoveNext())
                    {
                        if (e.Current.Value == user.UserId && e.Current.Key != newKey)
                        {
                            oldKeys.Add(e.Current.Key);
                        }
                    }
                }

                for (int i = 0; i < oldKeys.Count; i++)
                {
                    _usernameIndex.Remove(oldKeys[i]);
                }

                _usernameIndex[newKey] = user.UserId;

                // Re-index external identities
                RemoveExternalIdentityIndexes(existingUser);
                IndexExternalIdentities(user);

                _users[user.UserId] = user;
                return true;
            }
            finally
            {
                Interlocked.Increment(ref _usersVersion);
                _lock.Release();
            }
        }

        /// <summary>
        /// Removes a user, its username and external identity index entries, and its entries in all group member lists.
        /// </summary>
        /// <param name="userId">
        /// The identifier of the user to remove.
        /// </param>
        /// <param name="ct">
        /// A token that cancels waiting for the internal lock.
        /// </param>
        /// <returns>
        /// True when the user existed and was removed. False otherwise.
        /// </returns>
        public async ValueTask<bool> DeleteUserAsync(Guid userId, CancellationToken ct = default)
        {
            await _lock.WaitAsync(ct);
            try
            {
                if (!_users.TryGetValue(userId, out RetroUser? user))
                    return false;

                _users.Remove(userId);
                _usernameIndex.Remove(user.Username.ToLowerInvariant());
                RemoveExternalIdentityIndexes(user);

                // Remove from all groups
                foreach (RetroGroup group in _groups.Values)
                {
                    group.Members.Remove(userId);
                }

                // Remove from every other user's friend list, so a deleted user is nobody's friend.
                foreach (RetroUser other in _users.Values)
                {
                    List<RetroFriend> friends = other.Friends;
                    for (int i = friends.Count - 1; i >= 0; i--)
                    {
                        if (friends[i].UserId == userId)
                        {
                            friends.RemoveAt(i);
                        }
                    }
                }

                return true;
            }
            finally
            {
                Interlocked.Increment(ref _usersVersion);
                _lock.Release();
            }
        }

        /// <inheritdoc/>
        public async ValueTask<bool> SetFriendAsync(Guid ownerId, Guid friendId, byte mask, CancellationToken ct = default)
        {
            await _lock.WaitAsync(ct);
            try
            {
                if (ownerId == friendId
                    || !_users.TryGetValue(ownerId, out RetroUser? owner)
                    || !_users.ContainsKey(friendId))
                {
                    return false;
                }

                // Only the five rights bits mean anything; keep the rest clear.
                byte cleanMask = (byte)(mask & 0x1F);
                List<RetroFriend> friends = owner.Friends;
                for (int i = 0; i < friends.Count; i++)
                {
                    if (!friends[i].IsGroup && friends[i].UserId == friendId)
                    {
                        friends[i].Mask = cleanMask;
                        return true;
                    }
                }

                if (friends.Count >= RetroFriend.MaxFriendsPerUser)
                {
                    return false;
                }

                friends.Add(new RetroFriend { UserId = friendId, Mask = cleanMask });
                return true;
            }
            finally
            {
                Interlocked.Increment(ref _usersVersion);
                _lock.Release();
            }
        }

        /// <inheritdoc/>
        public async ValueTask<bool> SetGroupFriendAsync(Guid ownerId, Guid groupId, byte mask, CancellationToken ct = default)
        {
            await _lock.WaitAsync(ct);
            try
            {
                if (!_users.TryGetValue(ownerId, out RetroUser? owner) || !_groups.ContainsKey(groupId))
                {
                    return false;
                }

                // Only the five rights bits mean anything; keep the rest clear.
                byte cleanMask = (byte)(mask & 0x1F);
                List<RetroFriend> friends = owner.Friends;
                for (int i = 0; i < friends.Count; i++)
                {
                    if (friends[i].IsGroup && friends[i].GroupId == groupId)
                    {
                        friends[i].Mask = cleanMask;
                        return true;
                    }
                }

                // A group takes one of the eight places, the same as a user.
                if (friends.Count >= RetroFriend.MaxFriendsPerUser)
                {
                    return false;
                }

                friends.Add(new RetroFriend { GroupId = groupId, Mask = cleanMask });
                return true;
            }
            finally
            {
                Interlocked.Increment(ref _usersVersion);
                _lock.Release();
            }
        }

        /// <inheritdoc/>
        public async ValueTask<bool> RemoveFriendAsync(Guid ownerId, Guid friendId, CancellationToken ct = default)
        {
            await _lock.WaitAsync(ct);
            try
            {
                if (!_users.TryGetValue(ownerId, out RetroUser? owner))
                {
                    return false;
                }

                List<RetroFriend> friends = owner.Friends;
                for (int i = 0; i < friends.Count; i++)
                {
                    // A user friend is found by its user id, a group friend by its group id.
                    if ((!friends[i].IsGroup && friends[i].UserId == friendId)
                        || (friends[i].IsGroup && friends[i].GroupId == friendId))
                    {
                        friends.RemoveAt(i);
                        return true;
                    }
                }

                return false;
            }
            finally
            {
                Interlocked.Increment(ref _usersVersion);
                _lock.Release();
            }
        }

        /// <inheritdoc/>
        public async ValueTask<RetroFriend[]> GetFriendsAsync(Guid ownerId, CancellationToken ct = default)
        {
            await _lock.WaitAsync(ct);
            try
            {
                if (!_users.TryGetValue(ownerId, out RetroUser? owner))
                {
                    return Array.Empty<RetroFriend>();
                }

                List<RetroFriend> friends = owner.Friends;
                RetroFriend[] copy = new RetroFriend[friends.Count];
                for (int i = 0; i < copy.Length; i++)
                {
                    copy[i] = new RetroFriend { UserId = friends[i].UserId, GroupId = friends[i].GroupId, Mask = friends[i].Mask };
                }

                return copy;
            }
            finally
            {
                _lock.Release();
            }
        }

        /// <summary>
        /// Lists all users held in memory.
        /// </summary>
        /// <param name="ct">
        /// A token that cancels waiting for the internal lock.
        /// </param>
        /// <returns>
        /// A new array of the stored user objects (the users themselves are not copied).
        /// </returns>
        public async ValueTask<RetroUser[]> ListUsersAsync(CancellationToken ct = default)
        {
            await _lock.WaitAsync(ct);
            try
            {
                RetroUser[] users = new RetroUser[_users.Count];
                int index = 0;
                foreach (RetroUser user in _users.Values)
                {
                    users[index++] = user;
                }
                return users;
            }
            finally
            {
                _lock.Release();
            }
        }

        // ====================================================================
        // PASSWORD MANAGEMENT
        // ====================================================================

        /// <summary>
        /// Hashes a password with Argon2id and stores it on the user, together with its SINTRAN
        /// password word (<see cref="RetroUser.SintranPasswordWord"/>) for COSMOS logins.
        /// </summary>
        /// <remarks>
        /// The change is held in memory until SaveAsync is called.
        /// </remarks>
        /// <param name="userId">
        /// The identifier of the user.
        /// </param>
        /// <param name="password">
        /// The new password.
        /// </param>
        /// <param name="ct">
        /// A token that cancels waiting for the internal lock.
        /// </param>
        /// <returns>
        /// True when the user exists and the hash was stored. False when no user has that identifier.
        /// </returns>
        /// <exception cref="System.ArgumentNullException">
        /// Thrown when <paramref name="password"/> is null, empty or only white space.
        /// </exception>
        public async ValueTask<bool> SetPasswordAsync(Guid userId, string password, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(password))
                throw new ArgumentNullException(nameof(password));

            await _lock.WaitAsync(ct);
            try
            {
                if (!_users.TryGetValue(userId, out RetroUser? user))
                    return false;

                user.PasswordHash = Argon2idPasswordHasher.Hash(password);
                // A COSMOS client sends only the SINTRAN word, so it is kept beside the hash.
                user.SintranPasswordWord = SintranPasswordWord.Fold(password);
                return true;
            }
            finally
            {
                _lock.Release();
            }
        }

        /// <summary>
        /// Checks a password against the stored hash of a user.
        /// </summary>
        /// <remarks>
        /// When the stored hash is in the legacy format and the password matches, the hash is replaced with a new Argon2id hash in memory.
        /// </remarks>
        /// <param name="userId">
        /// The identifier of the user.
        /// </param>
        /// <param name="password">
        /// The password to check.
        /// </param>
        /// <param name="ct">
        /// A token that cancels waiting for the internal lock.
        /// </param>
        /// <returns>
        /// True when the password matches. False when the password is empty, the user is unknown, the user has no hash, or the password does not match.
        /// </returns>
        public async ValueTask<bool> VerifyPasswordAsync(Guid userId, string password, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(password)) return false;

            await _lock.WaitAsync(ct);
            try
            {
                if (!_users.TryGetValue(userId, out RetroUser? user))
                    return false;

                if (string.IsNullOrWhiteSpace(user.PasswordHash))
                    return false;

                bool valid = Argon2idPasswordHasher.Verify(password, user.PasswordHash, out bool upgradedFromLegacy);
                if (valid && upgradedFromLegacy)
                    user.PasswordHash = Argon2idPasswordHasher.Hash(password);

                return valid;
            }
            finally
            {
                _lock.Release();
            }
        }

        /// <summary>
        /// Looks up a user by name and checks a password against the stored hash.
        /// </summary>
        /// <param name="username">
        /// The username to look up.
        /// </param>
        /// <param name="password">
        /// The password to check.
        /// </param>
        /// <param name="ct">
        /// A token that cancels waiting for the internal lock.
        /// </param>
        /// <returns>
        /// True when the user exists and the password matches. False otherwise.
        /// </returns>
        public async ValueTask<bool> VerifyPasswordAsync(string username, string password, CancellationToken ct = default)
        {
            RetroUser? user = await GetUserByUsernameAsync(username, ct);
            if (user == null) return false;
            return await VerifyPasswordAsync(user.UserId, password, ct);
        }

        /// <summary>
        /// Hashes the user's TNFS password with Argon2id and stores it, or clears it.
        /// </summary>
        /// <remarks>
        /// Stored the same way as the main password, in <see cref="RetroUser.TnfsPasswordHash"/>. No
        /// SINTRAN word is kept for it: only TNFS reads this password. The change is held in memory
        /// until SaveAsync is called.
        /// </remarks>
        /// <param name="userId">
        /// The identifier of the user.
        /// </param>
        /// <param name="password">
        /// The new TNFS password, or null to clear it.
        /// </param>
        /// <param name="ct">
        /// A token that cancels waiting for the internal lock.
        /// </param>
        /// <returns>
        /// True when the user exists and the change was made. False when no user has that identifier.
        /// </returns>
        /// <exception cref="System.ArgumentException">
        /// Thrown when <paramref name="password"/> is empty or only white space. Use null to clear it.
        /// </exception>
        public async ValueTask<bool> SetTnfsPasswordAsync(Guid userId, string? password, CancellationToken ct = default)
        {
            if (password != null && string.IsNullOrWhiteSpace(password))
                throw new ArgumentException("A TNFS password cannot be empty; use null to clear it.", nameof(password));

            await _lock.WaitAsync(ct);
            try
            {
                if (!_users.TryGetValue(userId, out RetroUser? user))
                    return false;

                user.TnfsPasswordHash = password == null ? null : Argon2idPasswordHasher.Hash(password);
                return true;
            }
            finally
            {
                Interlocked.Increment(ref _usersVersion);
                _lock.Release();
            }
        }

        /// <summary>
        /// Checks a password against the user's TNFS password only.
        /// </summary>
        /// <param name="userId">
        /// The identifier of the user.
        /// </param>
        /// <param name="password">
        /// The password to check.
        /// </param>
        /// <param name="ct">
        /// A token that cancels waiting for the internal lock.
        /// </param>
        /// <returns>
        /// True when the user has a TNFS password and it matches. False when the password is empty, the
        /// user is unknown, the user has no TNFS password, or it does not match.
        /// </returns>
        public async ValueTask<bool> VerifyTnfsPasswordAsync(Guid userId, string password, CancellationToken ct = default)
        {
            if (string.IsNullOrEmpty(password)) return false;

            await _lock.WaitAsync(ct);
            try
            {
                if (!_users.TryGetValue(userId, out RetroUser? user))
                    return false;

                if (string.IsNullOrWhiteSpace(user.TnfsPasswordHash))
                    return false;

                return Argon2idPasswordHasher.Verify(password, user.TnfsPasswordHash, out _);
            }
            finally
            {
                _lock.Release();
            }
        }

        // ====================================================================
        // GROUP MANAGEMENT
        // ====================================================================

        /// <summary>
        /// Adds a group and returns its identifier.
        /// </summary>
        /// <remarks>
        /// A new GUID is assigned when the group has an empty identifier. An existing group with the same identifier is replaced.
        /// </remarks>
        /// <param name="group">
        /// The group to add.
        /// </param>
        /// <param name="ct">
        /// A token that cancels waiting for the internal lock.
        /// </param>
        /// <returns>
        /// The identifier of the added group.
        /// </returns>
        /// <exception cref="System.ArgumentNullException">
        /// Thrown when <paramref name="group"/> is null.
        /// </exception>
        public async ValueTask<Guid> CreateGroupAsync(RetroGroup group, CancellationToken ct = default)
        {
            if (group == null) throw new ArgumentNullException(nameof(group));

            await _lock.WaitAsync(ct);
            try
            {
                // Generate GUID if not provided
                if (group.GroupId == Guid.Empty)
                {
                    group.GroupId = Guid.NewGuid();
                }

                _groups[group.GroupId] = group;
                return group.GroupId;
            }
            finally
            {
                Interlocked.Increment(ref _usersVersion);
                _lock.Release();
            }
        }

        /// <summary>
        /// Looks up a group by identifier.
        /// </summary>
        /// <param name="groupId">
        /// The identifier of the group.
        /// </param>
        /// <param name="ct">
        /// A token that cancels waiting for the internal lock.
        /// </param>
        /// <returns>
        /// The stored group object, or <c>null</c> when no group has that identifier.
        /// </returns>
        public async ValueTask<RetroGroup?> GetGroupAsync(Guid groupId, CancellationToken ct = default)
        {
            await _lock.WaitAsync(ct);
            try
            {
                return _groups.TryGetValue(groupId, out RetroGroup? group) ? group : null;
            }
            finally
            {
                _lock.Release();
            }
        }

        /// <summary>
        /// Looks up a group by name. The comparison ignores case.
        /// </summary>
        /// <param name="groupName">
        /// The group name to look up.
        /// </param>
        /// <param name="ct">
        /// A token that cancels waiting for the internal lock.
        /// </param>
        /// <returns>
        /// The first stored group with that name, or <c>null</c> when <paramref name="groupName"/> is
        /// null, empty or only white space, or no group has that name.
        /// </returns>
        public async ValueTask<RetroGroup?> GetGroupByNameAsync(string groupName, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(groupName)) return null;

            await _lock.WaitAsync(ct);
            try
            {
                foreach (RetroGroup group in _groups.Values)
                {
                    if (string.Equals(group.GroupName, groupName, StringComparison.OrdinalIgnoreCase))
                    {
                        return group;
                    }
                }
                return null;
            }
            finally
            {
                _lock.Release();
            }
        }

        /// <summary>
        /// Replaces the stored group that has the same identifier.
        /// </summary>
        /// <param name="group">
        /// The new group data.
        /// </param>
        /// <param name="ct">
        /// A token that cancels waiting for the internal lock.
        /// </param>
        /// <returns>
        /// True when the group existed and was replaced. False otherwise.
        /// </returns>
        /// <exception cref="System.ArgumentNullException">
        /// Thrown when <paramref name="group"/> is null.
        /// </exception>
        public async ValueTask<bool> UpdateGroupAsync(RetroGroup group, CancellationToken ct = default)
        {
            if (group == null) throw new ArgumentNullException(nameof(group));

            await _lock.WaitAsync(ct);
            try
            {
                if (!_groups.ContainsKey(group.GroupId))
                    return false;

                _groups[group.GroupId] = group;
                return true;
            }
            finally
            {
                Interlocked.Increment(ref _usersVersion);
                _lock.Release();
            }
        }

        /// <summary>
        /// Removes a group and removes its identifier from the group list of every user.
        /// </summary>
        /// <param name="groupId">
        /// The identifier of the group to remove.
        /// </param>
        /// <param name="ct">
        /// A token that cancels waiting for the internal lock.
        /// </param>
        /// <returns>
        /// True when the group existed and was removed. False otherwise.
        /// </returns>
        public async ValueTask<bool> DeleteGroupAsync(Guid groupId, CancellationToken ct = default)
        {
            await _lock.WaitAsync(ct);
            try
            {
                if (!_groups.Remove(groupId))
                    return false;

                // Remove group from all users, and from every friend list, so a deleted group is nobody's friend.
                foreach (RetroUser user in _users.Values)
                {
                    user.Groups.Remove(groupId);
                    List<RetroFriend> friends = user.Friends;
                    for (int i = friends.Count - 1; i >= 0; i--)
                    {
                        if (friends[i].IsGroup && friends[i].GroupId == groupId)
                        {
                            friends.RemoveAt(i);
                        }
                    }
                }

                return true;
            }
            finally
            {
                // Group friends and memberships feed the rights check's copy of the friend lists.
                Interlocked.Increment(ref _usersVersion);
                _lock.Release();
            }
        }

        /// <summary>
        /// Lists all groups held in memory.
        /// </summary>
        /// <param name="ct">
        /// A token that cancels waiting for the internal lock.
        /// </param>
        /// <returns>
        /// A new array of the stored group objects (the groups themselves are not copied).
        /// </returns>
        public async ValueTask<RetroGroup[]> ListGroupsAsync(CancellationToken ct = default)
        {
            await _lock.WaitAsync(ct);
            try
            {
                RetroGroup[] groups = new RetroGroup[_groups.Count];
                int index = 0;
                foreach (RetroGroup group in _groups.Values)
                {
                    groups[index++] = group;
                }
                return groups;
            }
            finally
            {
                _lock.Release();
            }
        }

        // ====================================================================
        // GROUP MEMBERSHIP
        // ====================================================================

        /// <summary>
        /// Adds a user to a group on both sides, in the group list of the user and in the member list of the group.
        /// </summary>
        /// <param name="userId">
        /// The identifier of the user.
        /// </param>
        /// <param name="groupId">
        /// The identifier of the group.
        /// </param>
        /// <param name="ct">
        /// A token that cancels waiting for the internal lock.
        /// </param>
        /// <returns>
        /// True when both the user and the group exist. False otherwise.
        /// </returns>
        public async ValueTask<bool> AddUserToGroupAsync(Guid userId, Guid groupId, CancellationToken ct = default)
        {
            await _lock.WaitAsync(ct);
            try
            {
                if (!_users.TryGetValue(userId, out RetroUser? user))
                    return false;

                if (!_groups.TryGetValue(groupId, out RetroGroup? group))
                    return false;

                if (!user.Groups.Contains(groupId))
                {
                    user.Groups.Add(groupId);
                }

                if (!group.Members.Contains(userId))
                {
                    group.Members.Add(userId);
                }

                return true;
            }
            finally
            {
                Interlocked.Increment(ref _usersVersion);
                _lock.Release();
            }
        }

        /// <summary>
        /// Removes a user from a group on both sides, for each side that exists.
        /// </summary>
        /// <param name="userId">
        /// The identifier of the user.
        /// </param>
        /// <param name="groupId">
        /// The identifier of the group.
        /// </param>
        /// <param name="ct">
        /// A token that cancels waiting for the internal lock.
        /// </param>
        /// <returns>
        /// Always true, even when the user or the group does not exist.
        /// </returns>
        public async ValueTask<bool> RemoveUserFromGroupAsync(Guid userId, Guid groupId, CancellationToken ct = default)
        {
            await _lock.WaitAsync(ct);
            try
            {
                if (_users.TryGetValue(userId, out RetroUser? user))
                {
                    user.Groups.Remove(groupId);
                }

                if (_groups.TryGetValue(groupId, out RetroGroup? group))
                {
                    group.Members.Remove(userId);
                }

                return true;
            }
            finally
            {
                Interlocked.Increment(ref _usersVersion);
                _lock.Release();
            }
        }

        /// <summary>
        /// Gets the groups listed in a user's group list.
        /// </summary>
        /// <remarks>
        /// Group identifiers in the user's list that match no stored group are skipped.
        /// </remarks>
        /// <param name="userId">
        /// The identifier of the user.
        /// </param>
        /// <param name="ct">
        /// A token that cancels waiting for the internal lock.
        /// </param>
        /// <returns>
        /// The stored group objects, or an empty array when no user has that identifier.
        /// </returns>
        public async ValueTask<RetroGroup[]> GetUserGroupsAsync(Guid userId, CancellationToken ct = default)
        {
            await _lock.WaitAsync(ct);
            try
            {
                if (!_users.TryGetValue(userId, out RetroUser? user))
                    return Array.Empty<RetroGroup>();

                List<RetroGroup> userGroups = new List<RetroGroup>();
                for (int i = 0; i < user.Groups.Count; i++)
                {
                    if (_groups.TryGetValue(user.Groups[i], out RetroGroup? group))
                    {
                        userGroups.Add(group);
                    }
                }

                return userGroups.ToArray();
            }
            finally
            {
                _lock.Release();
            }
        }

        /// <summary>
        /// Gets the users listed in a group's member list.
        /// </summary>
        /// <remarks>
        /// User identifiers in the group's list that match no stored user are skipped.
        /// </remarks>
        /// <param name="groupId">
        /// The identifier of the group.
        /// </param>
        /// <param name="ct">
        /// A token that cancels waiting for the internal lock.
        /// </param>
        /// <returns>
        /// The stored user objects, or an empty array when no group has that identifier.
        /// </returns>
        public async ValueTask<RetroUser[]> GetGroupMembersAsync(Guid groupId, CancellationToken ct = default)
        {
            await _lock.WaitAsync(ct);
            try
            {
                if (!_groups.TryGetValue(groupId, out RetroGroup? group))
                    return Array.Empty<RetroUser>();

                List<RetroUser> members = new List<RetroUser>();
                for (int i = 0; i < group.Members.Count; i++)
                {
                    if (_users.TryGetValue(group.Members[i], out RetroUser? user))
                    {
                        members.Add(user);
                    }
                }

                return members.ToArray();
            }
            finally
            {
                _lock.Release();
            }
        }

        /// <summary>
        /// Checks the group list of a user for a group identifier.
        /// </summary>
        /// <param name="userId">
        /// The identifier of the user.
        /// </param>
        /// <param name="groupId">
        /// The identifier of the group.
        /// </param>
        /// <param name="ct">
        /// A token that cancels waiting for the internal lock.
        /// </param>
        /// <returns>
        /// True when the user exists and lists the group. False otherwise.
        /// </returns>
        public async ValueTask<bool> IsUserInGroupAsync(Guid userId, Guid groupId, CancellationToken ct = default)
        {
            await _lock.WaitAsync(ct);
            try
            {
                if (!_users.TryGetValue(userId, out RetroUser? user))
                    return false;

                return user.Groups.Contains(groupId);
            }
            finally
            {
                _lock.Release();
            }
        }

        // ====================================================================
        // EXTERNAL IDENTITY MAPPING
        // ====================================================================

        /// <summary>
        /// Links an external identity to a user.
        /// </summary>
        /// <remarks>
        /// The identity gets the identifier of the user as its internal user. An existing link with the same provider and external user identifier is replaced.
        /// </remarks>
        /// <param name="userId">
        /// The identifier of the user.
        /// </param>
        /// <param name="externalIdentity">
        /// The external identity to link.
        /// </param>
        /// <param name="ct">
        /// A token that cancels waiting for the internal lock.
        /// </param>
        /// <returns>
        /// True when the user exists. False otherwise.
        /// </returns>
        /// <exception cref="System.ArgumentNullException">
        /// Thrown when <paramref name="externalIdentity"/> is null.
        /// </exception>
        public async ValueTask<bool> LinkExternalIdentityAsync(
            Guid userId, ExternalIdentity externalIdentity, CancellationToken ct = default)
        {
            if (externalIdentity == null) throw new ArgumentNullException(nameof(externalIdentity));

            await _lock.WaitAsync(ct);
            try
            {
                if (!_users.TryGetValue(userId, out RetroUser? user))
                    return false;

                externalIdentity.InternalUserId = userId;

                // Check if already linked
                bool alreadyLinked = false;
                for (int i = 0; i < user.ExternalIdentities.Count; i++)
                {
                    ExternalIdentity existing = user.ExternalIdentities[i];
                    if (existing.Provider == externalIdentity.Provider &&
                        existing.ExternalUserId == externalIdentity.ExternalUserId)
                    {
                        user.ExternalIdentities[i] = externalIdentity;
                        alreadyLinked = true;
                        break;
                    }
                }

                if (!alreadyLinked)
                {
                    user.ExternalIdentities.Add(externalIdentity);
                }

                // Update index
                string key = $"{externalIdentity.Provider}:{externalIdentity.ExternalUserId}";
                _externalIdentityIndex[key] = userId;

                return true;
            }
            finally
            {
                _lock.Release();
            }
        }

        /// <summary>
        /// Removes the link between a user and an external identity.
        /// </summary>
        /// <remarks>
        /// Removes the first matching identity from the user's list and its lookup index entry. The
        /// provider and external user identifier must match exactly, so case matters. The change is
        /// held in memory until SaveAsync is called.
        /// </remarks>
        /// <param name="userId">
        /// The identifier of the user.
        /// </param>
        /// <param name="provider">
        /// The name of the external identity provider.
        /// </param>
        /// <param name="externalUserId">
        /// The identifier of the user at the provider.
        /// </param>
        /// <param name="ct">
        /// A token that cancels waiting for the internal lock.
        /// </param>
        /// <returns>
        /// <c>true</c> when the user exists and a matching identity was removed; <c>false</c> otherwise.
        /// </returns>
        public async ValueTask<bool> UnlinkExternalIdentityAsync(
            Guid userId, string provider, string externalUserId, CancellationToken ct = default)
        {
            await _lock.WaitAsync(ct);
            try
            {
                if (!_users.TryGetValue(userId, out RetroUser? user))
                    return false;

                for (int i = user.ExternalIdentities.Count - 1; i >= 0; i--)
                {
                    ExternalIdentity identity = user.ExternalIdentities[i];
                    if (identity.Provider == provider && identity.ExternalUserId == externalUserId)
                    {
                        user.ExternalIdentities.RemoveAt(i);

                        string key = $"{provider}:{externalUserId}";
                        _externalIdentityIndex.Remove(key);

                        return true;
                    }
                }

                return false;
            }
            finally
            {
                _lock.Release();
            }
        }

        /// <summary>
        /// Gets all external identities linked to a user.
        /// </summary>
        /// <param name="userId">
        /// The identifier of the user.
        /// </param>
        /// <param name="ct">
        /// A token that cancels waiting for the internal lock.
        /// </param>
        /// <returns>
        /// A new array of the user's stored identity objects (the identities themselves are not
        /// copied), or an empty array when no user has that identifier.
        /// </returns>
        public async ValueTask<ExternalIdentity[]> GetExternalIdentitiesAsync(
            Guid userId, CancellationToken ct = default)
        {
            await _lock.WaitAsync(ct);
            try
            {
                if (!_users.TryGetValue(userId, out RetroUser? user))
                    return Array.Empty<ExternalIdentity>();

                return user.ExternalIdentities.ToArray();
            }
            finally
            {
                _lock.Release();
            }
        }

        // ====================================================================
        // AUTHENTICATION
        // ====================================================================

        /// <summary>
        /// Checks a username and password and returns the user.
        /// </summary>
        /// <remarks>
        /// Sets the last login time of the user to the current UTC time on success.
        /// </remarks>
        /// <param name="username">
        /// The username to look up.
        /// </param>
        /// <param name="password">
        /// The password to check.
        /// </param>
        /// <param name="ct">
        /// A token that cancels waiting for the internal lock.
        /// </param>
        /// <returns>
        /// The user, or null when the user is unknown, is not active, or the password does not match.
        /// </returns>
        public async ValueTask<RetroUser?> AuthenticateAsync(
            string username, string password, CancellationToken ct = default)
        {
            RetroUser? user = await GetUserByUsernameAsync(username, ct);
            if (user == null || !user.IsActive)
                return null;

            bool passwordValid = await VerifyPasswordAsync(user.UserId, password, ct);
            if (!passwordValid)
                return null;

            // Update last login
            user.LastLoginAt = DateTime.UtcNow;
            return user;
        }

        /// <summary>
        /// Finds the user linked to an external identity, and can create the user when none is linked.
        /// </summary>
        /// <remarks>
        /// When no user is linked and <paramref name="autoProvision"/> is true, a new active non-admin user is created. Its username is the lower-case provider, an underscore and the external username, and the identity is linked to it. For a found or created user, the last login time and the last authentication time of the identity are set to the current UTC time.
        /// </remarks>
        /// <param name="provider">
        /// The name of the external identity provider.
        /// </param>
        /// <param name="externalUserId">
        /// The identifier of the user at the provider.
        /// </param>
        /// <param name="externalUsername">
        /// The user name at the provider.
        /// </param>
        /// <param name="autoProvision">
        /// True to create a user when none is linked.
        /// </param>
        /// <param name="ct">
        /// A token that cancels waiting for the internal lock.
        /// </param>
        /// <returns>
        /// The user, or null when none is linked and <paramref name="autoProvision"/> is false.
        /// </returns>
        public async ValueTask<RetroUser?> AuthenticateViaExternalIdentityAsync(
            string provider, string externalUserId, string externalUsername,
            bool autoProvision = true, CancellationToken ct = default)
        {
            // Try to find existing user
            RetroUser? user = await GetUserByExternalIdentityAsync(provider, externalUserId, ct);

            if (user == null && autoProvision)
            {
                // Auto-provision new user
                user = new RetroUser
                {
                    UserId = Guid.NewGuid(),
                    Username = $"{provider.ToLower()}_{externalUsername}",
                    DisplayName = externalUsername,
                    IsActive = true,
                    IsAdmin = false,
                    CreatedAt = DateTime.UtcNow
                };

                await CreateUserAsync(user, ct);

                // Link external identity
                ExternalIdentity externalIdentity = new ExternalIdentity
                {
                    Provider = provider,
                    ExternalUserId = externalUserId,
                    ExternalUsername = externalUsername,
                    InternalUserId = user.UserId,
                    LastAuthAt = DateTime.UtcNow
                };

                await LinkExternalIdentityAsync(user.UserId, externalIdentity, ct);
            }

            if (user != null)
            {
                user.LastLoginAt = DateTime.UtcNow;

                // Update external identity last auth
                for (int i = 0; i < user.ExternalIdentities.Count; i++)
                {
                    ExternalIdentity identity = user.ExternalIdentities[i];
                    if (identity.Provider == provider && identity.ExternalUserId == externalUserId)
                    {
                        identity.LastAuthAt = DateTime.UtcNow;
                        break;
                    }
                }
            }

            return user;
        }

        // ====================================================================
        // PERSISTENCE
        // ====================================================================

        /// <summary>
        /// Writes all users and all groups to their JSON files.
        /// </summary>
        /// <param name="ct">
        /// A token that cancels the write.
        /// </param>
        public async ValueTask SaveAsync(CancellationToken ct = default)
        {
            await _lock.WaitAsync(ct);
            try
            {
                JsonSerializerOptions options = new JsonSerializerOptions { WriteIndented = true };

                // Save users
                string usersJson = JsonSerializer.Serialize(_users.Values.ToArray(), options);
                await File.WriteAllTextAsync(_usersFilePath, usersJson, ct);

                // Save groups
                string groupsJson = JsonSerializer.Serialize(_groups.Values.ToArray(), options);
                await File.WriteAllTextAsync(_groupsFilePath, groupsJson, ct);
            }
            finally
            {
                _lock.Release();
            }
        }

        /// <summary>
        /// Replaces the in-memory users and groups with the content of the JSON files.
        /// </summary>
        /// <remarks>
        /// A file that does not exist is skipped, so that part stays empty. The username and external identity indexes are rebuilt.
        /// </remarks>
        /// <param name="ct">
        /// A token that cancels the read.
        /// </param>
        public async ValueTask LoadAsync(CancellationToken ct = default)
        {
            await _lock.WaitAsync(ct);
            try
            {
                _users.Clear();
                _groups.Clear();
                _usernameIndex.Clear();
                _externalIdentityIndex.Clear();

                // Load users
                if (File.Exists(_usersFilePath))
                {
                    string usersJson = await File.ReadAllTextAsync(_usersFilePath, ct);
                    RetroUser[]? users = JsonSerializer.Deserialize<RetroUser[]>(usersJson);

                    if (users != null)
                    {
                        for (int i = 0; i < users.Length; i++)
                        {
                            RetroUser user = users[i];
                            _users[user.UserId] = user;
                            _usernameIndex[user.Username.ToLowerInvariant()] = user.UserId;
                            IndexExternalIdentities(user);
                        }
                    }
                }

                // Load groups
                if (File.Exists(_groupsFilePath))
                {
                    string groupsJson = await File.ReadAllTextAsync(_groupsFilePath, ct);
                    RetroGroup[]? groups = JsonSerializer.Deserialize<RetroGroup[]>(groupsJson);

                    if (groups != null)
                    {
                        for (int i = 0; i < groups.Length; i++)
                        {
                            RetroGroup group = groups[i];
                            _groups[group.GroupId] = group;
                        }
                    }
                }
            }
            finally
            {
                Interlocked.Increment(ref _usersVersion);
                _lock.Release();
            }
        }

        // ====================================================================
        // HELPERS
        // ====================================================================

        private void IndexExternalIdentities(RetroUser user)
        {
            for (int i = 0; i < user.ExternalIdentities.Count; i++)
            {
                ExternalIdentity identity = user.ExternalIdentities[i];
                string key = $"{identity.Provider}:{identity.ExternalUserId}";
                _externalIdentityIndex[key] = user.UserId;
            }
        }

        private void RemoveExternalIdentityIndexes(RetroUser user)
        {
            for (int i = 0; i < user.ExternalIdentities.Count; i++)
            {
                ExternalIdentity identity = user.ExternalIdentities[i];
                string key = $"{identity.Provider}:{identity.ExternalUserId}";
                _externalIdentityIndex.Remove(key);
            }
        }

        /// <summary>
        /// Releases the internal lock.
        /// </summary>
        public void Dispose()
        {
            _lock?.Dispose();
        }
    }
}
