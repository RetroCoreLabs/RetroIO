//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Buffers.Binary;
using RetroIO.Protocols.Tnfs.Protocol;

namespace RetroIO.Protocols.Tnfs.Common;

/// <summary>
/// What <see cref="TnfsTcpFraming"/> found when it measured the start of a TCP byte stream.
/// </summary>
public enum TnfsFrameResult
{
    /// <summary>
    /// The bytes hold one whole message; its length is returned.
    /// </summary>
    Complete,

    /// <summary>
    /// The bytes are the start of a message, but more bytes must arrive before its end is known.
    /// </summary>
    NeedMore,

    /// <summary>
    /// The message's own fields say it is longer than the limit given (or a string runs past the
    /// limit without its NUL). The stream cannot be followed further.
    /// </summary>
    TooLarge,

    /// <summary>
    /// The command byte names a command whose layout is not known, so the end of the message
    /// cannot be found. The stream cannot be followed further.
    /// </summary>
    UnknownCommand,
}

/// <summary>
/// Finds where one TNFS message ends in a TCP byte stream, from the message's own bytes.
/// </summary>
/// <remarks>
/// <para>
/// TNFS over TCP carries the same bytes as a UDP datagram, with nothing in front: no length prefix
/// (TNFS protocol text, "Each datagram has a header. The header is formatted the same way for all
/// datagrams"; the reference daemon tnfsd sends a reply with one send() of the UDP bytes in
/// datagram.c tnfs_send, and the FujiNet client writes the raw packet in tnfslib.cpp
/// _tnfs_tcp_send). TCP keeps no message edges, so a reader can get half a message, or two
/// messages, in one read. The end of each message is therefore worked out here, per command, from
/// the layout the protocol text gives for it.
/// </para>
/// <para>
/// Header: connection ID (2, little-endian), sequence number (1), command (1). A reply adds a status
/// byte, then the command's data.
/// </para>
/// <para>
/// Cases where the bytes alone do not settle the length, and the choice made (each also listed in
/// the RetroCommander BUGS.md entry on TNFS over TCP):
/// </para>
/// <list type="bullet">
/// <item><description>MOUNT request: the text gives three NUL-ended strings (path, user, password),
/// and our client and the FujiNet client always send all three. tnfsd also accepts a request that
/// has only the path. <see cref="MeasureRequest"/> still waits for the missing strings; see
/// <see cref="MeasureShortRequest"/> for how the server takes such a request.</description></item>
/// <item><description>OPENDIRX request: the text gives a pattern and a path, both NUL-ended. tnfsd
/// (directory.c tnfs_opendirx) and our server also take a request with the path only, handled the same
/// way as the short MOUNT.</description></item>
/// <item><description>A failed MOUNT reply: the text's example and tnfsd (session.c) both carry the
/// two version bytes after the status, so two bytes are expected.</description></item>
/// <item><description>EAGAIN: the text says a 16-bit back-off time follows; tnfsd can send EAGAIN
/// with nothing after it (errortable.c maps errno EAGAIN, tnfs_send sends no data). tnfsd is followed:
/// no bytes after an error status, apart from MOUNT.</description></item>
/// <item><description>STAT reply: the text lists a user and a group string of "0 or more bytes"
/// after the 22 fixed bytes; tnfsd sends exactly 22 bytes (tnfs_file.h TNFS_STAT_SIZE 0x16), and so
/// does our server. 22 bytes are expected.</description></item>
/// <item><description>LSEEK reply: the text adds the new position only for protocol versions above
/// 1.0; tnfsd always sends it. Four bytes are expected.</description></item>
/// <item><description>A command not in the text (or the old OPEN, 0x20, whose layout the text does
/// not give): <see cref="TnfsFrameResult.UnknownCommand"/>.</description></item>
/// </list>
/// </remarks>
public static class TnfsTcpFraming
{
    /// <summary>
    /// The longest reply a client accepts over TCP: header, status, a 16-bit count, then up to 64K of
    /// READ data (TNFS protocol text, READ: "a READ operation can return blocks of up to 64K").
    /// </summary>
    public const int MaxTcpReplyLength = TnfsConstants.TNFS_HEADERSZ + 1 + 2 + ushort.MaxValue;

    /// <summary>
    /// The longest request a server accepts, the reference daemon's receive buffer (tnfsd config.h
    /// MAXMSGSZ, read in one recv() of that size by datagram.c tnfs_handle_tcpmsg).
    /// </summary>
    public const int MaxRequestLength = TnfsConstants.MAXMSGSZ;

    /// <summary>
    /// How long the server waits for more bytes before it takes a request that may have left out its last
    /// strings (<see cref="MeasureShortRequest"/>). Our own choice: tnfsd does not wait at all, and so
    /// misreads a request that TCP delivers in two parts.
    /// </summary>
    public static readonly TimeSpan ShortRequestQuietTime = TimeSpan.FromMilliseconds(500);

    private const int Header = TnfsConstants.TNFS_HEADERSZ;

    /// <summary>
    /// Measures the client request at the start of <paramref name="buffered"/>.
    /// </summary>
    /// <param name="buffered">
    /// The bytes received so far, starting at the first byte of a request.
    /// </param>
    /// <param name="maxLength">
    /// The longest request allowed.
    /// </param>
    /// <param name="length">
    /// Receives the request's length when the result is <see cref="TnfsFrameResult.Complete"/>, otherwise 0.
    /// </param>
    /// <returns>
    /// What was found.
    /// </returns>
    public static TnfsFrameResult MeasureRequest(ReadOnlySpan<byte> buffered, int maxLength, out int length)
    {
        length = 0;
        if (buffered.Length < Header)
            return TnfsFrameResult.NeedMore;

        int pos = Header;
        TnfsFrameResult result;
        switch (buffered[3])
        {
            // Header only.
            case 0x01: // UMOUNT
            case 0x30: // SIZE
            case 0x31: // FREE
                break;

            // Version (2), then path, user and password, each NUL-ended.
            case 0x00: // MOUNT
                pos += 2;
                result = SkipStrings(buffered, maxLength, ref pos, 3);
                if (result != TnfsFrameResult.Complete)
                    return result;
                break;

            // One NUL-ended path.
            case 0x10: // OPENDIR
            case 0x13: // MKDIR
            case 0x14: // RMDIR
            case 0x24: // STAT
            case 0x26: // UNLINK
                result = SkipStrings(buffered, maxLength, ref pos, 1);
                if (result != TnfsFrameResult.Complete)
                    return result;
                break;

            // One handle byte.
            case 0x11: // READDIR
            case 0x12: // CLOSEDIR
            case 0x15: // TELLDIR
            case 0x23: // CLOSE
                pos += 1;
                break;

            case 0x16: // SEEKDIR: handle (1), position (4)
                pos += 5;
                break;

            case 0x17: // OPENDIRX: options (1), sort (1), max results (2), pattern, path
                pos += 4;
                result = SkipStrings(buffered, maxLength, ref pos, 2);
                if (result != TnfsFrameResult.Complete)
                    return result;
                break;

            case 0x18: // READDIRX: handle (1), count wanted (1)
                pos += 2;
                break;

            case 0x21: // READ: handle (1), size wanted (2)
                pos += 3;
                break;

            case 0x22: // WRITE: handle (1), size (2), then that many bytes of data
                if (buffered.Length < Header + 3)
                    return Need(Header + 3, maxLength);
                pos += 3 + BinaryPrimitives.ReadUInt16LittleEndian(buffered.Slice(Header + 1, 2));
                break;

            case 0x25: // LSEEK: handle (1), type (1), position (4)
                pos += 6;
                break;

            case 0x27: // CHMOD: mode (2), path
                pos += 2;
                result = SkipStrings(buffered, maxLength, ref pos, 1);
                if (result != TnfsFrameResult.Complete)
                    return result;
                break;

            case 0x28: // RENAME: source path, destination path
                result = SkipStrings(buffered, maxLength, ref pos, 2);
                if (result != TnfsFrameResult.Complete)
                    return result;
                break;

            case 0x29: // OPEN: flags (2), mode (2), path
                pos += 4;
                result = SkipStrings(buffered, maxLength, ref pos, 1);
                if (result != TnfsFrameResult.Complete)
                    return result;
                break;

            default:
                return TnfsFrameResult.UnknownCommand;
        }

        return Finish(buffered, maxLength, pos, out length);
    }

    /// <summary>
    /// Checks whether the bytes received so far are a whole MOUNT or OPENDIRX request that leaves out its
    /// last strings: MOUNT with the path, or the path and the user, and OPENDIRX with the path and no
    /// pattern. tnfsd accepts these, since it takes each read from the socket as one request (datagram.c
    /// tnfs_handle_tcpmsg). The bytes cannot tell such a request from a longer one still on its way, so it
    /// may be taken only when nothing more has come for <see cref="ShortRequestQuietTime"/>.
    /// </summary>
    /// <param name="buffered">
    /// The bytes received so far, starting at the first byte of a request that
    /// <see cref="MeasureRequest"/> says needs more.
    /// </param>
    /// <returns>
    /// True when all the bytes together can be such a request.
    /// </returns>
    public static bool MeasureShortRequest(ReadOnlySpan<byte> buffered)
    {
        if (buffered.Length < Header)
            return false;

        int strings;
        switch (buffered[3])
        {
            case 0x00: // MOUNT: version (2), then the strings
                strings = Header + 2;
                break;
            case 0x17: // OPENDIRX: options (1), sort (1), max results (2), then the strings
                strings = Header + 4;
                break;
            default:
                return false;
        }

        // At least one string, and the last one received has its NUL.
        return buffered.Length > strings && buffered[^1] == 0;
    }

    /// <summary>
    /// Measures the server reply at the start of <paramref name="buffered"/>.
    /// </summary>
    /// <param name="buffered">
    /// The bytes received so far, starting at the first byte of a reply.
    /// </param>
    /// <param name="maxLength">
    /// The longest reply allowed.
    /// </param>
    /// <param name="length">
    /// Receives the reply's length when the result is <see cref="TnfsFrameResult.Complete"/>, otherwise 0.
    /// </param>
    /// <returns>
    /// What was found.
    /// </returns>
    public static TnfsFrameResult MeasureReply(ReadOnlySpan<byte> buffered, int maxLength, out int length)
    {
        length = 0;
        if (buffered.Length < Header + 1)
            return Need(Header + 1, maxLength);

        byte command = buffered[3];
        byte status = buffered[Header];
        int pos = Header + 1;

        if (status != 0)
        {
            // An error reply is the header and the status, except MOUNT, whose error reply also
            // carries the server's version (text example "0x0000 0x00 0x00 0x1F 0x05 0x03"; tnfsd
            // session.c sends 2 bytes). See the class remarks for EAGAIN.
            if (command == 0x00)
                pos += 2;
            return Finish(buffered, maxLength, pos, out length);
        }

        TnfsFrameResult result;
        switch (command)
        {
            // Status only.
            case 0x01: // UMOUNT
            case 0x12: // CLOSEDIR
            case 0x13: // MKDIR
            case 0x14: // RMDIR
            case 0x16: // SEEKDIR
            case 0x23: // CLOSE
            case 0x26: // UNLINK
            case 0x27: // CHMOD
            case 0x28: // RENAME
                break;

            case 0x00: // MOUNT: version (2), minimum retry time (2)
                pos += 4;
                break;

            case 0x10: // OPENDIR: handle (1)
            case 0x29: // OPEN: handle (1)
                pos += 1;
                break;

            case 0x11: // READDIR: one NUL-ended name
                result = SkipStrings(buffered, maxLength, ref pos, 1);
                if (result != TnfsFrameResult.Complete)
                    return result;
                break;

            case 0x15: // TELLDIR: position (4)
            case 0x25: // LSEEK: new position (4), see the class remarks
            case 0x30: // SIZE: kilobytes (4)
            case 0x31: // FREE: kilobytes (4)
                pos += 4;
                break;

            case 0x17: // OPENDIRX: handle (1), entries found (2)
                pos += 3;
                break;

            case 0x18: // READDIRX: count (1), status (1), dirpos (2), then count entries
                {
                    if (buffered.Length < pos + 1)
                        return Need(pos + 1, maxLength);
                    int count = buffered[pos];
                    pos += 4;
                    for (int i = 0; i < count; i++)
                    {
                        // flags (1), size (4), mtime (4), ctime (4), NUL-ended name
                        pos += 13;
                        result = SkipStrings(buffered, maxLength, ref pos, 1);
                        if (result != TnfsFrameResult.Complete)
                            return result;
                    }
                    break;
                }

            case 0x21: // READ: count (2), then that many bytes of data
                if (buffered.Length < pos + 2)
                    return Need(pos + 2, maxLength);
                pos += 2 + BinaryPrimitives.ReadUInt16LittleEndian(buffered.Slice(pos, 2));
                break;

            case 0x22: // WRITE: count written (2)
                pos += 2;
                break;

            case 0x24: // STAT: 22 fixed bytes, see the class remarks
                pos += TnfsConstants.TNFS_STAT_SIZE;
                break;

            default:
                return TnfsFrameResult.UnknownCommand;
        }

        return Finish(buffered, maxLength, pos, out length);
    }

    /// <summary>
    /// Moves <paramref name="pos"/> past <paramref name="count"/> NUL-ended strings.
    /// </summary>
    private static TnfsFrameResult SkipStrings(ReadOnlySpan<byte> buffered, int maxLength, ref int pos, int count)
    {
        for (int i = 0; i < count; i++)
        {
            if (pos >= maxLength)
                return TnfsFrameResult.TooLarge;
            if (pos >= buffered.Length)
                return TnfsFrameResult.NeedMore;

            int end = Math.Min(buffered.Length, maxLength);
            int nul = buffered.Slice(pos, end - pos).IndexOf((byte)0);
            if (nul < 0)
                return end >= maxLength ? TnfsFrameResult.TooLarge : TnfsFrameResult.NeedMore;
            pos += nul + 1;
        }

        return TnfsFrameResult.Complete;
    }

    private static TnfsFrameResult Need(int needed, int maxLength)
    {
        return needed > maxLength ? TnfsFrameResult.TooLarge : TnfsFrameResult.NeedMore;
    }

    private static TnfsFrameResult Finish(ReadOnlySpan<byte> buffered, int maxLength, int pos, out int length)
    {
        length = 0;
        if (pos > maxLength)
            return TnfsFrameResult.TooLarge;
        if (buffered.Length < pos)
            return TnfsFrameResult.NeedMore;
        length = pos;
        return TnfsFrameResult.Complete;
    }
}
