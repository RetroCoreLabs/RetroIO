//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

// SPDX-License-Identifier: MIT

// Copyright (c) 1985-2026 Ronny Hansen

// RetroCore Labs — https://github.com/RetroCoreLabs

// RetroFS -- Accessing yesterday's data with today's standards"

//



using System;
using System.IO;
using RetroIO.Identity;
using RetroIO.Protocols.Econet.FileServer.Users;



namespace RetroIO.Tests.Econet;



internal static class EconetTestUsers

{

    public static EconetUserDirectory CreateDirectory(out IRetroIDP idp)

    {

        string directory = Path.Combine(Path.GetTempPath(), "retrofs-econet-tests", Guid.NewGuid().ToString("N"));

        Directory.CreateDirectory(directory);



        idp = new JsonRetroIDP(

            Path.Combine(directory, "users.json"),

            Path.Combine(directory, "groups.json"));



        RetroUser syst = new RetroUser

        {

            UserId = Guid.NewGuid(),

            Username = "SYST",

            DisplayName = "System Manager",

            IsActive = true,

            IsAdmin = true,

            AllowEconet = true,

            AllowTnfs = false,

        };

        syst.Metadata[EconetMetadataKeys.AllowEmptyPassword] = "true";

        syst.Metadata[EconetMetadataKeys.DiscMask] = "65535";
        // See the note at USER below: the home these tests were written for.
        syst.Metadata[EconetMetadataKeys.Home] = ":RetroFS.$.USER";
        syst.Metadata[EconetMetadataKeys.Lib] = ":RetroFS.$.USER";



        idp.CreateUserAsync(syst).AsTask().GetAwaiter().GetResult();

        RetroUser user = new RetroUser
        {
            UserId = Guid.NewGuid(),
            Username = "USER",
            DisplayName = "Normal User",
            IsActive = true,
            IsAdmin = false,
            AllowEconet = true,
            AllowTnfs = false,
        };
        user.Metadata[EconetMetadataKeys.AllowEmptyPassword] = "true";
        user.Metadata[EconetMetadataKeys.DiscMask] = "65535";

        // Both users keep the home and library these tests were written for, $.USER on disc RetroFS (the
        // sample files are there), set as each user's own home and library, the settings *SETHOME and
        // *SETLIB write. Since 2026-12-01 a user with no
        // home of its own gets users/<USER>/econet instead; that default is tested where the login is
        // made without the profile (FileServerSessionManager.TryLogin), in StorageLayoutTests and
        // EconetHomeFolderTests.
        user.Metadata[EconetMetadataKeys.Home] = ":RetroFS.$.USER";
        user.Metadata[EconetMetadataKeys.Lib] = ":RetroFS.$.USER";
        idp.CreateUserAsync(user).AsTask().GetAwaiter().GetResult();

        idp.SaveAsync().AsTask().GetAwaiter().GetResult();



        return new EconetUserDirectory(idp);

    }

}


