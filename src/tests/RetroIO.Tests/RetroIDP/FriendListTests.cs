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
}
