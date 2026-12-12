//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

namespace RetroIO.Identity;

/// <summary>
/// What a login check found (<see cref="RetroRights.CheckLoginAsync"/>).
/// </summary>
public enum RetroLoginVerdict
{
    /// <summary>
    /// The password is right and the user has the right.
    /// </summary>
    Accepted = 0,

    /// <summary>
    /// The user name is not known or the password is wrong. The two are not told apart, so a caller cannot learn which
    /// names exist.
    /// </summary>
    WrongNameOrPassword = 1,

    /// <summary>
    /// The password is right, but the user does not have the right the service needs.
    /// </summary>
    NotAllowed = 2,
}
