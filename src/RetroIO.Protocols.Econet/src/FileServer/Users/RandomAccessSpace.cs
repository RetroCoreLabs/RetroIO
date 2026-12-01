//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

namespace RetroIO.Protocols.Econet.FileServer.Users;

/// <summary>
/// The user space a file open for update holds, as Acorn's Level 3 file server keeps it in the
/// file's random access table entry (RTFSZE, the size of the file's disc chain).
/// </summary>
/// <remarks>
/// <para>
/// Level 3 1.33 source: a file made by an open (FICRFL in Uade18) starts with FIFLSZ, 0x400 bytes,
/// taken from the user's space. A write past that size grows it (RDEXSZ in Rman04): to the end of
/// the write rounded up to a whole 256-byte block, plus 1024 bytes. Setting the pointer past the size
/// of a file open for update grows it to exactly the pointer (RDSTAR in Rman02), and setting the
/// extent makes it exactly the new extent. Closing the file makes it exactly its high water mark,
/// the length written (RDSFSZ in Rman01), which gives the rest back. Every change goes through
/// MAPMAN.CHANGESIZE (MPCHSZ in Uade10A), which refuses with 0x5C "Insufficient space" when the
/// user's space is too small.
/// </para>
/// <para>
/// The user charged is the user of the call (JUSINF in Uade03 passes the call's user info). All calls
/// on a handle come from the station that opened it, and a station has one user until it logs off,
/// which closes its files, so the user is taken once, when the file is opened.
/// </para>
/// </remarks>
public sealed class RandomAccessSpace
{
    /// <summary>
    /// The size a file made by an open starts with: Level 3 FIFLSZ, 0x400 bytes (Uade02).
    /// </summary>
    public const long NewFileSize = 0x400;

    // The largest size Level 3 can hold: three bytes (NEWFSZ, Uade02).
    private const long LargestSize = 0xFFFFFF;

    private readonly EconetUserDirectory _users;
    private readonly Guid _userId;

    /// <summary>
    /// Creates the record for a file that already holds <paramref name="size"/> bytes of the user's space.
    /// </summary>
    /// <param name="users">
    /// The user store the space is kept in.
    /// </param>
    /// <param name="userId">
    /// The user charged.
    /// </param>
    /// <param name="size">
    /// The size the file holds now.
    /// </param>
    public RandomAccessSpace(EconetUserDirectory users, Guid userId, long size)
    {
        _users = users;
        _userId = userId;
        Size = size;
    }

    /// <summary>
    /// Gets the size the file holds of the user's space (Level 3 RTFSZE).
    /// </summary>
    public long Size { get; private set; }

    /// <summary>
    /// Makes the file hold exactly <paramref name="newSize"/> bytes (MPCHSZ).
    /// </summary>
    /// <param name="newSize">
    /// The new size.
    /// </param>
    /// <returns>
    /// True when done; false when the user's space is too small (0x5C "Insufficient space").
    /// </returns>
    public bool TryChangeSize(long newSize)
    {
        if (newSize == Size)
            return true;

        if (!_users.TryChangeSpace(_userId, Size, newSize))
            return false;

        Size = newSize;
        return true;
    }

    /// <summary>
    /// Grows the file when a write of <paramref name="count"/> bytes at <paramref name="position"/>
    /// goes past its size, as Level 3 RDEXSZ (Rman04) does. A write inside the size takes nothing.
    /// </summary>
    /// <param name="position">
    /// Where the write starts (Level 3 RTCSFP, the pointer).
    /// </param>
    /// <param name="count">
    /// How many bytes are written.
    /// </param>
    /// <returns>
    /// True when the write fits or the file grew; false when the user's space is too small.
    /// </returns>
    public bool TryGrowForWrite(long position, long count)
    {
        // RDBLFT (Rman04) and RDCKSP (Rman02A): only a write that reaches past RTFSZE extends the file.
        if (position + count <= Size)
            return true;

        return TryChangeSize(GrownSize(position, count));
    }

    /// <summary>
    /// The size Level 3 RDEXSZ (Rman04) asks for when a write goes past the end: the end of the write
    /// rounded up to a whole 256-byte block, plus 1024 bytes, or 0xFFFFFF once the end reaches the
    /// top 64 KB of the three-byte range.
    /// </summary>
    /// <param name="position">
    /// Where the write starts.
    /// </param>
    /// <param name="count">
    /// How many bytes are written.
    /// </param>
    /// <returns>
    /// The new size.
    /// </returns>
    public static long GrownSize(long position, long count)
    {
        long end = position + count;

        // "Unless reaching 24 bits": with the top byte at FF it goes straight to the largest size.
        if ((end >> 16) >= 0xFF)
            return LargestSize;

        // "Add 255 to round up ... Add extra 1K": the carry out of the low byte goes into the middle
        // byte with 4 more, and the low byte is cleared.
        return ((end + 0xFF) & ~0xFFL) + 0x400;
    }
}
