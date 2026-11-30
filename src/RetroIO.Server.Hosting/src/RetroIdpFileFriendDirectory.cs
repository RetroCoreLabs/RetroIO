//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using RetroIO.Identity;
using RetroIO.Storage.Core;

namespace RetroIO.Server.Hosting;

/// <summary>
/// Gives the rights check the friend lists kept in the user store. Friends are users only, at most
/// eight per user, as on SINTRAN III.
/// </summary>
public sealed class RetroIdpFileFriendDirectory : IFileFriendDirectory
{
    private readonly IRetroIDP _idp;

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
        // The user store answers at once from memory; the rights check is not asynchronous.
        RetroUser? owner = _idp.GetUserByUsernameAsync(ownerName).AsTask().GetAwaiter().GetResult();
        if (owner == null)
        {
            return FileRightBits.None;
        }

        // A copy taken under the store's lock, so a friend list changed meanwhile cannot break the walk.
        RetroFriend[] friends = _idp.GetFriendsAsync(owner.UserId).AsTask().GetAwaiter().GetResult();
        for (int i = 0; i < friends.Length; i++)
        {
            RetroUser? friend = _idp.GetUserAsync(friends[i].UserId).AsTask().GetAwaiter().GetResult();
            if (friend != null && string.Equals(friend.Username, callerName, StringComparison.OrdinalIgnoreCase))
            {
                return (FileRightBits)(friends[i].Mask & (byte)FileRightBits.All);
            }
        }

        return FileRightBits.None;
    }
}
