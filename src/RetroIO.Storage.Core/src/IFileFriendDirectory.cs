//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

namespace RetroIO.Storage.Core
{
    /// <summary>
    /// Answers whether one user is on another user's friend list, and with which mask. The rights
    /// check asks it when a caller is not the owner of a file.
    /// </summary>
    public interface IFileFriendDirectory
    {
        /// <summary>
        /// The caller's mask on the owner's friend list.
        /// </summary>
        /// <param name="ownerName">
        /// The user name of the file's owner.
        /// </param>
        /// <param name="callerName">
        /// The user name of the caller.
        /// </param>
        /// <returns>
        /// The caller's friend mask, or <see cref="FileRightBits.None"/> when the caller is not a friend.
        /// </returns>
        FileRightBits FriendMask(string ownerName, string callerName);
    }
}
