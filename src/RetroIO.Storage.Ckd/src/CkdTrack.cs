//
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen
// RetroCore Labs — https://github.com/RetroCoreLabs
// RetroIO - Accessing yesterday's data with today's standards
//

using System;
using System.Buffers.Binary;
using System.IO;

namespace RetroIO.Storage.Ckd
{
    /// <summary>
    /// The count field of one CKD record: where it says it lives (CCHHR) and how long its key and data are.
    /// </summary>
    /// <remarks>
    /// In a track image the count is 8 bytes, big-endian: CC (2) HH (2) R (1) KL (1) DL (2). The
    /// real disk has no such layout byte for byte; it is the image format's way of storing the
    /// count area (image format description, "CKD track image").
    /// </remarks>
    public readonly struct CkdRecordCount : IEquatable<CkdRecordCount>
    {
        /// <summary>
        /// Creates a count field.
        /// </summary>
        /// <param name="cylinder">
        /// CC.
        /// </param>
        /// <param name="head">
        /// HH.
        /// </param>
        /// <param name="record">
        /// R.
        /// </param>
        /// <param name="keyLength">
        /// KL.
        /// </param>
        /// <param name="dataLength">
        /// DL.
        /// </param>
        public CkdRecordCount(ushort cylinder, ushort head, byte record, byte keyLength, ushort dataLength)
        {
            Cylinder = cylinder;
            Head = head;
            Record = record;
            KeyLength = keyLength;
            DataLength = dataLength;
        }

        /// <summary>
        /// CC: cylinder number written in the count.
        /// </summary>
        public ushort Cylinder { get; }

        /// <summary>
        /// HH: head number written in the count.
        /// </summary>
        public ushort Head { get; }

        /// <summary>
        /// R: record number.
        /// </summary>
        public byte Record { get; }

        /// <summary>
        /// KL: key length in bytes.
        /// </summary>
        public byte KeyLength { get; }

        /// <summary>
        /// DL: data length in bytes.
        /// </summary>
        public ushort DataLength { get; }

        /// <summary>
        /// Reads a count from 8 bytes.
        /// </summary>
        /// <param name="source">
        /// At least 8 bytes.
        /// </param>
        /// <returns>
        /// The count.
        /// </returns>
        public static CkdRecordCount Read(ReadOnlySpan<byte> source)
        {
            return new CkdRecordCount(
                BinaryPrimitives.ReadUInt16BigEndian(source),
                BinaryPrimitives.ReadUInt16BigEndian(source.Slice(2)),
                source[4],
                source[5],
                BinaryPrimitives.ReadUInt16BigEndian(source.Slice(6)));
        }

        /// <summary>
        /// Writes the count as 8 bytes.
        /// </summary>
        /// <param name="destination">
        /// At least 8 bytes.
        /// </param>
        public void Write(Span<byte> destination)
        {
            BinaryPrimitives.WriteUInt16BigEndian(destination, Cylinder);
            BinaryPrimitives.WriteUInt16BigEndian(destination.Slice(2), Head);
            destination[4] = Record;
            destination[5] = KeyLength;
            BinaryPrimitives.WriteUInt16BigEndian(destination.Slice(6), DataLength);
        }

        /// <inheritdoc/>
        public bool Equals(CkdRecordCount other)
        {
            return Cylinder == other.Cylinder && Head == other.Head && Record == other.Record
                && KeyLength == other.KeyLength && DataLength == other.DataLength;
        }

        /// <inheritdoc/>
        public override bool Equals(object? obj)
        {
            return obj is CkdRecordCount other && Equals(other);
        }

        /// <inheritdoc/>
        public override int GetHashCode()
        {
            return HashCode.Combine(Cylinder, Head, Record, KeyLength, DataLength);
        }

        /// <inheritdoc/>
        public override string ToString()
        {
            return "CC=" + Cylinder + " HH=" + Head + " R=" + Record + " KL=" + KeyLength + " DL=" + DataLength;
        }
    }

    /// <summary>
    /// One record found in a track image: its count and where its key and data start in the track buffer.
    /// </summary>
    public readonly struct CkdRecord
    {
        /// <summary>
        /// Creates a record location.
        /// </summary>
        /// <param name="count">
        /// The record's count field.
        /// </param>
        /// <param name="countOffset">
        /// Offset of the count field in the track image.
        /// </param>
        public CkdRecord(CkdRecordCount count, int countOffset)
        {
            Count = count;
            CountOffset = countOffset;
        }

        /// <summary>
        /// The record's count field.
        /// </summary>
        public CkdRecordCount Count { get; }

        /// <summary>
        /// Offset of the count field in the track image.
        /// </summary>
        public int CountOffset { get; }

        /// <summary>
        /// Offset of the key in the track image (the key is <see cref="CkdRecordCount.KeyLength"/> bytes).
        /// </summary>
        public int KeyOffset => CountOffset + CkdDeviceGeometry.CountSize;

        /// <summary>
        /// Offset of the data in the track image (the data is <see cref="CkdRecordCount.DataLength"/> bytes).
        /// </summary>
        public int DataOffset => KeyOffset + Count.KeyLength;

        /// <summary>
        /// Offset of the next count field (or the end-of-track marker).
        /// </summary>
        public int NextOffset => DataOffset + Count.DataLength;

        /// <summary>
        /// Gets the key bytes from the track image the record was found in.
        /// </summary>
        /// <param name="track">
        /// The same track image.
        /// </param>
        /// <returns>
        /// The key.
        /// </returns>
        public ReadOnlySpan<byte> Key(ReadOnlySpan<byte> track)
        {
            return track.Slice(KeyOffset, Count.KeyLength);
        }

        /// <summary>
        /// Gets the data bytes from the track image the record was found in.
        /// </summary>
        /// <param name="track">
        /// The same track image.
        /// </param>
        /// <returns>
        /// The data.
        /// </returns>
        public ReadOnlySpan<byte> Data(ReadOnlySpan<byte> track)
        {
            return track.Slice(DataOffset, Count.DataLength);
        }
    }

    /// <summary>
    /// Reads and checks the layout of one CKD track image.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Layout of a track image (image format description, "CKD track image" and "CKD Track Header"):
    /// </para>
    ///  - 1: 5-byte header: byte 0 is the bin / compression byte (0 in an uncompressed
    ///    track), then CC and HH big-endian. With byte 0 = 0 it is the track's home address.
    ///  - 2: Records, each an 8-byte count (CC HH R KL DL) then KL key bytes then DL data
    ///    bytes. The first is record 0 (R0).
    ///  - 3: The end-of-track marker: a count of eight 0xFF bytes.
    /// </remarks>
    public static class CkdTrack
    {
        /// <summary>
        /// Size of the end-of-track marker.
        /// </summary>
        public const int EndOfTrackSize = 8;

        /// <summary>
        /// Returns true when 8 bytes are the end-of-track marker (eight 0xFF).
        /// </summary>
        /// <param name="count">
        /// At least 8 bytes.
        /// </param>
        /// <returns>
        /// True for the marker.
        /// </returns>
        public static bool IsEndOfTrack(ReadOnlySpan<byte> count)
        {
            return BinaryPrimitives.ReadUInt64LittleEndian(count) == ulong.MaxValue;
        }

        /// <summary>
        /// Reads the cylinder from a track header.
        /// </summary>
        /// <param name="track">
        /// Track image.
        /// </param>
        /// <returns>
        /// CC.
        /// </returns>
        public static ushort HeaderCylinder(ReadOnlySpan<byte> track)
        {
            return BinaryPrimitives.ReadUInt16BigEndian(track.Slice(1));
        }

        /// <summary>
        /// Reads the head from a track header.
        /// </summary>
        /// <param name="track">
        /// Track image.
        /// </param>
        /// <returns>
        /// HH.
        /// </returns>
        public static ushort HeaderHead(ReadOnlySpan<byte> track)
        {
            return BinaryPrimitives.ReadUInt16BigEndian(track.Slice(3));
        }

        /// <summary>
        /// Walks the records and returns the length of the track image up to and including the
        /// end-of-track marker.
        /// </summary>
        /// <param name="track">
        /// Track image (may be longer than the used part).
        /// </param>
        /// <returns>
        /// Used length in bytes.
        /// </returns>
        /// <exception cref="InvalidDataException">
        /// A record runs past the buffer or there is no end-of-track marker.
        /// </exception>
        public static int GetLength(ReadOnlySpan<byte> track)
        {
            int pos = CkdDeviceGeometry.TrackHeaderSize;
            while (true)
            {
                if (pos + CkdDeviceGeometry.CountSize > track.Length)
                {
                    throw new InvalidDataException("CKD track image has no end-of-track marker within " + track.Length + " bytes.");
                }
                ReadOnlySpan<byte> count = track.Slice(pos, CkdDeviceGeometry.CountSize);
                if (IsEndOfTrack(count))
                {
                    return pos + EndOfTrackSize;
                }
                pos += CkdDeviceGeometry.CountSize + count[5] + BinaryPrimitives.ReadUInt16BigEndian(count.Slice(6));
            }
        }

        /// <summary>
        /// Gets the record at a position in the track, counting R0 as index 0.
        /// </summary>
        /// <param name="track">
        /// Track image.
        /// </param>
        /// <param name="index">
        /// 0 for the first record (normally R0).
        /// </param>
        /// <param name="record">
        /// The record when found.
        /// </param>
        /// <returns>
        /// False when the track has fewer records.
        /// </returns>
        public static bool TryGetRecordAt(ReadOnlySpan<byte> track, int index, out CkdRecord record)
        {
            int pos = CkdDeviceGeometry.TrackHeaderSize;
            int i = 0;
            while (pos + CkdDeviceGeometry.CountSize <= track.Length)
            {
                ReadOnlySpan<byte> count = track.Slice(pos, CkdDeviceGeometry.CountSize);
                if (IsEndOfTrack(count))
                {
                    break;
                }
                CkdRecord found = new CkdRecord(CkdRecordCount.Read(count), pos);
                if (found.NextOffset > track.Length)
                {
                    throw new InvalidDataException("CKD record at offset " + pos + " runs past the end of the track image.");
                }
                if (i == index)
                {
                    record = found;
                    return true;
                }
                pos = found.NextOffset;
                i++;
            }
            record = default;
            return false;
        }

        /// <summary>
        /// Counts the records on a track, R0 included.
        /// </summary>
        /// <param name="track">
        /// Track image.
        /// </param>
        /// <returns>
        /// Number of records.
        /// </returns>
        public static int CountRecords(ReadOnlySpan<byte> track)
        {
            int n = 0;
            while (TryGetRecordAt(track, n, out _))
            {
                n++;
            }
            return n;
        }

        /// <summary>
        /// Finds the first record whose count has this record number R (any CCHH).
        /// </summary>
        /// <param name="track">
        /// Track image.
        /// </param>
        /// <param name="recordNumber">
        /// R.
        /// </param>
        /// <param name="record">
        /// The record when found.
        /// </param>
        /// <returns>
        /// True when found.
        /// </returns>
        public static bool TryFindRecord(ReadOnlySpan<byte> track, byte recordNumber, out CkdRecord record)
        {
            int i = 0;
            while (TryGetRecordAt(track, i, out record))
            {
                if (record.Count.Record == recordNumber)
                {
                    return true;
                }
                i++;
            }
            return false;
        }

        /// <summary>
        /// Finds the record whose count has exactly this CCHHR, the way a Search ID Equal does.
        /// </summary>
        /// <param name="track">
        /// Track image.
        /// </param>
        /// <param name="cylinder">
        /// CC.
        /// </param>
        /// <param name="head">
        /// HH.
        /// </param>
        /// <param name="recordNumber">
        /// R.
        /// </param>
        /// <param name="record">
        /// The record when found.
        /// </param>
        /// <returns>
        /// True when found.
        /// </returns>
        public static bool TryFindRecord(ReadOnlySpan<byte> track, ushort cylinder, ushort head, byte recordNumber, out CkdRecord record)
        {
            int i = 0;
            while (TryGetRecordAt(track, i, out record))
            {
                CkdRecordCount c = record.Count;
                if (c.Cylinder == cylinder && c.Head == head && c.Record == recordNumber)
                {
                    return true;
                }
                i++;
            }
            return false;
        }

        /// <summary>
        /// Checks that a buffer is a whole, well-formed track image for this address: header byte 0
        /// is 0, CCHH in the header match, the records fit, and the end-of-track marker is there.
        /// </summary>
        /// <param name="track">
        /// Track image, exactly its used length or longer.
        /// </param>
        /// <param name="cylinder">
        /// Expected cylinder.
        /// </param>
        /// <param name="head">
        /// Expected head.
        /// </param>
        /// <returns>
        /// Used length.
        /// </returns>
        /// <exception cref="InvalidDataException">
        /// The image is not well formed.
        /// </exception>
        public static int Validate(ReadOnlySpan<byte> track, int cylinder, int head)
        {
            if (track.Length < CkdDeviceGeometry.TrackHeaderSize + EndOfTrackSize)
            {
                throw new InvalidDataException("CKD track image is too short (" + track.Length + " bytes).");
            }
            if (track[0] != 0)
            {
                throw new InvalidDataException("CKD track image header byte 0 is 0x" + track[0].ToString("X2", System.Globalization.CultureInfo.InvariantCulture) + "; an uncompressed track has 0 there.");
            }
            if (HeaderCylinder(track) != cylinder || HeaderHead(track) != head)
            {
                throw new InvalidDataException("CKD track image header says cylinder " + HeaderCylinder(track) + " head " + HeaderHead(track)
                    + ", expected cylinder " + cylinder + " head " + head + ".");
            }
            return GetLength(track);
        }
    }
}
