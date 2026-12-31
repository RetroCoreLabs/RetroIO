//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Buffers.Binary;

namespace RetroIO.Storage.Ckd
{
    /// <summary>
    /// Builds a track image record by record, for <see cref="CkdImage.WriteTrack"/>.
    /// </summary>
    /// <remarks>
    /// The layout written is the one described on <see cref="CkdTrack"/>: 5-byte header (byte 0 = 0,
    /// CC, HH), then count/key/data for each record in the order added, then the end-of-track marker
    /// added by <see cref="Finish"/>. The builder does not add R0 by itself; call
    /// <see cref="AddRecord0"/> first, as every formatted track starts with R0.
    /// </remarks>
    public sealed class CkdTrackBuilder
    {
        private readonly byte[] _buffer;
        private readonly ushort _cylinder;
        private readonly ushort _head;
        private int _position;
        private bool _finished;

        /// <summary>
        /// Starts a track image.
        /// </summary>
        /// <param name="cylinder">
        /// Cylinder of the track.
        /// </param>
        /// <param name="head">
        /// Head of the track.
        /// </param>
        /// <param name="capacity">
        /// Largest image allowed, normally <see cref="CkdImage.TrackSize"/>.
        /// </param>
        public CkdTrackBuilder(int cylinder, int head, int capacity)
        {
            if (capacity < CkdDeviceGeometry.TrackHeaderSize + CkdTrack.EndOfTrackSize)
            {
                throw new ArgumentOutOfRangeException(nameof(capacity));
            }
            _buffer = new byte[capacity];
            _cylinder = checked((ushort)cylinder);
            _head = checked((ushort)head);
            _buffer[0] = 0;
            BinaryPrimitives.WriteUInt16BigEndian(_buffer.AsSpan(1), _cylinder);
            BinaryPrimitives.WriteUInt16BigEndian(_buffer.AsSpan(3), _head);
            _position = CkdDeviceGeometry.TrackHeaderSize;
        }

        /// <summary>
        /// Bytes used so far (without the end-of-track marker until <see cref="Finish"/>).
        /// </summary>
        public int Length => _position;

        /// <summary>
        /// Adds record 0 with 8 bytes of zero data and no key, as a newly formatted track has.
        /// </summary>
        /// <returns>
        /// This builder.
        /// </returns>
        public CkdTrackBuilder AddRecord0()
        {
            Span<byte> zero = stackalloc byte[CkdDeviceGeometry.Record0DataLength];
            zero.Clear();
            return AddRecord(0, ReadOnlySpan<byte>.Empty, zero);
        }

        /// <summary>
        /// Adds a record whose count carries this track's CCHH.
        /// </summary>
        /// <param name="record">
        /// R.
        /// </param>
        /// <param name="key">
        /// Key (0..255 bytes).
        /// </param>
        /// <param name="data">
        /// Data (0..65535 bytes).
        /// </param>
        /// <returns>
        /// This builder.
        /// </returns>
        public CkdTrackBuilder AddRecord(byte record, ReadOnlySpan<byte> key, ReadOnlySpan<byte> data)
        {
            return AddRecord(new CkdRecordCount(_cylinder, _head, record, checked((byte)key.Length), checked((ushort)data.Length)), key, data);
        }

        /// <summary>
        /// Adds a record with a count given in full (its CCHH may differ from the track's, as on a real disk).
        /// </summary>
        /// <param name="count">
        /// Count field; KL and DL must match the key and data lengths.
        /// </param>
        /// <param name="key">
        /// Key.
        /// </param>
        /// <param name="data">
        /// Data.
        /// </param>
        /// <returns>
        /// This builder.
        /// </returns>
        public CkdTrackBuilder AddRecord(CkdRecordCount count, ReadOnlySpan<byte> key, ReadOnlySpan<byte> data)
        {
            if (_finished)
            {
                throw new InvalidOperationException("The track is already finished.");
            }
            if (count.KeyLength != key.Length || count.DataLength != data.Length)
            {
                throw new ArgumentException("Count KL/DL do not match the key and data lengths.", nameof(count));
            }
            int needed = CkdDeviceGeometry.CountSize + key.Length + data.Length;
            if (_position + needed + CkdTrack.EndOfTrackSize > _buffer.Length)
            {
                throw new InvalidOperationException("The record does not fit on the track (track image would be "
                    + (_position + needed + CkdTrack.EndOfTrackSize) + " bytes, limit " + _buffer.Length + ").");
            }
            count.Write(_buffer.AsSpan(_position));
            _position += CkdDeviceGeometry.CountSize;
            key.CopyTo(_buffer.AsSpan(_position));
            _position += key.Length;
            data.CopyTo(_buffer.AsSpan(_position));
            _position += data.Length;
            return this;
        }

        /// <summary>
        /// Adds the end-of-track marker and returns the finished image.
        /// </summary>
        /// <returns>
        /// The track image, exactly its used length.
        /// </returns>
        public ReadOnlyMemory<byte> Finish()
        {
            if (!_finished)
            {
                _buffer.AsSpan(_position, CkdTrack.EndOfTrackSize).Fill(0xFF);
                _position += CkdTrack.EndOfTrackSize;
                _finished = true;
            }
            return new ReadOnlyMemory<byte>(_buffer, 0, _position);
        }
    }
}
