//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

namespace RetroIO.Protocols.Econet.FileServer.Users;

/// <summary>
/// RetroIDP user metadata keys for Acorn file server profile fields.
/// </summary>
public static class EconetMetadataKeys
{
    /// <summary>
    /// Metadata key of the boot option of a user.
    /// </summary>
    public const string BootOpt = "econet.bootOpt";
    /// <summary>
    /// Metadata key of the index of the home disc of a user.
    /// </summary>
    public const string HomeDisc = "econet.homeDisc";
    /// <summary>
    /// Metadata key of the disc mask of a user, as a decimal number. Bit n allows the disc with index n.
    /// </summary>
    public const string DiscMask = "econet.discMask";
    /// <summary>
    /// Metadata key of the Acorn path of the home directory of a user.
    /// </summary>
    public const string Home = "econet.home";
    /// <summary>
    /// Metadata key of the Acorn path of the library directory of a user.
    /// </summary>
    public const string Lib = "econet.lib";
    /// <summary>
    /// Metadata key of the flag that lets a user log in with a blank password.
    /// </summary>
    public const string AllowEmptyPassword = "econet.allowEmptyPassword";
    // Locked account: the password verifies but login is refused.
    /// <summary>
    /// Metadata key of the flag that marks an account as locked: the password is checked, then the
    /// login is refused with 0xBB "Account locked".
    /// </summary>
    /// <remarks>
    /// Level 3 has no such lock. It is the "Locked - User cannot log in" flag of the Pi Econet
    /// Bridge file server, set there with <c>*PRIV name L</c>; here that letter sets it when the
    /// server's dialect is <see cref="Configuration.FileServerDialect.PiEconetBridge"/>. In either
    /// dialect it can be set through the management API (the user's EconetLocked field).
    /// </remarks>
    public const string Locked = "econet.locked";

    /// <summary>
    /// Metadata key of the flag that marks a low privilege user (<c>*PRIV name L</c>): the user may
    /// not change the password or the boot option (LOPRIV in Uade01 of the Level 3 1.33 source).
    /// </summary>
    public const string LowPrivilege = "econet.lowPrivilege";

    /// <summary>
    /// Metadata key of the user's free space in bytes, as a decimal number: Level 3 keeps 4 bytes of
    /// free space per user in its password file (PWFREE) and refuses a save that does not fit with
    /// 0x5C "Insufficient space" (MPCRSP, Uade10).
    /// </summary>
    public const string FreeSpace = "econet.freeSpace";
}
