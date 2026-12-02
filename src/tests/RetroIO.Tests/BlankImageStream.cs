//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Collections.Generic;
using System.IO;
using RetroIO.Storage.Core;

namespace RetroIO.Tests
{
    /// <summary>
    /// A whole disk image as a stream: full length, every byte readable and writable, but only the
    /// pages that hold something else than zeros are kept. A blank disk is nearly all zeros, so a
    /// 630 MB one costs a few kilobytes instead of 630 MB for each copy a test makes of it.
    /// </summary>
    /// <remarks>
    /// The bytes outlive the stream: after a driver closed it, <see cref="Reopen"/> gives a new
    /// stream on the same bytes.
    /// </remarks>
    internal sealed class BlankImageStream : Stream
    {
        private const int PageSize = 4096;

        private readonly Image _image;
        private readonly bool _writable;
        private long _position;
        private bool _closed;

        private BlankImageStream(Image image, bool writable)
        {
            _image = image;
            _writable = writable;
        }

        /// <summary>
        /// Makes the blank image of a layout, with the layout's own defaults.
        /// </summary>
        /// <param name="blank">
        /// The provider of the layout.
        /// </param>
        /// <param name="layoutId">
        /// The layout.
        /// </param>
        /// <returns>
        /// The image, writable, at its first byte.
        /// </returns>
        public static BlankImageStream Create(IBlankImageProvider blank, string layoutId)
        {
            BlankImageStream stream = new BlankImageStream(new Image(), true);
            blank.CreateBlank(layoutId, new Dictionary<string, string>(), stream);
            stream.Position = 0;
            return stream;
        }

        /// <summary>
        /// Opens the same bytes again, also after this stream was closed.
        /// </summary>
        /// <param name="writable">
        /// Whether the new stream may be written.
        /// </param>
        /// <returns>
        /// The new stream, at its first byte.
        /// </returns>
        public BlankImageStream Reopen(bool writable) => new BlankImageStream(_image, writable);

        /// <summary>
        /// Makes a copy of the image: writes to one do not change the other.
        /// </summary>
        /// <returns>
        /// The copy, writable, at its first byte.
        /// </returns>
        public BlankImageStream Copy()
        {
            Image copy = new Image { Length = _image.Length };
            using (Dictionary<long, byte[]>.Enumerator e = _image.Pages.GetEnumerator())
            {
                while (e.MoveNext())
                {
                    copy.Pages.Add(e.Current.Key, (byte[])e.Current.Value.Clone());
                }
            }

            return new BlankImageStream(copy, true);
        }

        public override bool CanRead => !_closed;

        public override bool CanSeek => !_closed;

        public override bool CanWrite => !_closed && _writable;

        public override long Length
        {
            get
            {
                ObjectDisposedException.ThrowIf(_closed, this);
                return _image.Length;
            }
        }

        public override long Position
        {
            get
            {
                ObjectDisposedException.ThrowIf(_closed, this);
                return _position;
            }

            set
            {
                ObjectDisposedException.ThrowIf(_closed, this);
                ArgumentOutOfRangeException.ThrowIfNegative(value);
                _position = value;
            }
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            int total = (int)Math.Clamp(_image.Length - _position, 0, buffer.Length);
            int done = 0;
            while (done < total)
            {
                int inPage = (int)(_position % PageSize);
                int count = Math.Min(PageSize - inPage, total - done);
                if (_image.Pages.TryGetValue(_position / PageSize, out byte[]? page))
                {
                    page.AsSpan(inPage, count).CopyTo(buffer.Slice(done));
                }
                else
                {
                    buffer.Slice(done, count).Clear();
                }

                done += count;
                _position += count;
            }

            return total;
        }

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            if (!_writable)
            {
                throw new NotSupportedException("The image is open read-only.");
            }

            while (buffer.Length > 0)
            {
                int inPage = (int)(_position % PageSize);
                int count = Math.Min(PageSize - inPage, buffer.Length);
                long number = _position / PageSize;
                ReadOnlySpan<byte> part = buffer.Slice(0, count);

                // A page not kept reads as zeros, so zeros need no page.
                if (!_image.Pages.TryGetValue(number, out byte[]? page) && part.ContainsAnyExcept((byte)0))
                {
                    page = new byte[PageSize];
                    _image.Pages.Add(number, page);
                }

                if (page != null)
                {
                    part.CopyTo(page.AsSpan(inPage));
                }

                buffer = buffer.Slice(count);
                _position += count;
            }

            _image.Length = Math.Max(_image.Length, _position);
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            Position = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => Position + offset,
                _ => Length + offset,
            };
            return _position;
        }

        public override void SetLength(long value)
        {
            throw new NotSupportedException("A disk image keeps its length.");
        }

        public override void Flush()
        {
        }

        protected override void Dispose(bool disposing)
        {
            _closed = true;
            base.Dispose(disposing);
        }

        // The bytes, shared by every stream opened on them.
        private sealed class Image
        {
            public Dictionary<long, byte[]> Pages { get; } = new Dictionary<long, byte[]>();

            public long Length { get; set; }
        }
    }
}
