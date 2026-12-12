//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;

namespace RetroIO.Identity;

/// <summary>
/// Decides whether a user has a <see cref="RetroRight"/>.
/// </summary>
/// <remarks>
/// The rule (Ronny, 2026-12-08):
///  - an inactive user has no rights.
///  - the user's own setting, when set, decides: true grants, false refuses even if a group grants.
///  - otherwise the user has the right when any of their groups grants it.
///  - otherwise the user does not have it: every right is off until granted.
/// </remarks>
public static class RetroRights
{
    /// <summary>
    /// Checks a login: the password must be right AND the user must have the right the service needs.
    /// </summary>
    /// <remarks>
    /// Used by the XMSG console login (right XmsgConsole), so a user with a good password but without the right
    /// is turned away the same way as a wrong password.
    /// </remarks>
    /// <param name="idp">
    /// The identity provider, already loaded.
    /// </param>
    /// <param name="username">
    /// The user name typed.
    /// </param>
    /// <param name="password">
    /// The password typed.
    /// </param>
    /// <param name="right">
    /// The right the service needs.
    /// </param>
    /// <param name="ct">
    /// Cancels the look-ups.
    /// </param>
    /// <returns>
    /// True when the password is right and the user has the right.
    /// </returns>
    public static async ValueTask<bool> CanLogInAsync(
        IRetroIDP idp, string username, string password, RetroRight right, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(idp);
        if (!await idp.VerifyPasswordAsync(username, password, ct))
        {
            return false;
        }

        RetroUser? user = await idp.GetUserByUsernameAsync(username, ct);
        if (user == null)
        {
            return false;
        }

        RetroGroup[] groups = await idp.GetUserGroupsAsync(user.UserId, ct);
        return Has(user, groups, right);
    }

    /// <summary>
    /// Checks a login and says why it is refused: a wrong name or password, or a good login without the right.
    /// </summary>
    /// <remarks>
    /// C7 and C6 (Ronny, 2026-12-12): the Ethernet hub answers each reason with its own code, so a user can tell a
    /// wrong password from a missing right.
    /// </remarks>
    /// <param name="idp">
    /// The identity provider, already loaded.
    /// </param>
    /// <param name="username">
    /// The user name typed.
    /// </param>
    /// <param name="password">
    /// The password typed.
    /// </param>
    /// <param name="right">
    /// The right the service needs.
    /// </param>
    /// <param name="ct">
    /// Cancels the look-ups.
    /// </param>
    /// <returns>
    /// The verdict.
    /// </returns>
    public static async ValueTask<RetroLoginVerdict> CheckLoginAsync(
        IRetroIDP idp, string username, string password, RetroRight right, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(idp);
        if (!await idp.VerifyPasswordAsync(username, password, ct))
        {
            return RetroLoginVerdict.WrongNameOrPassword;
        }

        RetroUser? user = await idp.GetUserByUsernameAsync(username, ct);
        if (user == null)
        {
            return RetroLoginVerdict.WrongNameOrPassword;
        }

        RetroGroup[] groups = await idp.GetUserGroupsAsync(user.UserId, ct);
        return Has(user, groups, right) ? RetroLoginVerdict.Accepted : RetroLoginVerdict.NotAllowed;
    }

    /// <summary>
    /// Decides whether a user has a right.
    /// </summary>
    /// <param name="user">
    /// The user.
    /// </param>
    /// <param name="groups">
    /// The user's groups.
    /// </param>
    /// <param name="right">
    /// The right asked for.
    /// </param>
    /// <returns>
    /// True when the user has the right.
    /// </returns>
    public static bool Has(RetroUser user, IReadOnlyList<RetroGroup> groups, RetroRight right)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(groups);
        if (!user.IsActive)
        {
            return false;
        }

        bool? own = UserSetting(user, right);
        if (own.HasValue)
        {
            return own.Value;
        }

        for (int i = 0; i < groups.Count; i++)
        {
            if (GroupGrants(groups[i], right))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Gets the user's own setting for a right.
    /// </summary>
    /// <param name="user">
    /// The user.
    /// </param>
    /// <param name="right">
    /// The right.
    /// </param>
    /// <returns>
    /// True or false when set; null when the user's groups decide.
    /// </returns>
    public static bool? UserSetting(RetroUser user, RetroRight right)
    {
        ArgumentNullException.ThrowIfNull(user);
        return right switch
        {
            RetroRight.XmsgFileServer => user.AllowXmsgFileServer,
            RetroRight.XmsgConsole => user.AllowXmsgConsole,
            RetroRight.XmsgSync => user.AllowXmsgSync,
            RetroRight.X25Call => user.AllowX25Call,
            RetroRight.EthernetHub => user.AllowEthernetHub,
            _ => throw new ArgumentOutOfRangeException(nameof(right), right, "Not a right."),
        };
    }

    /// <summary>
    /// Gets whether a group grants a right to its members.
    /// </summary>
    /// <param name="group">
    /// The group.
    /// </param>
    /// <param name="right">
    /// The right.
    /// </param>
    /// <returns>
    /// True when the group grants it.
    /// </returns>
    public static bool GroupGrants(RetroGroup group, RetroRight right)
    {
        ArgumentNullException.ThrowIfNull(group);
        return right switch
        {
            RetroRight.XmsgFileServer => group.GrantsXmsgFileServer,
            RetroRight.XmsgConsole => group.GrantsXmsgConsole,
            RetroRight.XmsgSync => group.GrantsXmsgSync,
            RetroRight.X25Call => group.GrantsX25Call,
            RetroRight.EthernetHub => group.GrantsEthernetHub,
            _ => throw new ArgumentOutOfRangeException(nameof(right), right, "Not a right."),
        };
    }
}
