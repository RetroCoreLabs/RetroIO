//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using NUnit.Framework;
using RetroIO.Identity;

namespace RetroIO.Tests.Identity;

/// <summary>
/// The rights rule Ronny chose on 2026-12-08: off until granted, groups only grant, the user's own setting decides.
/// </summary>
[TestFixture]
public class RetroRightsTests
{
    private static readonly RetroGroup[] NoGroups = new RetroGroup[0];

    [Test]
    public void ARightIsOff_UntilGranted()
    {
        RetroUser user = new RetroUser { Username = "ALICE" };
        Assert.That(RetroRights.Has(user, NoGroups, RetroRight.XmsgFileServer), Is.False);
        Assert.That(RetroRights.Has(user, NoGroups, RetroRight.XmsgConsole), Is.False);
        Assert.That(RetroRights.Has(user, NoGroups, RetroRight.XmsgSync), Is.False);
        Assert.That(RetroRights.Has(user, NoGroups, RetroRight.X25Call), Is.False);
    }

    [Test]
    public void AnyGroupThatGrants_GivesTheRight_AndAGroupThatDoesNotCannotTakeItAway()
    {
        RetroUser user = new RetroUser { Username = "ALICE" };
        RetroGroup[] groups = { new RetroGroup { GroupName = "STAFF" }, new RetroGroup { GroupName = "ND", GrantsXmsgConsole = true } };

        Assert.That(RetroRights.Has(user, groups, RetroRight.XmsgConsole), Is.True);
        Assert.That(RetroRights.Has(user, groups, RetroRight.XmsgFileServer), Is.False, "Only the right the group grants");
    }

    [Test]
    public void TheUsersOwnSetting_Decides_EvenAgainstAGroup()
    {
        RetroGroup[] granting = { new RetroGroup { GroupName = "ND", GrantsX25Call = true } };
        RetroUser refused = new RetroUser { Username = "BOB", AllowX25Call = false };
        RetroUser allowed = new RetroUser { Username = "CAROL", AllowX25Call = true };

        Assert.That(RetroRights.Has(refused, granting, RetroRight.X25Call), Is.False);
        Assert.That(RetroRights.Has(allowed, NoGroups, RetroRight.X25Call), Is.True);
    }

    [Test]
    public void AnInactiveUser_HasNoRights()
    {
        RetroUser user = new RetroUser { Username = "DAVE", IsActive = false, AllowXmsgSync = true };
        Assert.That(RetroRights.Has(user, NoGroups, RetroRight.XmsgSync), Is.False);
    }
}
