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
/// Gives the rights check the friend lists kept in the user store. Friends are users only, at most
/// eight per user, as on SINTRAN III.
/// </summary>
/// <remarks>
/// The friend lists of all users are copied once into a table by owner name, and the copy is made
/// again only when the store's <see cref="IRetroIDP.UsersVersion"/> has moved. A check against an
/// up-to-date copy is one table lookup and a walk of at most eight names, and allocates nothing.
/// </remarks>
public sealed class RetroIdpFileFriendDirectory : IFileFriendDirectory
{
    private readonly IRetroIDP _idp;
    private readonly object _rebuildLock = new object();
    private volatile Snapshot _snapshot =new Snapshot(long.MinValue, new Dictionary<string, FriendEntry[]>(StringComparer.OrdinalIgnoreCase));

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

        for (int i = 0; i < friends.Length; i++)
        {
            if (string.Equals(friends[i].Name, callerName, StringComparison.OrdinalIgnoreCase))
            {
                return friends[i].Mask;
            }
        }

        return FileRightBits.None;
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
            Dictionary<Guid, string> names = new Dictionary<Guid, string>(users.Length);
            for (int i = 0; i < users.Length; i++)
            {
                names[users[i].UserId] = users[i].Username;
            }

            Dictionary<string, FriendEntry[]> table = new Dictionary<string, FriendEntry[]>(users.Length, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < users.Length; i++)
            {
                // A copy taken under the store's lock, so a friend list changed meanwhile cannot break the walk.
                RetroFriend[] friends = _idp.GetFriendsAsync(users[i].UserId).AsTask().GetAwaiter().GetResult();
                if (friends.Length == 0)
                {
                    continue;
                }

                List<FriendEntry> entries = new List<FriendEntry>(friends.Length);
                for (int f = 0; f < friends.Length; f++)
                {
                    if (names.TryGetValue(friends[f].UserId, out string? friendName))
                    {
                        entries.Add(new FriendEntry(friendName, (FileRightBits)(friends[f].Mask & (byte)FileRightBits.All)));
                    }
                }

                table[users[i].Username] = entries.ToArray();
            }

            // The version read before the copy was made: a change during the copy moves it again, so
            // the next check makes a fresh copy.
            snapshot = new Snapshot(version, table);
            _snapshot = snapshot;
            return snapshot;
        }
    }

    /// <summary>
    /// One friend of an owner: the friend's user name and mask.
    /// </summary>
    private readonly struct FriendEntry
    {
        public FriendEntry(string name, FileRightBits mask)
        {
            Name = name;
            Mask = mask;
        }

        public string Name { get; }

        public FileRightBits Mask { get; }
    }

    /// <summary>
    /// The friend lists of all users at one version of the store.
    /// </summary>
    private sealed class Snapshot
    {
        public Snapshot(long version, Dictionary<string, FriendEntry[]> friendsByOwner)
        {
            Version = version;
            FriendsByOwner = friendsByOwner;
        }

        public long Version { get; }

        public Dictionary<string, FriendEntry[]> FriendsByOwner { get; }
    }
}
