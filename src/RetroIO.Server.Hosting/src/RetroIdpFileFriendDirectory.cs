//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using RetroIO.Identity;
using RetroIO.Storage.Core;

namespace RetroIO.Server.Hosting;

/// <summary>
/// Gives the rights check the friend lists kept in the user store. A friend line names a user, or a
/// group whose members are all friends; at most eight lines per user, as on SINTRAN III, and a group
/// takes one of the eight places.
/// </summary>
/// <remarks>
/// The friend lists of all users, and the groups each user is in, are copied once into tables by name,
/// and the copy is made again only when the store's <see cref="IRetroIDP.UsersVersion"/> has moved
/// (which a change of a user, a group, a membership or a friend list does). A check against an
/// up-to-date copy is two table lookups and a walk of at most eight lines, and allocates nothing.
///
/// When several lines reach the caller (its own line, and the lines of groups it is in), their masks are
/// added together (a union): the caller may do anything any one of those lines allows.
/// </remarks>
public sealed class RetroIdpFileFriendDirectory : IFileFriendDirectory
{
    private readonly IRetroIDP _idp;
    private readonly object _rebuildLock = new object();
    private volatile Snapshot _snapshot = new Snapshot(
        long.MinValue,
        new Dictionary<string, FriendEntry[]>(StringComparer.OrdinalIgnoreCase),
        new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase));

    /// <summary>
    /// Reads friend lists from a user store.
    /// </summary>
    /// <param name="idp">
    /// The user store.
    /// </param>
    public RetroIdpFileFriendDirectory(IRetroIDP idp)
    {
        _idp = idp ?? throw new ArgumentNullException(nameof(idp));
    }

    /// <inheritdoc/>
    public FileRightBits FriendMask(string ownerName, string callerName)
    {
        Snapshot snapshot = Current();
        if (!snapshot.FriendsByOwner.TryGetValue(ownerName, out FriendEntry[]? friends))
        {
            return FileRightBits.None;
        }

        // The groups the caller is in, from the user store: a COSMOS caller carries no groups of its own.
        string[]? callerGroups = null;
        FileRightBits mask = FileRightBits.None;
        for (int i = 0; i < friends.Length; i++)
        {
            if (!friends[i].IsGroup)
            {
                if (string.Equals(friends[i].Name, callerName, StringComparison.OrdinalIgnoreCase))
                {
                    mask |= friends[i].Mask;
                }

                continue;
            }

            if (callerGroups == null && !snapshot.GroupsByUser.TryGetValue(callerName, out callerGroups))
            {
                callerGroups = Array.Empty<string>();
            }

            for (int g = 0; g < callerGroups.Length; g++)
            {
                if (string.Equals(callerGroups[g], friends[i].Name, StringComparison.OrdinalIgnoreCase))
                {
                    mask |= friends[i].Mask;
                    break;
                }
            }
        }

        return mask;
    }

    /// <summary>
    /// The copy of the friend lists, made again when the store has changed since it was made.
    /// </summary>
    private Snapshot Current()
    {
        long version = _idp.UsersVersion;
        Snapshot snapshot = _snapshot;
        if (snapshot.Version == version)
        {
            return snapshot;
        }

        lock (_rebuildLock)
        {
            snapshot = _snapshot;
            if (snapshot.Version == version)
            {
                return snapshot;
            }

            // The user store answers at once from memory; the rights check is not asynchronous.
            RetroUser[] users = _idp.ListUsersAsync().AsTask().GetAwaiter().GetResult();
            RetroGroup[] groups = _idp.ListGroupsAsync().AsTask().GetAwaiter().GetResult();
            Dictionary<Guid, string> names = new Dictionary<Guid, string>(users.Length);
            for (int i = 0; i < users.Length; i++)
            {
                names[users[i].UserId] = users[i].Username;
            }

            Dictionary<Guid, string> groupNames = new Dictionary<Guid, string>(groups.Length);
            for (int i = 0; i < groups.Length; i++)
            {
                groupNames[groups[i].GroupId] = groups[i].GroupName;
            }

            Dictionary<string, FriendEntry[]> table = new Dictionary<string, FriendEntry[]>(users.Length, StringComparer.OrdinalIgnoreCase);
            Dictionary<string, string[]> groupsByUser = new Dictionary<string, string[]>(users.Length, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < users.Length; i++)
            {
                // The names of the groups this user is in, from the user's own list of group ids.
                List<Guid> memberOf = users[i].Groups;
                if (memberOf != null && memberOf.Count > 0)
                {
                    List<string> inGroups = new List<string>(memberOf.Count);
                    for (int g = 0; g < memberOf.Count; g++)
                    {
                        if (groupNames.TryGetValue(memberOf[g], out string? groupName))
                        {
                            inGroups.Add(groupName);
                        }
                    }

                    groupsByUser[users[i].Username] = inGroups.ToArray();
                }

                // A copy taken under the store's lock, so a friend list changed meanwhile cannot break the walk.
                RetroFriend[] friends = _idp.GetFriendsAsync(users[i].UserId).AsTask().GetAwaiter().GetResult();
                if (friends.Length == 0)
                {
                    continue;
                }

                List<FriendEntry> entries = new List<FriendEntry>(friends.Length);
                for (int f = 0; f < friends.Length; f++)
                {
                    FileRightBits mask = (FileRightBits)(friends[f].Mask & (byte)FileRightBits.All);
                    if (friends[f].IsGroup)
                    {
                        if (groupNames.TryGetValue(friends[f].GroupId, out string? friendGroup))
                        {
                            entries.Add(new FriendEntry(friendGroup, true, mask));
                        }
                    }
                    else if (names.TryGetValue(friends[f].UserId, out string? friendName))
                    {
                        entries.Add(new FriendEntry(friendName, false, mask));
                    }
                }

                table[users[i].Username] = entries.ToArray();
            }

            // The version read before the copy was made: a change during the copy moves it again, so
            // the next check makes a fresh copy.
            snapshot = new Snapshot(version, table, groupsByUser);
            _snapshot = snapshot;
            return snapshot;
        }
    }

    /// <summary>
    /// One friend line of an owner: the friend's user or group name, which of the two it is, and its mask.
    /// </summary>
    private readonly struct FriendEntry
    {
        public FriendEntry(string name, bool isGroup, FileRightBits mask)
        {
            Name = name;
            IsGroup = isGroup;
            Mask = mask;
        }

        public string Name { get; }

        public bool IsGroup { get; }

        public FileRightBits Mask { get; }
    }

    /// <summary>
    /// The friend lists of all users, and the groups each user is in, at one version of the store.
    /// </summary>
    private sealed class Snapshot
    {
        public Snapshot(long version, Dictionary<string, FriendEntry[]> friendsByOwner, Dictionary<string, string[]> groupsByUser)
        {
            Version = version;
            FriendsByOwner = friendsByOwner;
            GroupsByUser = groupsByUser;
        }

        public long Version { get; }

        public Dictionary<string, FriendEntry[]> FriendsByOwner { get; }

        public Dictionary<string, string[]> GroupsByUser { get; }
    }
}