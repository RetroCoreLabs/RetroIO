//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

namespace RetroIO.Protocols.Econet.FileServer.Users;

/// <summary>
/// What a new folder costs of its maker's space on Acorn's Level 3 file server.
/// </summary>
/// <remarks>
/// <para>
/// Level 3 1.33 source: <c>*CDIR</c> asks for a folder of 2 blocks (CDIR in Uade17A, "LDAIM 2 ;size of
/// directory"); function 27 takes the number of blocks from its first byte (CDIRFN). MAKDIR (Uade0E)
/// takes that many 256-byte blocks from the maker's space with MAPMAN.CREATESPACE, which answers 0x5C
/// "Insufficient space" when they do not fit (MPCRSP, Uade10). FORMAT (Uade0E) then fills the folder
/// with as many free entries as fit and cuts it to exactly the header, the entries and the trailing
/// sequence number with MAPMAN.CHANGESIZE, which gives the rest back.
/// </para>
/// <para>
/// The folder layout (Uade02): a 17-byte header (DRFRST 2, DRSQNO 1, DRNAME 10, DRFREE 2, DRENTS 2),
/// entries of 26 bytes (DRENSZ: link 2, name 10, load 4, exec 4, access 1, date 2, SIN 3), the first
/// of which holds the parent, and one trailing sequence number byte. So a 2-block folder is
/// 17 + 19 * 26 + 1 = 512 bytes and a 1-block folder 17 + 9 * 26 + 1 = 252 bytes.
/// </para>
/// </remarks>
public static class FolderSpace
{
    /// <summary>
    /// The blocks <c>*CDIR</c> asks for (CDIR in Uade17A).
    /// </summary>
    public const int CdirBlocks = 2;

    /// <summary>
    /// The most blocks function 27 may ask for: the high byte of MAXDIR plus one, 26 (CDIRFN in
    /// Uade17A refuses 0 and anything above).
    /// </summary>
    public const int MostBlocks = 26;

    private const int HeaderSize = 17;
    private const int EntrySize = 26;

    /// <summary>
    /// Tells whether Level 3 accepts a folder of this many blocks (CDIRFN: not 0, not above 26).
    /// </summary>
    /// <param name="blocks">
    /// The blocks asked for.
    /// </param>
    /// <returns>
    /// True for 1 to 26.
    /// </returns>
    public static bool IsLevel3Size(int blocks) => blocks >= 1 && blocks <= MostBlocks;

    /// <summary>
    /// The size of a new folder of <paramref name="blocks"/> blocks after FORMAT (Uade0E) has cut it:
    /// the header, the parent entry and every free entry that fits, and the trailing sequence number.
    /// </summary>
    /// <param name="blocks">
    /// The blocks asked for, 1 to 26.
    /// </param>
    /// <returns>
    /// The size in bytes.
    /// </returns>
    public static int FormattedSize(int blocks)
    {
        if (!IsLevel3Size(blocks))
            throw new ArgumentOutOfRangeException(nameof(blocks), blocks, "Level 3 makes folders of 1 to 26 blocks only.");

        // FORMAT: DIRTMP := DIRSTA + size - DRENSZ - 1, then an entry is put on the free chain at every
        // DRENSZ step from DRSTAR + DRENSZ while it is not past DIRTMP. The parent entry at DRSTAR is
        // the first. The size is then the end of the last entry plus the trailing sequence number.
        int requested = blocks * 256;
        int lastStart = requested - EntrySize - 1;
        int entries = ((lastStart - HeaderSize) / EntrySize) + 1;
        return HeaderSize + (entries * EntrySize) + 1;
    }

    /// <summary>
    /// Takes a new folder's space from its maker as MAKDIR and FORMAT (Uade0E) do: all the blocks
    /// asked for must fit, then only the formatted size is kept.
    /// </summary>
    /// <param name="users">
    /// The user store.
    /// </param>
    /// <param name="userId">
    /// The user who makes the folder (MAKDIR passes the call's user info, JUSING in Uade0E).
    /// </param>
    /// <param name="blocks">
    /// The blocks asked for, 1 to 26.
    /// </param>
    /// <param name="size">
    /// Receives the bytes the folder took.
    /// </param>
    /// <returns>
    /// True when taken; false when the blocks do not fit (0x5C "Insufficient space"), and nothing is taken.
    /// </returns>
    public static bool TryTakeForNewFolder(EconetUserDirectory users, Guid userId, int blocks, out int size)
    {
        size = 0;
        int requested = blocks * 256;
        if (!users.TryTakeSpace(userId, requested))
            return false;

        size = FormattedSize(blocks);
        users.TryChangeSpace(userId, requested, size);
        return true;
    }
}
