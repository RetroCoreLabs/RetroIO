//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.IO;
using NUnit.Framework;
using RetroIO.Identity;

namespace RetroIO.Tests.RetroIDP;

/// <summary>
/// Tests the friend lists in the user store: eight friends at most, users only, kept across a reload,
/// and gone when the friend is deleted.
/// </summary>
[TestFixture]
public sealed class FriendListTests
{
    private string _directory = string.Empty;

    [SetUp]
    public void SetUp()
    {
        _directory = Path.Combine(Path.GetTempPath(), "retrofs-idp-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, true);
        }
    }

    private JsonRetroIDP MakeStore()
    {
        return new JsonRetroIDP(Path.Combine(_directory, "users.json"), Path.Combine(_directory, "groups.json"));
    }

    private static Guid AddUser(JsonRetroIDP idp, string name)
    {
        RetroUser user = new RetroUser { UserId = Guid.NewGuid(), Username = name, IsActive = true };
        return idp.CreateUserAsync(user).AsTask().GetAwaiter().GetResult();
    }

    [Test]
    public void NinthFriend_IsRefused()
    {
        JsonRetroIDP idp = MakeStore();
        Guid owner = AddUser(idp, "owner");
        for (int i = 0; i < RetroFriend.MaxFriendsPerUser; i++)
        {
            Guid friend = AddUser(idp, "friend" + i);
            Assert.That(idp.SetFriendAsync(owner, friend, 7).AsTask().GetAwaiter().GetResult(), Is.True);
        }

        Guid ninth = AddUser(idp, "ninth");
        Assert.That(idp.SetFriendAsync(owner, ninth, 7).AsTask().GetAwaiter().GetResult(), Is.False);
        Assert.That(idp.GetFriendsAsync(owner).AsTask().GetAwaiter().GetResult().Length, Is.EqualTo(8));
    }

    [Test]
    public void Friend_MustBeAnExistingUser_AndNotTheOwner()
    {
        JsonRetroIDP idp = MakeStore();
        Guid owner = AddUser(idp, "owner");
        Assert.That(idp.SetFriendAsync(owner, Guid.NewGuid(), 7).AsTask().GetAwaiter().GetResult(), Is.False);
        Assert.That(idp.SetFriendAsync(owner, owner, 7).AsTask().GetAwaiter().GetResult(), Is.False);
    }

    [Test]
    public void Friends_SurviveAReload()
    {
        JsonRetroIDP idp = MakeStore();
        Guid owner = AddUser(idp, "owner");
        Guid friend = AddUser(idp, "friend");
        idp.SetFriendAsync(owner, friend, 3).AsTask().GetAwaiter().GetResult();
        idp.SaveAsync().AsTask().GetAwaiter().GetResult();
        idp.Dispose();

        JsonRetroIDP again = MakeStore();
        again.LoadAsync().AsTask().GetAwaiter().GetResult();
        RetroFriend[] friends = again.GetFriendsAsync(owner).AsTask().GetAwaiter().GetResult();
        again.Dispose();

        Assert.That(friends.Length, Is.EqualTo(1));
        Assert.That(friends[0].UserId, Is.EqualTo(friend));
        Assert.That(friends[0].Mask, Is.EqualTo((byte)3));
    }

    [Test]
    public void DeletingAUser_RemovesItAsAFriend()
    {
        JsonRetroIDP idp = MakeStore();
        Guid owner = AddUser(idp, "owner");
        Guid friend = AddUser(idp, "friend");
        idp.SetFriendAsync(owner, friend, 7).AsTask().GetAwaiter().GetResult();

        idp.DeleteUserAsync(friend).AsTask().GetAwaiter().GetResult();

        Assert.That(idp.GetFriendsAsync(owner).AsTask().GetAwaiter().GetResult().Length, Is.EqualTo(0));
    }

    private static Guid AddGroup(JsonRetroIDP idp, string name)
    {
        return idp.CreateGroupAsync(new RetroGroup { GroupName = name }).AsTask().GetAwaiter().GetResult();
    }

    /// <summary>
    /// A friend line may name a group; a group takes one of the eight places, like a user.
    /// </summary>
    [Test]
    public void GroupFriend_CountsAsOneOfTheEight()
    {
        JsonRetroIDP idp = MakeStore();
        Guid owner = AddUser(idp, "owner");
        Guid staff = AddGroup(idp, "staff");
        Assert.That(idp.SetGroupFriendAsync(owner, staff, 3).AsTask().GetAwaiter().GetResult(), Is.True);
        for (int i = 0; i < RetroFriend.MaxFriendsPerUser - 1; i++)
        {
            Assert.That(idp.SetFriendAsync(owner, AddUser(idp, "friend" + i), 7).AsTask().GetAwaiter().GetResult(), Is.True);
        }

        Assert.That(idp.SetFriendAsync(owner, AddUser(idp, "ninth"), 7).AsTask().GetAwaiter().GetResult(), Is.False);
        Assert.That(idp.SetGroupFriendAsync(owner, AddGroup(idp, "more"), 7).AsTask().GetAwaiter().GetResult(), Is.False);

        RetroFriend[] friends = idp.GetFriendsAsync(owner).AsTask().GetAwaiter().GetResult();
        Assert.That(friends.Length, Is.EqualTo(8));
        Assert.That(friends[0].IsGroup, Is.True);
        Assert.That(friends[0].GroupId, Is.EqualTo(staff));
        Assert.That(friends[0].Mask, Is.EqualTo(3));
    }

    /// <summary>
    /// A group friend is saved and read back as a group, an unknown group is refused, and deleting the
    /// group takes it off every friend list.
    /// </summary>
    [Test]
    public void GroupFriend_IsSaved_AndGoesWithTheGroup()
    {
        JsonRetroIDP idp = MakeStore();
        Guid owner = AddUser(idp, "owner");
        Guid staff = AddGroup(idp, "staff");
        Assert.That(idp.SetGroupFriendAsync(owner, Guid.NewGuid(), 7).AsTask().GetAwaiter().GetResult(), Is.False, "no such group");
        Assert.That(idp.SetGroupFriendAsync(owner, staff, 7).AsTask().GetAwaiter().GetResult(), Is.True);
        idp.SaveAsync().AsTask().GetAwaiter().GetResult();

        JsonRetroIDP again = MakeStore();
        again.LoadAsync().AsTask().GetAwaiter().GetResult();
        RetroFriend[] friends = again.GetFriendsAsync(owner).AsTask().GetAwaiter().GetResult();
        Assert.That(friends.Length, Is.EqualTo(1));
        Assert.That(friends[0].IsGroup, Is.True);

        long version = again.UsersVersion;
        Assert.That(again.DeleteGroupAsync(staff).AsTask().GetAwaiter().GetResult(), Is.True);
        Assert.That(again.GetFriendsAsync(owner).AsTask().GetAwaiter().GetResult().Length, Is.EqualTo(0));
        Assert.That(again.UsersVersion, Is.GreaterThan(version), "readers see the change");
    }
}