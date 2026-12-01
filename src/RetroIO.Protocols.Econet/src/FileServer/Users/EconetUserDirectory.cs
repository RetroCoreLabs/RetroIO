//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using RetroIO.Identity;
using RetroIO.Protocols.Econet.Common;
using RetroIO.Protocols.Econet.Protocol.FileServer;

namespace RetroIO.Protocols.Econet.FileServer.Users;

/// <summary>
/// Resolves Econet logins against RetroIDP and exposes Acorn profile data.
/// <c>*I AM</c> uses the RetroIDP <see cref="RetroUser.Username"/> (case-insensitive).
/// </summary>
public sealed class EconetUserDirectory
{
    private readonly IRetroIDP _idp;

    /// <summary>
    /// Creates the directory.
    /// </summary>
    /// <param name="idp">
    /// The identity provider that holds the users.
    /// </param>
    /// <exception cref="System.ArgumentNullException">
    /// Thrown when <paramref name="idp"/> is null.
    /// </exception>
    public EconetUserDirectory(IRetroIDP idp)
    {
        _idp = idp ?? throw new ArgumentNullException(nameof(idp));
    }

    /// <summary>
    /// Checks a user name and password against the identity provider. Failed and successful logins are recorded and saved.
    /// </summary>
    /// <param name="loginUsername">
    /// The user name as sent by the client.
    /// </param>
    /// <param name="acornPassword">
    /// The password as sent by the client, padded with spaces.
    /// </param>
    /// <param name="user">
    /// Receives the user that was found, or null when no user matches.
    /// </param>
    /// <param name="profile">
    /// Receives the Acorn profile of the user on success, otherwise null.
    /// </param>
    /// <returns>
    /// Success, or UnknownUser, Inactive, WrongPassword or ProtocolNotAllowed for the reason the login is refused.
    /// </returns>
    public ProtocolAuthResult TryAuthenticate(
        string loginUsername,
        string acornPassword,
        out RetroUser? user,
        out EconetUserProfile? profile)
    {
        user = null;
        profile = null;

        string paddedUsername = AcornPath.PadUsername(loginUsername.Trim());
        RetroUser? resolvedUser = FindUserByUsername(paddedUsername);
        if (resolvedUser == null)
            return ProtocolAuthResult.UnknownUser;

        if (!resolvedUser.IsActive)
        {
            RetroUserProtocolAuth.RecordFailedLogin(resolvedUser);
            PersistUser(resolvedUser);
            user = resolvedUser;
            return ProtocolAuthResult.Inactive;
        }

        if (!VerifyCredentials(resolvedUser, acornPassword))
        {
            RetroUserProtocolAuth.RecordFailedLogin(resolvedUser);
            PersistUser(resolvedUser);
            user = resolvedUser;
            return ProtocolAuthResult.WrongPassword;
        }

        if (!resolvedUser.EffectiveAllowEconet)
        {
            RetroUserProtocolAuth.RecordFailedLogin(resolvedUser);
            PersistUser(resolvedUser);
            user = resolvedUser;
            return ProtocolAuthResult.ProtocolNotAllowed;
        }

        RetroUserProtocolAuth.RecordSuccessfulLogin(resolvedUser, RetroFsProtocol.Econet);
        PersistUser(resolvedUser);
        user = resolvedUser;
        profile = EconetUserProfile.FromRetroUser(resolvedUser);
        return ProtocolAuthResult.Success;
    }

    /// <summary>
    /// Gets the Acorn profile of a user.
    /// </summary>
    /// <param name="userId">
    /// The user identifier.
    /// </param>
    /// <returns>
    /// The profile, or null when the user does not exist or is not active.
    /// </returns>
    public EconetUserProfile? GetProfile(Guid userId)
    {
        RetroUser? user = _idp.GetUserAsync(userId).AsTask().GetAwaiter().GetResult();
        if (user == null || !user.IsActive)
            return null;

        return EconetUserProfile.FromRetroUser(user);
    }

    /// <summary>
    /// Persist a user's boot option to the user record, so it
    /// survives logout/login and is reported on the next login handshake.
    /// </summary>
    public bool TrySetBootOpt(Guid userId, byte bootOpt)
    {
        RetroUser? user = _idp.GetUserAsync(userId).AsTask().GetAwaiter().GetResult();
        if (user == null)
            return false;

        user.Metadata[EconetMetadataKeys.BootOpt] = bootOpt.ToString(System.Globalization.CultureInfo.InvariantCulture);
        PersistUser(user);
        return true;
    }

    /// <summary>
    /// Persist a user's home (URD) directory as an Acorn path string, so <c>*SETHOME</c> takes effect
    /// at the next login (login reads it back via <see cref="EconetUserProfile.Home"/>). Metadata write
    /// only — no wire behaviour changes until the login path resolves it.
    /// </summary>
    public bool TrySetHome(Guid userId, string acornHome)
    {
        RetroUser? user = _idp.GetUserAsync(userId).AsTask().GetAwaiter().GetResult();
        if (user == null)
            return false;

        user.Metadata[EconetMetadataKeys.Home] = acornHome;
        PersistUser(user);
        return true;
    }

    /// <summary>
    /// Persist a user's library directory as an Acorn path string, so <c>*SETLIB</c> takes effect at
    /// the next login (login reads it back via <see cref="EconetUserProfile.Lib"/>). Metadata write
    /// only — no wire behaviour changes until the login path resolves it.
    /// </summary>
    public bool TrySetLib(Guid userId, string acornLib)
    {
        RetroUser? user = _idp.GetUserAsync(userId).AsTask().GetAwaiter().GetResult();
        if (user == null)
            return false;

        user.Metadata[EconetMetadataKeys.Lib] = acornLib;
        PersistUser(user);
        return true;
    }

    /// <summary>
    /// Persist a user's visible-disc bitmap for <c>*DISCMASK</c>. Stored as a decimal string (the form
    /// <see cref="EconetUserProfile"/> reads back and <c>DiscCatalog.IsDiscVisible</c> consults at
    /// login). Metadata write only.
    /// </summary>
    public bool TrySetDiscMask(Guid userId, ushort discMask)
    {
        RetroUser? user = _idp.GetUserAsync(userId).AsTask().GetAwaiter().GetResult();
        if (user == null)
            return false;

        user.Metadata[EconetMetadataKeys.DiscMask] = discMask.ToString(System.Globalization.CultureInfo.InvariantCulture);
        PersistUser(user);
        return true;
    }

    /// <summary>
    /// Changes a user's own password after verifying the current one, for <c>*PASS</c>.
    /// </summary>
    /// <param name="userId">
    /// The user whose password is changing.
    /// </param>
    /// <param name="oldAcornPassword">
    /// The current password as typed (space-padded acceptable); an empty value means "no current
    /// password".
    /// </param>
    /// <param name="newAcornPassword">
    /// The new password; an empty value clears the password when the account permits empty passwords.
    /// </param>
    /// <param name="errorMessage">
    /// Receives the reason when the change fails; empty on success.
    /// </param>
    /// <returns>
    /// True on success. On failure, <paramref name="errorMessage"/> explains why.
    /// </returns>
    public bool TryChangePassword(Guid userId, string oldAcornPassword, string newAcornPassword, out string errorMessage)
    {
        errorMessage = string.Empty;

        RetroUser? user = _idp.GetUserAsync(userId).AsTask().GetAwaiter().GetResult();
        if (user == null)
        {
            errorMessage = "Who are you?";
            return false;
        }

        // The current password must verify, using the same rules as login (including empty).
        if (!VerifyCredentials(user, oldAcornPassword))
        {
            errorMessage = "Wrong password";
            return false;
        }

        string newTrimmed = newAcornPassword.TrimEnd(' ');
        if (newTrimmed.Length == 0)
        {
            // Clearing the password is only allowed when the account permits an empty password.
            EconetUserProfile profile = EconetUserProfile.FromRetroUser(user);
            if (!profile.AllowEmptyPassword)
            {
                errorMessage = "Bad password";
                return false;
            }
        }

        _idp.SetPasswordAsync(user.UserId, newTrimmed).AsTask().GetAwaiter().GetResult();
        _idp.SaveAsync().AsTask().GetAwaiter().GetResult();
        return true;
    }

    /// <summary>
    /// Sets a user's password WITHOUT verifying the current one, for a System user's <c>*SETPASS</c>.
    /// Clearing (empty) is only allowed when the target account permits an empty password, mirroring
    /// <see cref="TryChangePassword"/>.
    /// </summary>
    /// <param name="userId">
    /// The user whose password is being set.
    /// </param>
    /// <param name="newAcornPassword">
    /// The new password; empty clears it (if permitted).
    /// </param>
    /// <param name="errorMessage">
    /// On failure, why.
    /// </param>
    /// <returns>
    /// True on success.
    /// </returns>
    public bool TrySetPassword(Guid userId, string newAcornPassword, out string errorMessage)
    {
        errorMessage = string.Empty;

        RetroUser? user = _idp.GetUserAsync(userId).AsTask().GetAwaiter().GetResult();
        if (user == null)
        {
            errorMessage = "Unknown user";
            return false;
        }

        string newTrimmed = newAcornPassword.TrimEnd(' ');
        if (newTrimmed.Length == 0)
        {
            EconetUserProfile profile = EconetUserProfile.FromRetroUser(user);
            if (!profile.AllowEmptyPassword)
            {
                errorMessage = "Bad password";
                return false;
            }
        }

        _idp.SetPasswordAsync(user.UserId, newTrimmed).AsTask().GetAwaiter().GetResult();
        _idp.SaveAsync().AsTask().GetAwaiter().GetResult();
        return true;
    }

    /// <summary>
    /// Sets a user's privilege for <c>*PRIV</c>: system, low or normal, as Level 3 ATSPRV
    /// (Uade0F) sets one of SYSTPV and LOPRIV and clears the other.
    /// </summary>
    /// <remarks>
    /// System is <see cref="RetroIO.Identity.RetroUser.IsAdmin"/>, low privilege the
    /// <c>econet.lowPrivilege</c> metadata, and the lock (login refused) the <c>econet.locked</c>
    /// metadata. Level 3 has no lock, so its <c>*PRIV</c> passes null and leaves the lock as it is;
    /// the Pi Econet Bridge letters set or clear it. Saved at once; a live session keeps its
    /// privilege until the user's next login.
    /// </remarks>
    /// <param name="userId">
    /// The user.
    /// </param>
    /// <param name="isAdmin">
    /// True for a system user.
    /// </param>
    /// <param name="isLowPrivilege">
    /// True for a low privilege user.
    /// </param>
    /// <param name="isLocked">
    /// True to lock the user out, false to let the user log in, or null to leave the lock as it is.
    /// </param>
    /// <returns>
    /// True when the user was found and changed.
    /// </returns>
    public bool TrySetPrivilege(Guid userId, bool isAdmin, bool isLowPrivilege, bool? isLocked)
    {
        RetroUser? user = _idp.GetUserAsync(userId).AsTask().GetAwaiter().GetResult();
        if (user == null)
            return false;

        user.IsAdmin = isAdmin;
        user.Metadata[EconetMetadataKeys.LowPrivilege] = isLowPrivilege ? "true" : "false";
        if (isLocked.HasValue)
            user.Metadata[EconetMetadataKeys.Locked] = isLocked.Value ? "true" : "false";

        PersistUser(user);
        return true;
    }

    /// <summary>
    /// Adds a user for <c>*NEWUSER</c>, with an empty password, in the shared user store.
    /// </summary>
    /// <remarks>
    /// As Level 3 ATNWUS (Uade0F): the name must not exist (0xB1 "Already a user") and must be a
    /// letter followed by letters or digits, at most 10, optionally a second such part after one
    /// "." (0xAC "Bad user name"). The password is empty. No home folder is made: Level 3's
    /// *NEWUSER only adds a password file entry.
    /// </remarks>
    /// <param name="name">
    /// The new user name.
    /// </param>
    /// <param name="errorCode">
    /// Receives 0, 0xB1 or 0xAC.
    /// </param>
    /// <returns>
    /// True when the user was added.
    /// </returns>
    public bool TryCreateUser(string name, out byte errorCode)
    {
        if (!IsLevel3UserName(name))
        {
            errorCode = FileServerErrors.BadUserName;
            return false;
        }

        if (FindUserByUsername(AcornPath.PadUsername(name)) != null)
        {
            errorCode = FileServerErrors.AlreadyAUser;
            return false;
        }

        RetroUser user = new RetroUser
        {
            UserId = Guid.NewGuid(),
            Username = name,
            DisplayName = name,
            IsActive = true,
            IsAdmin = false,
            AllowEconet = true,
        };
        user.Metadata[EconetMetadataKeys.AllowEmptyPassword] = "true";
        user.Metadata[EconetMetadataKeys.FreeSpace] = DefaultFreeSpace.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _idp.CreateUserAsync(user).AsTask().GetAwaiter().GetResult();
        _idp.SaveAsync().AsTask().GetAwaiter().GetResult();
        errorCode = 0;
        return true;
    }

    /// <summary>
    /// Removes a user for <c>*REMUSER</c> from the shared user store.
    /// </summary>
    /// <param name="name">
    /// The user name. Trailing spaces and case are ignored.
    /// </param>
    /// <returns>
    /// True when the user was found and removed.
    /// </returns>
    public bool TryRemoveUser(string name)
    {
        RetroUser? user = FindUserByUsername(AcornPath.PadUsername(name.Trim()));
        if (user == null)
            return false;

        bool removed = _idp.DeleteUserAsync(user.UserId).AsTask().GetAwaiter().GetResult();
        _idp.SaveAsync().AsTask().GetAwaiter().GetResult();
        return removed;
    }

    /// <summary>
    /// The free space a user has when none is stored: 04 04 04 00 little-endian = 263,172 bytes,
    /// what Level 3 gives a new user (ATNWUS, Uade0F) and SYST on a new disc (Form00).
    /// </summary>
    public const uint DefaultFreeSpace = 0x00040404;

    /// <summary>
    /// Reads a user's free space in bytes (Level 3 PWFREE / UTFREE).
    /// </summary>
    /// <param name="userId">
    /// The user.
    /// </param>
    /// <param name="freeSpace">
    /// Receives the free space; <see cref="DefaultFreeSpace"/> when none is stored.
    /// </param>
    /// <returns>
    /// True when the user exists.
    /// </returns>
    public bool TryGetFreeSpace(Guid userId, out uint freeSpace)
    {
        RetroUser? user = _idp.GetUserAsync(userId).AsTask().GetAwaiter().GetResult();
        freeSpace = user == null ? 0 : ReadFreeSpace(user);
        return user != null;
    }

    /// <summary>
    /// Sets a user's free space in bytes, for function 31 (Level 3 WRFREE, ATWRIT in Uade0FA).
    /// </summary>
    /// <param name="userId">
    /// The user.
    /// </param>
    /// <param name="freeSpace">
    /// The new free space.
    /// </param>
    /// <returns>
    /// True when the user exists.
    /// </returns>
    public bool TrySetFreeSpace(Guid userId, uint freeSpace)
    {
        RetroUser? user = _idp.GetUserAsync(userId).AsTask().GetAwaiter().GetResult();
        if (user == null)
            return false;

        user.Metadata[EconetMetadataKeys.FreeSpace] = freeSpace.ToString(System.Globalization.CultureInfo.InvariantCulture);
        PersistUser(user);
        return true;
    }

    /// <summary>
    /// Takes bytes from a user's free space, or refuses when they do not fit (Level 3 MPCRSP, Uade10,
    /// which answers MPERRN 0x5C "Insufficient space" on a borrow).
    /// </summary>
    /// <remarks>
    /// The count is in exact bytes, as in Level 3: MPCRSP subtracts the byte length asked for (ARGD-F)
    /// from UTFREE, and MPGTSZ (Uade13) works a chain's size back to bytes from its blocks and the
    /// bytes in the last block (BILB), so a file costs its length, not whole 256-byte blocks.
    /// </remarks>
    /// <param name="userId">
    /// The user.
    /// </param>
    /// <param name="bytes">
    /// The bytes to take.
    /// </param>
    /// <returns>
    /// True when the bytes fitted and were taken; false when they did not fit or the user is gone.
    /// </returns>
    public bool TryTakeSpace(Guid userId, long bytes)
    {
        RetroUser? user = _idp.GetUserAsync(userId).AsTask().GetAwaiter().GetResult();
        if (user == null)
            return false;

        uint free = ReadFreeSpace(user);
        if (bytes > free)
            return false;

        user.Metadata[EconetMetadataKeys.FreeSpace] = (free - (uint)bytes).ToString(System.Globalization.CultureInfo.InvariantCulture);
        PersistUser(user);
        return true;
    }

    /// <summary>
    /// Changes the size an object holds of a user's free space, or refuses when the new size does not
    /// fit (Level 3 MPCHSZ, Uade10A: the new free space is the free space plus the old size less the
    /// new size, and a borrow is MPERRN 0x5C "Insufficient space"). A smaller size gives space back.
    /// The total stops at the 4-byte maximum.
    /// </summary>
    /// <param name="userId">
    /// The user charged: Level 3 passes the user info of the call (JUSINF in Uade03), so the user who
    /// makes the change.
    /// </param>
    /// <param name="oldSize">
    /// The size the object held before.
    /// </param>
    /// <param name="newSize">
    /// The size it holds after.
    /// </param>
    /// <returns>
    /// True when the change was made; false when it did not fit or the user is gone.
    /// </returns>
    public bool TryChangeSpace(Guid userId, long oldSize, long newSize)
    {
        RetroUser? user = _idp.GetUserAsync(userId).AsTask().GetAwaiter().GetResult();
        if (user == null)
            return false;

        long total = ReadFreeSpace(user) + oldSize - newSize;
        if (total < 0)
            return false;

        if (total > uint.MaxValue)
            total = uint.MaxValue;

        user.Metadata[EconetMetadataKeys.FreeSpace] = total.ToString(System.Globalization.CultureInfo.InvariantCulture);
        PersistUser(user);
        return true;
    }

    /// <summary>
    /// Gives bytes back to a user's free space when a file is deleted or saved over (Level 3 MPFRAD,
    /// Uade11A). The total stops at the 4-byte maximum.
    /// </summary>
    /// <param name="userId">
    /// The user.
    /// </param>
    /// <param name="bytes">
    /// The bytes to give back.
    /// </param>
    public void GiveBackSpace(Guid userId, long bytes)
    {
        RetroUser? user = _idp.GetUserAsync(userId).AsTask().GetAwaiter().GetResult();
        if (user == null || bytes <= 0)
            return;

        long total = ReadFreeSpace(user) + bytes;
        if (total > uint.MaxValue)
            total = uint.MaxValue;

        user.Metadata[EconetMetadataKeys.FreeSpace] = total.ToString(System.Globalization.CultureInfo.InvariantCulture);
        PersistUser(user);
    }

    private static uint ReadFreeSpace(RetroUser user)
    {
        if (user.Metadata.TryGetValue(EconetMetadataKeys.FreeSpace, out string? text)
            && uint.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out uint value))
        {
            return value;
        }

        return DefaultFreeSpace;
    }

    // Level 3 ATNWUS (Uade0F): each part starts with a letter, then letters or digits, at most
    // MAXID (10) characters; one "." may join two parts.
    private static bool IsLevel3UserName(string name)
    {
        const int MaxId = 10;
        int partLength = 0;
        bool sawDot = false;
        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i];
            if (c == '.')
            {
                if (sawDot || partLength == 0)
                    return false;

                sawDot = true;
                partLength = 0;
                continue;
            }

            bool letter = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z');
            bool digit = c >= '0' && c <= '9';
            if (partLength == 0 ? !letter : !(letter || digit))
                return false;

            partLength++;
            if (partLength > MaxId)
                return false;
        }

        return partLength > 0;
    }

    /// <summary>
    /// Reports whether a user with a given name exists.
    /// </summary>
    /// <param name="loginUsername">
    /// The user name. Trailing spaces and case are ignored.
    /// </param>
    /// <returns>
    /// True when the user exists.
    /// </returns>
    public bool UserExists(string loginUsername)
    {
        string paddedUsername = AcornPath.PadUsername(loginUsername.Trim());
        return FindUserByUsername(paddedUsername) != null;
    }

    /// <summary>
    /// Gets the Acorn profile of the user with a given name.
    /// </summary>
    /// <param name="loginUsername">
    /// The user name. Trailing spaces and case are ignored.
    /// </param>
    /// <param name="profile">
    /// Receives the profile, or null when no user matches.
    /// </param>
    /// <returns>
    /// True when the user was found, otherwise false.
    /// </returns>
    public bool TryGetProfileByUsername(string loginUsername, out EconetUserProfile? profile)
    {
        profile = null;
        string paddedUsername = AcornPath.PadUsername(loginUsername.Trim());
        RetroUser? user = FindUserByUsername(paddedUsername);
        if (user == null)
            return false;

        profile = EconetUserProfile.FromRetroUser(user);
        return true;
    }

    private RetroUser? FindUserByUsername(string paddedUsername)
    {
        string trimmed = paddedUsername.TrimEnd();
        RetroUser? direct = _idp.GetUserByUsernameAsync(trimmed).AsTask().GetAwaiter().GetResult();
        if (direct != null)
            return direct;

        RetroUser[] users = _idp.ListUsersAsync().AsTask().GetAwaiter().GetResult();
        for (int i = 0; i < users.Length; i++)
        {
            RetroUser candidate = users[i];
            if (AcornPath.UsernamesEqual(candidate.Username, paddedUsername))
                return candidate;
        }

        return null;
    }

    private bool VerifyCredentials(RetroUser user, string acornPassword)
    {
        EconetUserProfile profile = EconetUserProfile.FromRetroUser(user);

        if (AcornPath.IsBlankPassword(acornPassword))
        {
            if (!profile.AllowEmptyPassword)
                return false;

            return string.IsNullOrEmpty(user.PasswordHash);
        }

        if (string.IsNullOrEmpty(user.PasswordHash))
            return false;

        string trimmed = acornPassword.TrimEnd(' ');
        if (_idp.VerifyPasswordAsync(user.UserId, trimmed).AsTask().GetAwaiter().GetResult())
            return true;

        string upper = trimmed.ToUpperInvariant();
        if (!string.Equals(upper, trimmed, StringComparison.Ordinal))
            return _idp.VerifyPasswordAsync(user.UserId, upper).AsTask().GetAwaiter().GetResult();

        return false;
    }

    private void PersistUser(RetroUser user)
    {
        _idp.UpdateUserAsync(user).AsTask().GetAwaiter().GetResult();
        _idp.SaveAsync().AsTask().GetAwaiter().GetResult();
    }
}
