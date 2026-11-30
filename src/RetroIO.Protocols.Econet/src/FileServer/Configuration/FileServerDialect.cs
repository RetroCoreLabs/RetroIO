//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

namespace RetroIO.Protocols.Econet.FileServer.Configuration;

/// <summary>
/// Which file server the Econet file server copies where two known servers answer the same
/// command differently. Chosen per server with <see cref="FileServerConfiguration.Dialect"/>.
/// </summary>
/// <remarks>
/// Only a few places differ; everything else is the same in both. See the Econet documentation
/// page "File server dialects" for the full list and the sources.
/// </remarks>
public enum FileServerDialect
{
    /// <summary>
    /// Answer as Acorn's Level 3 file server (1.33). This is the default.
    /// </summary>
    /// <remarks>
    /// <c>*PRIV name S</c> makes a system user, <c>*PRIV name L</c> a low privilege user (may log
    /// in, but may not change the password or the boot option), <c>*PRIV name</c> a normal user, and
    /// any other letter is 0x8C "Bad privilege letter". Function 30 answers the user's real free
    /// space, function 31 sets it, and a save that does not fit is refused. *SETHOME and *SETLIB
    /// answer 0xD6 "Not found" or 0xBE "Not a directory" for a bad folder.
    /// </remarks>
    Level3 = 0,

    /// <summary>
    /// Answer as the file server in the Pi Econet Bridge (PiFS) does, for the commands where it
    /// differs from Level 3.
    /// </summary>
    /// <remarks>
    /// <c>*PRIV</c> takes the letters of the Pi Econet Bridge user manual (README-v2.1, the *PRIV
    /// entry): <c>S</c> or <c>+S</c> system user, <c>U</c>, <c>-S</c> or
    /// <c>-L</c> normal user, <c>L</c> or <c>+L</c> locked user (cannot log in). Its other letters
    /// (D, N, C, R, H, V, A, B, O) answer 0xFF "Unsupported privilege". Per-user free space is not
    /// kept: the same manual says "READFREE will return something, but it will be erroneous. SETFREE
    /// will appear to complete but achieve nothing", so function 30 gives a fixed answer, function 31
    /// does nothing and saves are not charged. *SETHOME and *SETLIB answer 0xA8 "Bad directory" or
    /// "Bad library" for a bad folder.
    /// </remarks>
    PiEconetBridge = 1,
}
