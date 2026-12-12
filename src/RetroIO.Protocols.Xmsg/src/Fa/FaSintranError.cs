//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

namespace RetroIO.Protocols.Xmsg.Fa
{
    /// <summary>
    /// Names the SINTRAN III error numbers a file server sends back in a refusal.
    /// </summary>
    /// <remarks>
    /// <para><b>The numbers on the wire are DECIMAL; the manual prints them in OCTAL</b></para>
    /// This catches people out, so it is worth stating plainly. The SINTRAN III Users Guide
    /// (ND-60.050.06) lists error 056 meaning "No such file name" - and the wire carries
    /// <c>A2 002E</c>, which is 46 decimal, which IS 056 octal. Both readings below were confirmed
    /// against a live D100 on 2026-08-18:
    ///  - a read of a file that does not exist answered 46 = 056 octal, "No such file name".
    ///  - a push to <c>(NOUSR)</c> answered 39 = 047 octal, "No such user name in main directory",
    ///    which is exactly what was wrong with the request.
    /// <para><b>Only measured numbers are named</b></para>
    /// Everything else comes back as a bare number. A wrong name sends the reader off to fix
    /// something that is not broken, which is worse than no name at all - the same trap that made
    /// three invented <c>FaServerStatus</c> values point at the wrong SINTRAN errors until 2026-08-07.
    /// Add a name here when a capture proves one, not before.
    /// </remarks>
    public static class FaSintranError
    {
        /// <summary>
        /// Appends the error's meaning to a message, when the number is one we have measured.
        /// </summary>
        /// <param name="status">
        /// The SINTRAN III error number, as carried on the wire in decimal.
        /// </param>
        /// <returns>
        /// A parenthesised description, or an empty string when the number has no confirmed meaning.
        /// </returns>
        public static string Describe(ushort status)
        {
            switch (status)
            {
                // 022 octal. VERIFIED 2026-12-06: a read of RCVER:DATA;2 on D100, a version made by
                // CREATE-FILE and never written. The open and the file information were accepted; the
                // refusal answered the request for block 0. That file's object entry, in the file
                // information reply, says 0 pages in file and file pointer 0, where an empty file
                // that reads (RONNY-R:TXT) says 1 page. The name is the SINTRAN III Users Guide's
                // (ND-60.050.06) for 022; the object entry layout is the System Supervisor's
                // (ND-30.003.007, appendix F).
                case 18:
                    return " (No such page)";

                // 047 octal. VERIFIED: a push to "(NOUSR)A:T" against D100.
                case 39:
                    return " (No such user name in main directory)";

                // 056 octal. VERIFIED: a read of a file that does not exist, and the same number
                // FaServerStatus has recorded from the 2026-08-04 captures.
                case 46:
                    return " (No such file name)";

                // 060 octal. From the 2026-07-29 access capture.
                case 48:
                    return " (Wrong password)";

                // 076 octal. VERIFIED 2026-08-18: the sync daemon issued a CREATE for a file that
                // was already on D100 - it creates rather than overwrites when its ledger has never
                // carried the file - and this came back. The name is the whole explanation: a
                // create refuses an existing file, it is not about access. A read-only file was in
                // the same test, which is why the access was suspected first; re-pushing an
                // existing file with NORMAL access as an overwrite succeeded, which cleared it.
                case 62:
                    return " (File already exists)";

                // 077 octal. MEASURED 2026-12-12 on a private D100 copy: xmsg-sync's create of a
                // second new file for user SYSTEM was refused with it, every time, after the first
                // had been created. The name is the SINTRAN III Monitor Calls table of file system
                // errors (ND-860228-2, 077 = 063).
                case 63:
                    return " (Attempt to create too many files)";

                // 111 octal. MEASURED 2026-12-12 on a private D100 copy: logged in as SYSTEM, a read
                // through *FA-SERVER of another user's file whose public access is NONE was refused
                // with it on the open. SYSTEM does not override the read right here, as at the
                // terminal (NOT READ ACCESS).
                case 73:
                    return " (Not read access)";

                // 113 octal. MEASURED 2026-12-12, the same copy and file: SYSTEM replacing it through
                // *FA-SERVER was refused with it on the open.
                case 75:
                    return " (Not read and write access)";

                // 141 octal. MEASURED 2026-12-12 on a private D100 copy: a create through *FA-SERVER
                // on a pack entered and then write-protected (RetroCore's SMD model, a read-only
                // mount) was refused with it on the open; the terminal printed TRANSFER ERROR for
                // the same create. RetroIO's own file server sends the same number for a write to a
                // read-only pack (FaServerStatus.StoreError, FaPackSet).
                case 97:
                    return " (Transfer error)";

                // Ends a directory walk rather than reporting a fault.
                case 197:
                    return " (End of directory)";

                default:
                    // C7 (Ronny, 2026-12-12): ND's words from NDIX's systemerrors.h (SintranErrors), which agrees with
                    // every measured name above except 197. Marked, because no machine has sent it to us yet.
                    if (SintranErrors.IsMeaningful(status))
                    {
                        string text = SintranErrors.Describe(status);
                        return " (" + text.Substring(0, 1) + text.Substring(1).ToLowerInvariant()
                            + " - ND's text from NDIX's table, not seen from a machine yet)";
                    }

                    return " (not in SINTRAN's error table)";
            }
        }
    }
}
