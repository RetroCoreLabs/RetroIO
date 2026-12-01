//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using RetroIO.Protocols.Econet.FileServer.Commands;
using RetroIO.Protocols.Econet.Protocol.FileServer;

namespace RetroIO.Protocols.Econet.FileServer.Dispatch;

/// <summary>
/// The composition root for OSCLI commands: builds the ordered registry.
/// </summary>
/// <remarks>
/// <para><b>Level 3 first, then the RetroSrv extensions</b></para>
/// The commands of Level 3's command table (COMTAB in Uade17 of the 1.33 source: DELETE, INFO, DIR,
/// SDISC, CDIR, ACCESS, PASS, I AM, BYE, NEWUSER, PRIV, LIB, REMUSER, RENAME) are registered first,
/// in that table's order. <see cref="RegisterExtensions"/> then adds the commands Level 3 lacks
/// (the classes in <c>FileServer/Commands/Extensions</c>, and extra spellings of Level 3 commands).
/// <para><b>The list is ordered, and the order could be behaviour</b></para>
/// Resolution is first-match-wins, so a command registered earlier beats a later one whenever both
/// accept the same typed text. With the minimum abbreviations below no typed text is accepted by
/// two commands, so the order picks nothing today; OsCliCommandOrderTests lists every abbreviation
/// against the order used before 2026-12-01 to prove it. A new command must keep that true.
/// <para><b>Minimum abbreviations are not free choices</b></para>
/// They decide which command an abbreviation picks, and must match the established values:
///  - <c>I AM</c> 2, <c>IAM</c> 3, <c>LOGIN</c> 4, <c>LOGON</c> 5.
///  - <c>CAT</c> 2, <c>.</c> 1.
///  - <c>LOAD</c> 2, <c>SAVE</c> 2, <c>BYE</c> 3.
///  - <c>ACCESS</c> 3, <c>INFO</c> 1, <c>CDIR</c> 2, <c>DELETE</c> 3, <c>RENAME</c> 3.
///  - <c>SDISC</c> 2, <c>COPY</c> 2, <c>LIB</c> 3, <c>DIR</c> 3, <c>DIR^</c> 4.
/// INFO being 1 is why <c>*I.</c> selects INFO rather than login. See
/// <see cref="OsCliCommandMatcher"/> for how that resolves without special-casing.
/// </remarks>
public static class OsCliCommandTable
{
    /// <summary>
    /// Builds the registry: the Level 3 commands, then the RetroSrv extensions.
    /// </summary>
    /// <param name="context">
    /// Server context handed to every command that needs it.
    /// </param>
    /// <returns>
    /// The populated registry.
    /// </returns>
    public static OsCliCommandRegistry Build(FileServerContext context)
    {
        OsCliCommandRegistry registry = new OsCliCommandRegistry();

        // --- Level 3, in the order of its command table (COMTAB, Uade17). ---

        // Redirects: the reply carries a file-server return code so the ROM re-issues the request.
        registry.Register(new OsCliRedirectCommand("DELETE", 3, FileServerOpcodes.Delete));
        registry.Register(new OsCliRedirectCommand("INFO", 1, FileServerOpcodes.GetObjectInfo));

        // Directory selection.
        registry.Register(new DirCommand("DIR", 3, forcedArgument: null));

        // Disc selection.
        registry.Register(new SdiscCommand());

        // Make directory.
        registry.Register(new CdirCommand());

        // Access permissions.
        registry.Register(new AccessCommand());

        // Change own password. Its argument is redacted from all logs.
        registry.Register(new PassCommand());

        // Login, the only command that runs without a session.
        registry.Register(new LoginCommand("I AM", 2));

        // Logout. Full name only (minimum == length).
        registry.Register(new ByeCommand(context));

        // SYST adds a user (Level 3 NEWUSE, Uade17A).
        registry.Register(new NewUserCommand());

        // SYST sets a user's privilege: S system, L low privilege, nothing normal (Level 3 STPRIV). Min 4.
        registry.Register(new PrivCommand());

        // Library selection.
        registry.Register(new LibCommand());

        // SYST removes a user (Level 3 REMUSE, Uade17A).
        registry.Register(new RemUserCommand());

        // Rename / move.
        registry.Register(new RenameCommand());

        RegisterExtensions(registry, context);
        return registry;
    }

    /// <summary>
    /// Adds the RetroSrv extensions: commands and spellings Level 3's command table does not have.
    /// </summary>
    /// <param name="registry">
    /// The registry, already holding the Level 3 commands.
    /// </param>
    /// <param name="context">
    /// Server context handed to every command that needs it.
    /// </param>
    private static void RegisterExtensions(OsCliCommandRegistry registry, FileServerContext context)
    {
        // Other login spellings.
        registry.Register(new LoginCommand("IAM", 3, CommandOrigin.Extension));
        registry.Register(new LoginCommand("LOGIN", 4, CommandOrigin.Extension));
        registry.Register(new LoginCommand("LOGON", 5, CommandOrigin.Extension));

        // Catalogue, and its "*." synonym.
        registry.Register(new CatCommand("CAT", 2));
        registry.Register(new CatCommand(".", 1));

        // File transfer. LOAD/SAVE resolve the target then return fetch/push metadata.
        registry.Register(new LoadCommand());
        registry.Register(new SaveCommand());

        // Redirects to Level 3 functions under names Level 3's command table does not have.
        registry.Register(new OsCliRedirectCommand("EX", 2, FileServerOpcodes.Examine, CommandOrigin.Extension));
        registry.Register(new OsCliRedirectCommand("CREATE", 6, FileServerOpcodes.CreateFile, CommandOrigin.Extension));
        registry.Register(new OsCliRedirectCommand("BUILD", 5, FileServerOpcodes.CreateFile, CommandOrigin.Extension));

        // Server version list.
        registry.Register(new FsListCommand(context));

        // The parent directory.
        registry.Register(new DirCommand("DIR^", 4, forcedArgument: "^", CommandOrigin.Extension));

        // Server-side single-file copy.
        registry.Register(new CopyCommand());

        // Store a user's home/library (takes effect at next login). Both need at least 4 characters
        // ("SETL"/"SETH"). SETLIB is self-service (System only to set another user); SETHOME is
        // System-only.
        registry.Register(new SetLibCommand());
        registry.Register(new SetHomeCommand());

        // SYST resets another user's password (no old-password check). Min 4 ("SETP"). Its password
        // argument is redacted by EconetLogRedaction.
        registry.Register(new SetPassCommand());

        // SYST force-log-off, by station (net.stn / bare stn) or username. Two spellings: FLOG (min 3),
        // LOGOFF (min 5).
        registry.Register(new FlogCommand("FLOG", 3));
        registry.Register(new FlogCommand("LOGOFF", 5));

        // SYST sets the discs a user may see (effect at next login). Both spellings min 5.
        registry.Register(new SetDiscMaskCommand("DISCMASK"));
        registry.Register(new SetDiscMaskCommand("DISKMASK"));
    }
}
