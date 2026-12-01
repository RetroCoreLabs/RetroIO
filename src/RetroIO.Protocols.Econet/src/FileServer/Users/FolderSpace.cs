//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using RetroIO.Protocols.Econet.FileServer.Metadata;
using RetroIO.Protocols.Econet.Protocol.FileServer;
using RetroIO.Storage.Core;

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

    /// <summary>
    /// The largest folder Level 3 makes: MAXDIR (Uade02), the high byte of the end of a folder of 255
    /// entries plus one, times 256, which is 0x1A00 bytes.
    /// </summary>
    public const int LargestFolder = 0x1A00;

    private const int HeaderSize = 17;
    private const int EntrySize = 26;
    private const int BlockSize = 256;

    /// <summary>
    /// How many entries a folder of <paramref name="size"/> bytes holds besides the parent entry: the
    /// whole entries between the header and the trailing sequence number, less the parent entry MAKDIR
    /// puts first (Uade0E, "Make dummy unchained first entry for parent ptr").
    /// </summary>
    /// <param name="size">
    /// The folder's size in bytes, as MAKDIR, FORMAT or CHZSZE left it.
    /// </param>
    /// <returns>
    /// The number of entries; 18 for a 512-byte folder.
    /// </returns>
    public static int EntriesThatFit(int size)
    {
        return ((size - HeaderSize - 1) / EntrySize) - 1;
    }

    /// <summary>
    /// The size a full folder grows to when an entry is added, as CHZSZE (Uade0EA) and FORMAT (Uade0E)
    /// do it, or -1 when it may not grow.
    /// </summary>
    /// <remarks>
    /// CHZSZE takes the folder's whole blocks and adds one (DIRTMP := blocks * BLKSZE + BLKSZE). More
    /// than MAXDIR is DRERRM 0xB3 "Dir. full". MAPMAN.CHANGESIZE makes the folder that big, then FORMAT
    /// puts a free entry at every 26 bytes from the old trailing sequence number (CRNTEN := size - 1)
    /// while the entry ends before the new last byte (DIRTMP := size - DRENSZ - 1), and cuts the
    /// folder to the end of the last one plus the trailing sequence number with a second
    /// MAPMAN.CHANGESIZE. The blocks of the folder are its size rounded up to a whole block, as the
    /// disc map keeps whole blocks (SINSZE gives them in ARGE).
    /// </remarks>
    /// <param name="size">
    /// The folder's size now.
    /// </param>
    /// <returns>
    /// The size after FORMAT, or -1 for DRERRM.
    /// </returns>
    public static int GrownSize(int size)
    {
        int asked = TemporarySize(size);
        if (asked > LargestFolder)
            return -1;

        // FORMAT: entries at size - 1, size - 1 + 26, ... while each start is at most asked - 27.
        int entries = ((asked - EntrySize - size) / EntrySize) + 1;
        return size + (entries * EntrySize);
    }

    /// <summary>
    /// The size CHZSZE asks MAPMAN.CHANGESIZE for before FORMAT cuts the folder: its whole blocks plus one.
    /// </summary>
    /// <param name="size">
    /// The folder's size now.
    /// </param>
    /// <returns>
    /// The size in bytes.
    /// </returns>
    public static int TemporarySize(int size)
    {
        int blocks = (size + BlockSize - 1) / BlockSize;
        return (blocks * BlockSize) + BlockSize;
    }

    /// <summary>
    /// Makes room for one new entry in a folder, as Level 3 RETAIN (Uade0EA) does when the folder has
    /// no free entry left: CHZSZE grows it and both of its size changes are charged to the user of the
    /// call (JUSINF in Uade03). A folder with a free entry and a folder with no stored size take
    /// nothing. A folder of 255 entries takes no more.
    /// </summary>
    /// <param name="context">
    /// The file server context.
    /// </param>
    /// <param name="caller">
    /// Who reads and writes the folder's stored size.
    /// </param>
    /// <param name="folderPath">
    /// The host path of the folder the entry goes into.
    /// </param>
    /// <param name="userId">
    /// The user of the call, who is charged.
    /// </param>
    /// <returns>
    /// 0 when there is room; 0xB3 "Dir. full" when the folder is as big as Level 3 makes one; or 0x5C
    /// "Insufficient space" when the user's space is too small for the growth.
    /// </returns>
    public static byte MakeRoomForEntry(FileServerContext context, ISecurityContext caller, string folderPath, Guid userId)
    {
        // No Level 3 folder holds more than 255 entries (MAXDIR, Uade02), so the 256th is 0xB3 "Dir.
        // full". This also holds for a folder made outside the Econet file server.
        int entries = CatalogueEnumerator.CountEntries(context.FileSystem, caller, folderPath);
        if (entries >= CatalogueEnumerator.MostEntries)
            return FileServerErrors.DirFull;

        // A folder made outside the Econet file server has no stored size and is left out of the
        // space rules on purpose (decided by Ronny, 2026-12-01, BUGS.md).
        int size = AcornAttributeStore.ReadFolderSize(context.FileSystem, caller, folderPath);
        if (size <= 0)
            return 0;

        if (entries < EntriesThatFit(size))
            return 0;

        int grown = GrownSize(size);
        if (grown < 0)
            return FileServerErrors.DirFull;

        // CHZSZE: the first MAPMAN.CHANGESIZE must fit whole; 5C when it does not, and nothing changes.
        int asked = TemporarySize(size);
        if (!context.Users.TryChangeSpace(userId, size, asked))
            return FileServerErrors.InsufficientSpace;

        // FORMAT's MAPMAN.CHANGESIZE makes it smaller, which always fits.
        context.Users.TryChangeSpace(userId, asked, grown);
        AcornAttributeStore.WriteFolderSize(context.FileSystem, caller, folderPath, grown);
        return 0;
    }

    /// <summary>
    /// The text Level 3's ERRTAB gives an error <see cref="MakeRoomForEntry"/> returns.
    /// </summary>
    /// <param name="error">
    /// 0xB3 or 0x5C.
    /// </param>
    /// <returns>
    /// "Dir. full" or "Insufficient space".
    /// </returns>
    public static string ErrorText(byte error)
    {
        return error == FileServerErrors.DirFull ? "Dir. full" : "Insufficient space";
    }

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
