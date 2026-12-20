//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace RetroIO.Protocols.Tnfs.Common;

/// <summary>
/// The outcome of one <see cref="TnfsTcpMessageReader"/> read.
/// </summary>
/// <param name="Result">
/// <see cref="TnfsFrameResult.Complete"/> when <paramref name="Message"/> holds one whole message;
/// <see cref="TnfsFrameResult.TooLarge"/> or <see cref="TnfsFrameResult.UnknownCommand"/> when the
/// stream cannot be followed further; <see cref="TnfsFrameResult.NeedMore"/> when the stream ended
/// (see <paramref name="EndOfStream"/>).
/// </param>
/// <param name="Message">
/// The message's bytes; for <see cref="TnfsFrameResult.TooLarge"/> and
/// <see cref="TnfsFrameResult.UnknownCommand"/>, the bytes received that could not be measured.
/// They stay valid only until the next read on the same reader.
/// </param>
/// <param name="EndOfStream">
/// True when the other side closed the stream before a whole message arrived.
/// </param>
public readonly record struct TnfsTcpRead(TnfsFrameResult Result, ReadOnlyMemory<byte> Message, bool EndOfStream);

/// <summary>
/// Reads whole TNFS messages, one at a time, from a TCP stream that carries them with no length in
/// front. The server reads requests with it and the client reads replies with it.
/// </summary>
/// <remarks>
/// One stream read may bring part of a message or several messages; bytes past the end of the
/// message handed out are kept for the next read. Where a message ends is decided by
/// <see cref="TnfsTcpFraming"/>.
/// </remarks>
public sealed class TnfsTcpMessageReader
{
    private readonly bool _requests;
    private readonly int _maxLength;
    private readonly byte[] _buffer;
    private int _count;
    private int _consumed;

    /// <summary>
    /// Initializes a new instance of the <see cref="TnfsTcpMessageReader"/> class.
    /// </summary>
    /// <param name="requests">
    /// True to read client requests (the server side), false to read server replies (the client side).
    /// </param>
    /// <param name="maxLength">
    /// The longest message allowed. Use <see cref="TnfsTcpFraming.MaxRequestLength"/> for requests and
    /// <see cref="TnfsTcpFraming.MaxTcpReplyLength"/> for replies.
    /// </param>
    public TnfsTcpMessageReader(bool requests, int maxLength)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxLength, Protocol.TnfsConstants.TNFS_HEADERSZ + 1);
        _requests = requests;
        _maxLength = maxLength;
        _buffer = new byte[maxLength];
    }

    /// <summary>
    /// Gets the number of bytes received and not yet handed out as a message.
    /// </summary>
    public int Buffered => _count - _consumed;

    /// <summary>
    /// Reads the next whole message.
    /// </summary>
    /// <param name="stream">
    /// The stream to read from.
    /// </param>
    /// <param name="cancellationToken">
    /// Stops the wait.
    /// </param>
    /// <returns>
    /// The outcome; see <see cref="TnfsTcpRead"/>.
    /// </returns>
    public async ValueTask<TnfsTcpRead> ReadAsync(Stream stream, CancellationToken cancellationToken)
    {
        while (true)
        {
            TnfsFrameResult result = Measure(out int length);
            if (result != TnfsFrameResult.NeedMore)
                return Take(result, length);

            Compact();
            int read = await stream.ReadAsync(_buffer.AsMemory(_count, _buffer.Length - _count), cancellationToken).ConfigureAwait(false);
            if (read <= 0)
                return new TnfsTcpRead(TnfsFrameResult.NeedMore, ReadOnlyMemory<byte>.Empty, true);
            _count += read;
        }
    }

    /// <summary>
    /// Reads the next whole message, blocking the calling thread.
    /// </summary>
    /// <param name="stream">
    /// The stream to read from. Its read time-out, if any, applies to each read.
    /// </param>
    /// <returns>
    /// The outcome; see <see cref="TnfsTcpRead"/>.
    /// </returns>
    public TnfsTcpRead Read(Stream stream)
    {
        while (true)
        {
            TnfsFrameResult result = Measure(out int length);
            if (result != TnfsFrameResult.NeedMore)
                return Take(result, length);

            Compact();
            int read = stream.Read(_buffer, _count, _buffer.Length - _count);
            if (read <= 0)
                return new TnfsTcpRead(TnfsFrameResult.NeedMore, ReadOnlyMemory<byte>.Empty, true);
            _count += read;
        }
    }

    /// <summary>
    /// Forgets every byte received and not yet handed out. The client calls this before it sends a
    /// new request after a failed exchange, so a late reply to an old request is not read as the
    /// answer to the new one.
    /// </summary>
    public void Clear()
    {
        _count = 0;
        _consumed = 0;
    }

    private TnfsFrameResult Measure(out int length)
    {
        ReadOnlySpan<byte> pending = _buffer.AsSpan(_consumed, _count - _consumed);
        return _requests
            ? TnfsTcpFraming.MeasureRequest(pending, _maxLength, out length)
            : TnfsTcpFraming.MeasureReply(pending, _maxLength, out length);
    }

    private TnfsTcpRead Take(TnfsFrameResult result, int length)
    {
        // A message that cannot be measured is handed back as the bytes received so far, so the caller
        // can name its command; the stream cannot be followed past it.
        if (result != TnfsFrameResult.Complete)
            return new TnfsTcpRead(result, _buffer.AsMemory(_consumed, _count - _consumed), false);

        int start = _consumed;
        _consumed += length;
        return new TnfsTcpRead(result, _buffer.AsMemory(start, length), false);
    }

    private void Compact()
    {
        if (_consumed == 0)
            return;
        int left = _count - _consumed;
        if (left > 0)
            Buffer.BlockCopy(_buffer, _consumed, _buffer, 0, left);
        _count = left;
        _consumed = 0;
    }
}
