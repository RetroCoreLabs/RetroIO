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

namespace RetroIO.Tests.Security;

/// <summary>
/// The SINTRAN password word kept beside the password hash, for COSMOS logins on a secure pack.
/// Vectors from NDInsight PASSWORD-ALGORITHM.md and the 2026-07-29 wire capture.
/// </summary>
[TestFixture]
public sealed class SintranPasswordWordTests
{
    [TestCase("secret", 0x6D2A)]
    [TestCase("ORANGE", 0x382A)]
    [TestCase("TIGER42", 0x91CB)]
    [TestCase("COFFEE7", 0x80D7)]
    [TestCase("sky-9", 0xDDE6)]
    [TestCase("", 0)]
    public void TheFold_GivesTheMeasuredWords(string password, int expected)
    {
        Assert.That(SintranPasswordWord.Fold(password), Is.EqualTo((ushort)expected));
    }

    [Test]
    public void LowerCaseLetters_FoldLikeCapitals()
    {
        Assert.That(SintranPasswordWord.Fold("ford"), Is.EqualTo(SintranPasswordWord.Fold("FORD")));
    }

    [Test]
    public void SettingAPassword_StoresItsWord_AndAUserWithoutOneHasNoWord()
    {
        string folder = Path.Combine(Path.GetTempPath(), "retroio-sintran-word", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            JsonRetroIDP idp = new JsonRetroIDP(Path.Combine(folder, "users.json"), Path.Combine(folder, "groups.json"));
            RetroUser user = new RetroUser { Username = "RONNY", DisplayName = "Ronny" };
            idp.CreateUserAsync(user).AsTask().GetAwaiter().GetResult();
            RetroUser created = idp.GetUserByUsernameAsync("RONNY").AsTask().GetAwaiter().GetResult()!;
            Assert.That(created.SintranPasswordWord, Is.Null, "no password set yet, so no word");

            idp.SetPasswordAsync(created.UserId, "secret").AsTask().GetAwaiter().GetResult();
            Assert.That(idp.GetUserAsync(created.UserId).AsTask().GetAwaiter().GetResult()!.SintranPasswordWord, Is.EqualTo((ushort)0x6D2A));

            idp.SetPasswordAsync(created.UserId, "orange").AsTask().GetAwaiter().GetResult();
            Assert.That(idp.GetUserAsync(created.UserId).AsTask().GetAwaiter().GetResult()!.SintranPasswordWord, Is.EqualTo((ushort)0x382A), "a change of password changes the word");
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}
