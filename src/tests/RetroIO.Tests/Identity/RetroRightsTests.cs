//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.IO;
using System.Threading.Tasks;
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

    /// <summary>
    /// The console login: a good password is not enough, the user also needs the console right, from their own
    /// setting or a group.
    /// </summary>
    [Test]
    public async Task CanLogIn_NeedsThePassword_AndTheRight()
    {
        string dir = Path.Combine(Path.GetTempPath(), "retroio-rights-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            using JsonRetroIDP idp = new JsonRetroIDP(Path.Combine(dir, "users.json"), Path.Combine(dir, "groups.json"));
            await idp.LoadAsync();
            RetroUser alice = new RetroUser { UserId = Guid.NewGuid(), Username = "ALICE" };
            await idp.CreateUserAsync(alice);
            await idp.SetPasswordAsync(alice.UserId, "pw");

            Assert.That(await RetroRights.CanLogInAsync(idp, "ALICE", "pw", RetroRight.XmsgConsole), Is.False, "No right yet");

            RetroGroup nd = new RetroGroup { GroupId = Guid.NewGuid(), GroupName = "ND", GrantsXmsgConsole = true };
            await idp.CreateGroupAsync(nd);
            await idp.AddUserToGroupAsync(alice.UserId, nd.GroupId);

            Assert.That(await RetroRights.CanLogInAsync(idp, "ALICE", "pw", RetroRight.XmsgConsole), Is.True, "Granted by a group");
            Assert.That(await RetroRights.CanLogInAsync(idp, "ALICE", "wrong", RetroRight.XmsgConsole), Is.False, "Wrong password");
            Assert.That(await RetroRights.CanLogInAsync(idp, "NOBODY", "pw", RetroRight.XmsgConsole), Is.False);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    /// <summary>
    /// C6 (Ronny, 2026-12-12): the Ethernet hub carries any Ethernet traffic (XMSG, and NDIX TCP/IP from nd500x), so
    /// joining it is a right of its own, not the XMSG console right. The check also says WHY a login is refused, so the
    /// hub can answer "not allowed" apart from "wrong password".
    /// </summary>
    [Test]
    public async Task TheEthernetHubRight_IsItsOwn_AndARefusalSaysWhy()
    {
        string dir = Path.Combine(Path.GetTempPath(), "retroio-rights-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            using JsonRetroIDP idp = new JsonRetroIDP(Path.Combine(dir, "users.json"), Path.Combine(dir, "groups.json"));
            await idp.LoadAsync();
            RetroUser alice = new RetroUser { UserId = Guid.NewGuid(), Username = "ALICE", AllowXmsgConsole = true };
            await idp.CreateUserAsync(alice);
            await idp.SetPasswordAsync(alice.UserId, "pw");

            Assert.That(await RetroRights.CheckLoginAsync(idp, "ALICE", "pw", RetroRight.EthernetHub), Is.EqualTo(RetroLoginVerdict.NotAllowed),
                "the console right does not let her join the hub");
            Assert.That(await RetroRights.CheckLoginAsync(idp, "ALICE", "wrong", RetroRight.EthernetHub), Is.EqualTo(RetroLoginVerdict.WrongNameOrPassword));
            Assert.That(await RetroRights.CheckLoginAsync(idp, "NOBODY", "pw", RetroRight.EthernetHub), Is.EqualTo(RetroLoginVerdict.WrongNameOrPassword));

            RetroGroup hub = new RetroGroup { GroupId = Guid.NewGuid(), GroupName = "HUB", GrantsEthernetHub = true };
            await idp.CreateGroupAsync(hub);
            await idp.AddUserToGroupAsync(alice.UserId, hub.GroupId);
            Assert.That(await RetroRights.CheckLoginAsync(idp, "ALICE", "pw", RetroRight.EthernetHub), Is.EqualTo(RetroLoginVerdict.Accepted));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public void AnInactiveUser_HasNoRights()
    {
        RetroUser user = new RetroUser { Username = "DAVE", IsActive = false, AllowXmsgSync = true };
        Assert.That(RetroRights.Has(user, NoGroups, RetroRight.XmsgSync), Is.False);
    }
}
