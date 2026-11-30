//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.IO;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace RetroIO.Protocols.Xmsg.Hosting.Tests
{
    /// <summary>
    /// Two streams joined like the two ends of a serial cable: what one end writes, the other
    /// end reads. A stand-in for a serial port in tests, so no real port is ever opened.
    /// </summary>
    internal sealed class CrossedStreams
    {
        /// <summary>
        /// Makes the pair.
        /// </summary>
        public CrossedStreams()
        {
            Channel<byte[]> aToB = Channel.CreateUnbounded<byte[]>();
            Channel<byte[]> bToA = Channel.CreateUnbounded<byte[]>();
            A = new End(bToA.Reader, aToB.Writer);
            B = new End(aToB.Reader, bToA.Writer);
        }

        /// <summary>
        /// Gets the first end.
        /// </summary>
        public End A { get; }

        /// <summary>
        /// Gets the second end.
        /// </summary>
        public End B { get; }

        /// <summary>
        /// One end of the cable. Closing it ends the other end's reads with zero bytes.
        /// </summary>
        public sealed class End : Stream
        {
            private readonly ChannelReader<byte[]> _in;
            private readonly ChannelWriter<byte[]> _out;
            private byte[]? _left;
            private int _leftAt;

            public End(ChannelReader<byte[]> input, ChannelWriter<byte[]> output)
            {
                _in = input;
                _out = output;
            }

            /// <summary>
            /// Gets the number of bytes written to this end so far.
            /// </summary>
            public long Written { get; private set; }

            public override bool CanRead => true;

            public override bool CanSeek => false;

            public override bool CanWrite => true;

            public override long Length => throw new NotSupportedException();

            public override long Position
            {
                get => throw new NotSupportedException();
                set => throw new NotSupportedException();
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                return ReadAsync(buffer, offset, count, CancellationToken.None).GetAwaiter().GetResult();
            }

            public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            {
                if (_left == null)
                {
                    try
                    {
                        _left = await _in.ReadAsync(cancellationToken).ConfigureAwait(false);
                    }
                    catch (ChannelClosedException)
                    {
                        return 0;
                    }

                    _leftAt = 0;
                }

                int n = Math.Min(count, _left.Length - _leftAt);
                Buffer.BlockCopy(_left, _leftAt, buffer, offset, n);
                _leftAt += n;
                if (_leftAt == _left.Length)
                {
                    _left = null;
                }

                return n;
            }

            public override void Write(byte[] buffer, int offset, int count)
            {
                byte[] copy = new byte[count];
                Buffer.BlockCopy(buffer, offset, copy, 0, count);
                Written += count;
                _out.TryWrite(copy);
            }

            public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            {
                Write(buffer, offset, count);
                return Task.CompletedTask;
            }

            public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
            {
                byte[] copy = buffer.ToArray();
                Written += copy.Length;
                _out.TryWrite(copy);
                return ValueTask.CompletedTask;
            }

            public override void Flush()
            {
            }

            public override long Seek(long offset, SeekOrigin origin)
            {
                throw new NotSupportedException();
            }

            public override void SetLength(long value)
            {
                throw new NotSupportedException();
            }

            protected override void Dispose(bool disposing)
            {
                _out.TryComplete();
                base.Dispose(disposing);
            }
        }
    }
}
